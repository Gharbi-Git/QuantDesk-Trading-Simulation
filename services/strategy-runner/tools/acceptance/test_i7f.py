"""Offline I7F tests: no Docker, API, database, credentials or live effects."""
import copy
import json
from pathlib import Path, PurePosixPath
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import i7f_deploy as d
import i7f_maintenance as m
import i7f_native as n
import i7f_evidence as e

class DeploymentTests(unittest.TestCase):
    def setUp(self):
        self.cfg={'settings':{'workerId':'quantdesk-worker-01','budget':{'slots':1},'environmentCoordinationDigest':d.DIGEST,'observedRunAcceptance':True},'bridgeArguments':['/bridge.py','/pilot/coordinator.json'],'bridgeExecutable':'/usr/bin/python3','environments':[{'digest':d.DIGEST,'imageId':d.IMAGE,'pythonVersion':'3.12.16','lockPath':'/environment/lock.json','receiptPath':'/environment/receipt.json','baseReference':'preserve-original'}]}
        self.cache=PurePosixPath('/run/desktop/mnt/host/c/cache/dependency-cache');self.phase=PurePosixPath('/run/desktop/mnt/host/c/QuantDesk/phase-d')
    def test_plan_preserves_approval_and_original(self):
        old=copy.deepcopy(self.cfg); cfg,plan=d.plan(self.cfg,self.cache,self.phase)
        self.assertEqual(old,self.cfg);self.assertEqual(cfg['environments'][0]['baseReference'],'preserve-original')
        self.assertEqual(cfg['environments'][0]['receiptPath'],str(self.cache/d.DIGEST[7:]/'receipt.json'))
        self.assertEqual(plan['prepare'][0]['lock'],cfg['environments'][0]['lockPath']);self.assertTrue(cfg['dependencyMaintenance']['onDemand'])
    def test_wrong_digest(self):
        self.cfg['environments'][0]['digest']='sha256:'+'0'*64
        with self.assertRaises(d.q.Failure):d.plan(self.cfg,self.cache,self.phase)
    def test_wrong_slots(self):
        self.cfg['settings']['budget']['slots']=2
        with self.assertRaises(d.q.Failure):d.plan(self.cfg,self.cache,self.phase)
    def test_wrong_image(self):
        self.cfg['environments'][0]['imageId']='sha256:'+'0'*64
        with self.assertRaises(d.q.Failure):d.plan(self.cfg,self.cache,self.phase)
    def test_bad_bridge(self):
        self.cfg['bridgeArguments'][0]='/fault.py'
        with self.assertRaises(d.q.Failure):d.plan(self.cfg,self.cache,self.phase)
    def test_mount_validation(self):
        mount={'Destination':'/environment','Type':'bind','RW':False,'Source':str(self.cache)}
        self.assertEqual(d.mount([mount],'/environment',False),str(self.cache))
        with self.assertRaises(d.q.Failure):d.mount([mount],'/environment',True)
        with self.assertRaises(d.q.Failure):d.mount([mount,mount],'/environment')
    def test_reject_non_daemon_paths(self):
        for p in ['/tmp/cache','/run/desktop/mnt/host/c/../bad','/run/desktop/mnt/host/c/x,y']:
            with self.assertRaises(d.q.Failure):d.daemon_path(p)
    def test_reject_ambiguous_bind(self):
        with self.assertRaises(d.q.Failure):d.bind('/a,b','/cache')
    def test_busy_gate_before_deploy(self):
        with patch.object(d.cycle,'verify_offline',side_effect=d.q.Failure('busy')),patch.object(d,'inspect') as inspect:
            with self.assertRaises(d.q.Failure):d.deploy(None,None,None)
            inspect.assert_not_called()

