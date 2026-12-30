import json
import os
import hashlib
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import r6b2_launch_crash as r

ANCHOR='''let release = release.and_then(|output| verify_mutation_response(&output, creation));
            if release.is_ok() {
                binding.release_acknowledged = true;
                // Keep the process observation if it is already available,
                // but do not publish it until the release acknowledgement is durable.
                binding.observe_script(&process, &expected_gate);
                if let Some(lease) = control.lease {
                    lease.persist_launch_ack().await
                        .map_err(|_| RuntimeBindingError::LaunchJournalUnavailable)?;
                }
            }'''

class Tests(unittest.TestCase):
    def test_exact_boundary(self):
        s=r.patch_source(ANCHOR)
        self.assertLess(s.index('verify_mutation_response'),s.index(r.MARKER))
        self.assertLess(s.index(r.MARKER),s.index('persist_launch_ack'))
        self.assertIn('std::process::exit(86)',s)
        self.assertEqual(s.count(r.FLAG),1)
    def test_fmt_variant(self):
        self.assertIn(r.MARKER,r.patch_source(ANCHOR.replace('lease.persist_launch_ack().await','lease\n                        .persist_launch_ack()\n                        .await')))
    def test_missing_duplicate_and_repeated(self):
        for text in ('',ANCHOR+ANCHOR,r.patch_source(ANCHOR),ANCHOR.replace('verify_mutation_response','unverified')):
            with self.subTest(text=text[:20]), self.assertRaises(ValueError):r.patch_source(text)
    def test_actual_source(self):
        source=r.ROOT/r.SOURCE
        self.assertTrue(source.is_file(),'R3 native source not present')
        self.assertEqual(r.patch_source(source.read_text(encoding='utf-8')).count(r.MARKER),1)
    def test_copy_preserves_working_source_not_ignored(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)/'repo';dest=Path(tmp)/'copy';root.mkdir();dest.mkdir()
            def git(*args):subprocess.run(['git',*args],cwd=root,check=True,capture_output=True)
            git('init');(root/'.gitignore').write_text('secret.env\n');(root/'a').write_text('old');git('add','.gitignore','a');(root/'a').write_text('new');(root/'b').write_text('untracked');(root/'secret.env').write_text('ignored')
            with patch.object(r,'ROOT',root):r.copy_working_tree(dest)
            self.assertEqual((dest/'a').read_text(),'new');self.assertEqual((dest/'b').read_text(),'untracked');self.assertFalse((dest/'secret.env').exists());self.assertFalse((dest/'.git').exists())
    @unittest.skipUnless(os.name == "posix", "Linux journal permission semantics")
    def test_marker_probe(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)/'state';root.mkdir();cfg=Path(tmp)/'worker.json';cfg.write_text(json.dumps({'journalDirectory':str(root)}))
            e='1'*36;a='2'*36;key={'executionId':e,'attemptId':a,'workerId':r.WORKER,'fenceGeneration':1};stem=hashlib.sha256(json.dumps(key,separators=(',',':')).encode()).hexdigest();(root/(stem+'.pending')).write_text(json.dumps({'key':key}));intent=root/(stem+'.launch-intent');intent.touch(mode=0o600)
            probe=r.PROBE.replace("'/i7f/worker.json'",repr(str(cfg))).replace("'/state'",repr(str(root)))
            def run(stage):return subprocess.run([sys.executable,'-c',probe,e,a,stage],capture_output=True,text=True)
            self.assertEqual(run('pending').stdout.strip(),'INTENT_ONLY')
            (root/(stem+'.pending')).rename(root/(stem+'.done'));self.assertEqual(run('done').stdout.strip(),'INTENT_ONLY')
            (root/(stem+'.launch-ack')).touch(mode=0o600);self.assertNotEqual(run('done').returncode,0)
    def test_inventory_order_and_change(self):
        a={'Destination':'/state','Type':'volume','Source':'x','Name':'state','RW':True};b={'Destination':'/pilot','Type':'bind','Source':'y','RW':False}
        self.assertEqual(r.inventory({'Mounts':[a,b]}),r.inventory({'Mounts':[b,a]}));self.assertNotEqual(r.inventory({'Mounts':[a,b]}),r.inventory({'Mounts':[a,{**b,'RW':True}]}))

    def test_desktop_socket_exact_alias(self):
        m = {'Destination':r.SOCKET,'Type':'bind','Source':r.SOCKET,'RW':True}
        alias = {**m,'Source':r.DESKTOP_PROXY}
        self.assertEqual(r.inventory({'Mounts':[m]}),r.inventory({'Mounts':[alias]}))
        for changed in ({**alias,'RW':False},{**alias,'Destination':'/other'},
                        {**alias,'Type':'volume'},{**alias,'Name':'unexpected'},
                        {**alias,'Source':'/some/other/socket'}):
            self.assertNotEqual(r.inventory({'Mounts':[m]}),r.inventory({'Mounts':[changed]}))
        journal = {'Destination':'/state','Type':'volume','Source':'/state-data','Name':'journal','RW':True}
        self.assertNotEqual(r.inventory({'Mounts':[m,journal]}),r.inventory({'Mounts':[alias,{**journal,'Name':'other'}]}))

    def test_socket_identity_probe(self):
        from types import SimpleNamespace
        from unittest.mock import Mock
        m = {'Destination':r.SOCKET,'Type':'bind','Source':r.SOCKET,'RW':True}
        normal = {'Image':'normal-image','Mounts':[m]}
        candidate = {'Mounts':[{**m,'Source':r.DESKTOP_PROXY}]}
        def require(ok,message):
            if not ok: raise ValueError(message)
        q = SimpleNamespace(require=require)
        d = SimpleNamespace(bind=lambda source,target,ro:['--mount',f'type=bind,source={source},target={target},readonly'])
        n = SimpleNamespace(docker=Mock(side_effect=['daemon-A','daemon-A','daemon-A']))
        r.prove_socket_identity(d,n,q,normal,candidate)
        self.assertEqual(n.docker.call_count,3)
        for call in n.docker.call_args_list[1:]:
            self.assertIn('normal-image',call.args)
            self.assertIn('--read-only',call.args)
            self.assertNotIn('/state',str(call.args))
        n.docker=Mock(side_effect=['daemon-A','daemon-A','daemon-B'])
        with self.assertRaisesRegex(ValueError,'daemon identity mismatch'):
            r.prove_socket_identity(d,n,q,normal,candidate)
        n.docker=Mock()
        r.prove_socket_identity(d,n,q,normal,normal)
        n.docker.assert_not_called()
        with self.assertRaisesRegex(ValueError,'unexpected engine socket mount'):
            r.prove_socket_identity(d,n,q,normal,{'Mounts':[{**m,'Source':'/other'}]})