class InterruptionTests(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup);self.root=Path(tmp.name);self.control=self.root/'control';self.control.mkdir();self.state=self.root/'state';self.env=self.state/d.DIGEST[7:];self.env.mkdir(parents=True);(self.env/'lock.json').write_bytes(b'lock')
        self.admin=Mock();self.admin.digest_bytes.return_value=d.DIGEST;self.docker=Mock();self.docker.volume.return_value={'Name':self.volume};self.docker.consumers.return_value=[]
        (self.control/'arm.json').write_text(json.dumps({'digest':d.DIGEST,'boundary':'unpublished-before-helper'}))
    @property
    def volume(self):return 'quantdesk-m05-env-'+d.DIGEST[7:]
    def invoke(self,operation='prepare',volume=None):return m.interrupt_before_prepare(self.admin,self.control,self.state,d.DIGEST,operation,volume or self.volume,self.docker)
    def test_one_use(self):
        self.assertTrue(self.invoke());self.assertFalse(self.invoke());self.assertTrue((self.control/'interrupted.json').exists())
    def test_not_verify(self):self.assertFalse(self.invoke('verify'));self.assertTrue((self.control/'arm.json').exists())
    def test_reject_consumer(self):
        self.docker.consumers.return_value=['helper'];
        with self.assertRaises(ValueError):self.invoke()
    def test_reject_published(self):
        (self.env/'receipt.json').write_text('{}')
        with self.assertRaises(ValueError):self.invoke()
    def test_reject_other_volume(self):
        with self.assertRaises(ValueError):self.invoke(volume='foreign')
    def test_reject_bad_lock(self):
        self.admin.digest_bytes.return_value='bad'
        with self.assertRaises(ValueError):self.invoke()
    def test_reject_missing_volume(self):
        self.docker.volume.return_value=None
        with self.assertRaises(ValueError):self.invoke()

class NativeTests(unittest.TestCase):
    def test_nearest_rank(self):self.assertEqual(n.percentile([10,30,20],.95),30)
    def test_benchmark(self):
        r=n.benchmark_summary([{'endToEndMs':1000},{'endToEndMs':2000}],4)
        self.assertEqual(r['meanMs'],1500);self.assertEqual(r['completedPerMinute'],30);self.assertEqual(r['p95NearestRankMs'],2000)
    def test_invalid_benchmark(self):
        with self.assertRaises(n.q.Failure):n.benchmark_summary([{'endToEndMs':0}],4)
    def test_auth_negative(self):
        c=SimpleNamespace(cookies={'QuantDesk.Session':'fake'});cfg=SimpleNamespace(worker='quantdesk-worker-01',origin='https://localhost:7257',ca_file=None)
        with patch.object(n,'auth_status',return_value=401):self.assertEqual(n.auth_gate(c,cfg)['independentRecoveryCredentialRotation'],'NOT_IMPLEMENTED')
        with patch.object(n,'auth_status',side_effect=[401,200,401]):
            with self.assertRaises(n.q.Failure):n.auth_gate(c,cfg)
    def test_serial_inventory_bound(self):
        db=Mock();db.query.return_value={'attempts':2,'overlap':0,'released':2,'workers':1}
        ids=['9366b902-5cd0-469a-890f-5cd18bf30fe9','2d46ea48-96eb-4828-b204-f6b8ce1a25f4']
        self.assertEqual(n.serial_inventory(db,ids)['overlap'],0)
        self.assertIn('claimed_at_utc < b.released_at_utc',db.query.call_args.args[0])
    def test_reject_unsettled_pilot(self):
        db=Mock();db.guard.return_value={'database':'quantdesk_m03_test','migration':n.q.MIGRATION,'worker':True,'name':'P9B8-pilot','active':1,'pending':1}
        with patch.object(n.n,'sole_owner') as owner:
            with self.assertRaises(n.q.Failure):n.require_pilot(SimpleNamespace(project='p',worker='w'),db)
            owner.assert_not_called()

class EvidenceTests(unittest.TestCase):
    def test_missing_markers_not_pass(self):self.assertEqual(set(e.inventory([])['markersMissing']),e.REQUIRED)
    def test_final_marker_only(self):
        with tempfile.TemporaryDirectory() as t:
            p=Path(t)/'qd-i7f-test.jsonl';p.write_text(json.dumps({'marker':'M05_I7F_BENCHMARK_OK'})+'\n'+json.dumps({'case':'unfinished'}))
            self.assertIn('M05_I7F_BENCHMARK_OK',e.inventory([p])['markersMissing'])
    def test_complete_inventory_does_not_remove_blockers(self):
        with tempfile.TemporaryDirectory() as t:
            paths=[]
            for i,marker in enumerate(e.REQUIRED):
                p=Path(t)/f'qd-i7f-{i}.jsonl';p.write_text(json.dumps({'marker':marker}));paths.append(p)
            result=e.inventory(paths);self.assertFalse(result['markersMissing']);self.assertTrue(result['productionBlockers'])

if __name__=='__main__':unittest.main()
