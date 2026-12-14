"""Exclusive R6B.2 pilot: abrupt worker exit after verified gate release, before ack fsync.
Build fault binary in a disposable COPY of the working tree. Recover with original R3 binary.
Never write the database or journal directly. Never delete either worker.
"""
import argparse
import getpass
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
import warnings

BASE_TAG='quantdesk-strategy-runner:m05-i7f2r-r3-acceptance'
FAULT_TEST='quantdesk-strategy-runner:m05-r6b2-fault-test'
FAULT_IMAGE='quantdesk-strategy-runner:m05-r6b2-fault-acceptance'
FLAG='QD_R6B2_CRASH_AFTER_RELEASE'
LABEL='io.quantdesk.acceptance.r6b2'
MARKER='M05_R6B2_CRASH_AFTER_VERIFIED_RELEASE'
SOURCE=Path('services/strategy-runner/src/runtime/reference_binding.rs')
ROOT=Path(__file__).resolve().parents[4]
PROJECT='9366b902-5cd0-469a-890f-5cd18bf30fe9'
WORKER='quantdesk-worker-01'


def patch_source(text):
    # Match the actual R3 code, including its verified-release branch.
    pattern=(r'(let release = release\.and_then\(\|output\| verify_mutation_response\(&output, creation\)\);'
             r'\s*if release\.is_ok\(\) \{\s*binding\.release_acknowledged = true;'
             r'\s*//[^\n]*\n\s*//[^\n]*\n'
             r'\s*binding\.observe_script\(&process, &expected_gate\);'
             r'\s*if let Some\(lease\) = control\.lease \{\s*)'
             r'(lease\s*\.persist_launch_ack\(\)\s*\.await)')
    if FLAG in text or len(re.findall(pattern,text))!=1:
        raise ValueError('R3 verified-release source anchor absent, duplicated, or already modified')
    hook=(f'if std::env::var_os("{FLAG}").as_deref()\n'
          '                        == Some(std::ffi::OsStr::new("1"))\n'
          '                    {\n'
          f'                        eprintln!("{MARKER}");\n'
          '                        std::process::exit(86);\n'
          '                    }\n                    ')
    return re.sub(pattern,lambda m:m[1]+hook+m[2],text,count=1)


def run_command(args,cwd=ROOT):
    subprocess.run(args,cwd=cwd,check=True)


def copy_working_tree(destination):
    # Include uncommitted and untracked non-ignored sources, not .git or build outputs.
    raw=subprocess.check_output(['git','ls-files','--cached','--others','--exclude-standard','-z'],cwd=ROOT)
    for entry in sorted(set(raw.split(b'\0'))-{b''}):
        rel=Path(entry.decode('utf-8'))
        source=ROOT/rel; target=destination/rel
        if rel.is_absolute() or '..' in rel.parts or not source.resolve().is_relative_to(ROOT) or not target.resolve().is_relative_to(destination):
            raise ValueError('unsafe build-context path')
        if not source.exists():continue  # tracked file deleted in working tree
        if source.is_symlink() or not source.is_file():raise ValueError('nonregular build-context input')
        target.parent.mkdir(parents=True,exist_ok=True); shutil.copy2(source,target)


def build():
    original=(ROOT/SOURCE).read_bytes(); patched=patch_source(original.decode('utf-8').replace('\r\n','\n'))
    with tempfile.TemporaryDirectory(prefix='qd-r6b2-build-') as tmp:
        context=Path(tmp).resolve(); copy_working_tree(context)
        if (context/SOURCE).read_bytes()!=original:raise ValueError('working source changed while copying')
        (context/SOURCE).write_text(patched,encoding='utf-8',newline='\n')
        cli=subprocess.check_output(['docker','image','inspect','docker:cli','--format','{{index .RepoDigests 0}}'],cwd=ROOT,text=True).strip()
        if not re.fullmatch(r'[^\s]+@sha256:[a-f0-9]{64}',cli):raise ValueError('pinned local Docker CLI image unavailable')
        run_command(['docker','build','--target','test','-f','infra/docker/strategy-runner.Dockerfile','-t',FAULT_TEST,'.'],context)
        run_command(['docker','build','--build-arg','CLI_IMAGE='+cli,'--build-arg','TEST_IMAGE='+FAULT_TEST,'--label',LABEL+'=true','-f','infra/docker/strategy-runner-acceptance.Dockerfile','-t',FAULT_IMAGE,'.'],context)
    if (ROOT/SOURCE).read_bytes()!=original:raise ValueError('working source unexpectedly changed')
    print('M05_R6B2_FAULT_IMAGE_READY',flush=True)


# Strict, read-only marker validation, using the same key serialization as R3.
PROBE=r'''
import hashlib,json,stat,sys
from pathlib import Path
key={'executionId':sys.argv[1],'attemptId':sys.argv[2],'workerId':'quantdesk-worker-01','fenceGeneration':1}
root=Path(json.loads(Path('/i7f/worker.json').read_text())['journalDirectory'])
assert root.is_absolute() and root.is_relative_to('/state') and root.is_dir() and not root.is_symlink()
stem=hashlib.sha256(json.dumps(key,separators=(',',':')).encode('ascii')).hexdigest()
record=root/(stem+'.'+sys.argv[3]); assert json.loads(record.read_bytes())['key']==key
assert not (root/(stem+('.done' if sys.argv[3]=='pending' else '.pending'))).exists()
p=root/(stem+'.launch-intent'); m=p.lstat()
assert stat.S_ISREG(m.st_mode) and m.st_size==0 and m.st_nlink==1 and m.st_uid==root.stat().st_uid and not m.st_mode&0o077
assert not (root/(stem+'.launch-ack')).exists()
print('INTENT_ONLY')
'''


def runtime():
    import i7f_deploy as d
    import i67_native as n
    import i7f_native as f
    import i7f_recover_unknown as u
    import r6_deploy as r
    import p9b_native as q
    return d,n,f,u,r,q


def image_id(n,q,tag):return q.digest(n.docker('image','inspect',tag,'--format','{{.Id}}'))


# Docker Desktop can resolve its engine socket bind to this specific proxy.
# Only the exact writable, unnamed bind at the expected destination is aliased.
SOCKET = '/var/run/docker.sock'
DESKTOP_PROXY = '/run/host-services/docker.proxy.sock'


def inventory(info):
    result = []
    for m in info['Mounts']:
        row = (m['Destination'], m['Type'], m['Source'], m.get('Name', ''), m['RW'])
        if row == (SOCKET, 'bind', DESKTOP_PROXY, '', True):
            row = (SOCKET, 'bind', SOCKET, '', True)
        result.append(row)
    return sorted(result)


def prove_socket_identity(d, n, q, normal, candidate):
    # This read-only Docker API request uses only the socket; no journal, token,
    # Docker data directory, or other worker resource is mounted into the probe.
    sources = []
    for info in (normal, candidate):
        matches = [m for m in info['Mounts'] if m['Destination'] == SOCKET]
        q.require(len(matches) == 1, 'expected exactly one engine socket mount')
        m = matches[0]
        q.require(m['Type'] == 'bind' and m.get('Name', '') == '' and m['RW'] is True
                  and m['Source'] in (SOCKET, DESKTOP_PROXY), 'unexpected engine socket mount')
        sources.append(m['Source'])
    if sources[0] == sources[1]:
        return
    host_id = n.docker('info', '--format', '{{.ID}}')
    q.require(bool(host_id) and host_id not in ('<no value>', '<nil>'), 'host daemon identity unavailable')
    for source in sources:
        actual = n.docker('run', '--rm', '--pull=never', '--network', 'none',
                          '--user', '0:0', '--cap-drop', 'ALL', '--read-only',
                          '--security-opt', 'no-new-privileges=true',
                          *d.bind(source, SOCKET, True),
                          '--entrypoint', '/usr/local/bin/docker', normal['Image'],
                          '--host', 'unix:///var/run/docker.sock', 'info', '--format', '{{.ID}}')
        q.require(actual == host_id, 'Docker socket daemon identity mismatch')
    print('M05_R6B2_SOCKET_IDENTITY_OK', flush=True)


def deploy(args):
    d,n,f,u,r,q=runtime(); d.check_report(args.deployment)
    info=r.idle(); normal=image_id(n,q,BASE_TAG); fault=image_id(n,q,FAULT_IMAGE)
    q.require(info['Image']==normal and fault!=normal and info['State']['Status']=='exited','normal stopped R3 worker required')
    q.require(len(info['Mounts'])==9 and d.mount(info['Mounts'],'/bridge.py',False).endswith('/https_bridge.py'),'normal bridge required')
    labels=q.parse(n.docker('image','inspect',fault,'--format','{{json .Config.Labels}}'))
    q.require(labels.get(LABEL)=='true','fault image label missing')
    q.require(not any(x.startswith(FLAG+'=') for x in info['Config']['Env'] or []),'normal worker has fault flag')
    mounts=[]
    for m in info['Mounts']:
        if m['Type']=='volume':
            q.require(m['Destination']=='/state' and m['Name']==n.STATE_VOLUME and m['RW'],'wrong journal')
            mounts+=['--mount','type=volume,source='+n.STATE_VOLUME+',target=/state']
        else:
            q.require(m['Type']=='bind','unsupported mount'); mounts+=d.bind(m['Source'],m['Destination'],not m['RW'])
    uid=uuid.uuid4().hex[:12]; backup=d.WORKER+'-r6b2-normal-'+uid; candidate=d.WORKER+'-r6b2-fault-'+uid
    n.docker('create','--pull=never','--name',candidate,'--restart=no','--stop-timeout','200','--user','0:0','--pid=host','--cgroupns=host','--network','bridge','--cap-drop','ALL','--cap-add','SYS_PTRACE','--cap-add','DAC_OVERRIDE','--security-opt','no-new-privileges=true','--env',FLAG+'=1',*mounts,'--entrypoint','/opt/quantdesk/bin/quantdesk-strategy-runner',fault,'--config','/i7f/worker.json')
    created=d.inspect(candidate); q.require(inventory(created)==inventory(info),'candidate mount mismatch')
    prove_socket_identity(d,n,q,info,created)
    q.require(r.idle()['Id']==info['Id'],'worker changed during deployment')
    record={'normalId':info['Id'],'faultId':created['Id'],'normalImage':normal,'faultImage':fault,'backup':backup,'crashed':candidate}
    # Persist identities BEFORE the swap; no auto-deletion/rollback on error.
    d.record(args.deployment,record)
    n.docker('rename',d.WORKER,backup); n.docker('rename',candidate,d.WORKER)
    print('M05_R6B2_FAULT_DEPLOYED',flush=True)


def verify_deployment(state,d,n,q,stopped=False):
    n.sole_owner(stopped=stopped)
    fault=d.inspect(d.WORKER); normal=d.inspect(state['backup'])
    q.require(fault['Id']==state['faultId'] and normal['Id']==state['normalId'] and fault['Image']==state['faultImage'] and normal['Image']==state['normalImage'],'deployment identity changed')
    q.require(normal['State']['Status']=='exited' and inventory(fault)==inventory(normal) and len(normal['Mounts'])==9,'normal backup or mount mismatch')
    q.require(FLAG+'=1' in (fault['Config']['Env'] or []) and not any(x.startswith(FLAG+'=') for x in normal['Config']['Env'] or []),'fault flag mismatch')
    q.require(d.mount(normal['Mounts'],'/bridge.py',False).endswith('/https_bridge.py'),'wrong bridge')
    return normal


def stopped_probe(d,n,q,normal,execution,attempt):
    i7f=d.mount(normal['Mounts'],'/i7f',False)
    result=n.docker('run','--rm','--pull=never','--network','none','--user','0:0','--cap-drop','ALL','--cap-add','DAC_OVERRIDE','--security-opt','no-new-privileges=true','--read-only','--mount','type=volume,source='+n.STATE_VOLUME+',target=/state,readonly',*d.bind(i7f,'/i7f'),'--entrypoint','/usr/bin/python3',normal['Image'],'-c',PROBE,execution,attempt,'pending')
    q.require(result=='INTENT_ONLY','pending intent-only evidence missing')


def fault_run(args):
    d,n,f,u,r,q=runtime(); d.check_report(args.report)
    state=q.parse(args.deployment.read_bytes()); normal=verify_deployment(state,d,n,q)
    cfg=argparse.Namespace(origin='https://localhost:7257',ca_file=None,project=PROJECT,worker=WORKER,environment=d.DIGEST,profile='python-default',timeout=300)
    db=q.Database(); schemas=q.Schemas(); guard=f.require_pilot(cfg,db)
    with warnings.catch_warnings():
        warnings.simplefilter('error',getpass.GetPassWarning); n.input=lambda _:getpass.getpass('Paste fresh local PLAYER session cookie (hidden): ')
        c=n.make_client(cfg,guard)
    verify_deployment(state,d,n,q); f.require_pilot(cfg,db)
    with args.report.open('x',encoding='utf-8') as out:
        _,_,rev,_,_,_,receipt=n.i5.prepare(c,cfg,'worker-crash'); schemas.check('receipt',receipt)
        cfg.execution=q.guid(receipt['executionId']); n.log_record(out,{'stage':'submitted','executionId':cfg.execution,'revisionId':rev})
        until=time.monotonic()+cfg.timeout
        while time.monotonic()<until:
            a=n.snapshot(db,cfg.execution)
            q.require(a and a['project']==cfg.project and a['pending']==1 and a['state'] not in q.TERMINAL,'unexpected terminal state or concurrent work')
            worker=d.inspect(d.WORKER); q.require(worker['Id']==state['faultId'],'fault worker changed')
            if worker['State']['Status']=='exited':break
            q.require(worker['State']['Status']=='running','unexpected fault worker state'); time.sleep(.25)
        else:raise q.Failure('fault worker did not exit; preserve evidence')
        logs=subprocess.run(['docker','logs',d.WORKER],cwd=ROOT,capture_output=True,text=True,timeout=20)
        q.require(worker['State']['ExitCode']==86 and logs.returncode==0 and (logs.stdout+logs.stderr).count(MARKER)==1,'exact fault boundary not observed')
        cfg.attempt=q.guid(a['attempt']); q.require(a['attempts']==a['active']==1 and a['worker']==cfg.worker,'not the original exclusive attempt')
        verify_deployment(state,d,n,q,stopped=True); stopped_probe(d,n,q,normal,cfg.execution,cfg.attempt)
        audit=db.audit(cfg.execution,cfg.worker); q.require(audit['starts']==0 and audit['runGrants']>0,'launch-start evidence inconsistent')
        n.log_record(out,{'stage':'abrupt-exit','executionId':cfg.execution,'attemptId':cfg.attempt,'exitCode':86,'launchStage':'intent_only','acknowledgedStarts':0})
        until=time.monotonic()+cfg.timeout
        while time.monotonic()<until:
            a=n.snapshot(db,cfg.execution)
            q.require(a and a['attempt']==cfg.attempt and a['active']==a['pending']==1 and a['state'] not in q.TERMINAL,'attempt changed before recovery')
            if a['state']=='RECONCILING' and a['fence']==2 and a['quarantined'] and a['leaseExpired'] and not a['grantActive']:break
            time.sleep(1)
        else:raise q.Failure('fenced recovery authority unavailable')
        u.preflight(a,db.audit(cfg.execution,cfg.worker),cfg); verify_deployment(state,d,n,q,stopped=True)
        # Restore exact original R3 container BEFORE the only recovery restart.
        n.docker('rename',d.WORKER,state['crashed']); n.docker('rename',state['backup'],d.WORKER)
        n.sole_owner(stopped=True); q.require(d.inspect(d.WORKER)['Id']==state['normalId'],'normal restore identity mismatch')
        u.preflight(n.snapshot(db,cfg.execution),db.audit(cfg.execution,cfg.worker),cfg)
        n.docker('start',d.WORKER)
        until=time.monotonic()+cfg.timeout
        while time.monotonic()<until:
            a=n.snapshot(db,cfg.execution); audit=db.audit(cfg.execution,cfg.worker); u.identity(a,audit,cfg)
            q.require(d.inspect(d.WORKER)['State']['Status']=='running','normal worker exited during recovery; no retry')
            if a['state'] in q.TERMINAL:
                record=u.verify(a,audit,cfg); u.proof_payload(db,cfg); n.check_public(c,schemas,cfg.execution,db)
                clean=n.host.audit(d.WORKER); n.sole_owner()
                q.require(n.docker('exec',d.WORKER,'/usr/bin/python3','-c',PROBE,cfg.execution,cfg.attempt,'done')=='INTENT_ONLY','intent-only history not retained')
                record.update({'launchStage':'intent_only','hostAudit':clean,'normalWorkerRestored':True})
                n.log_record(out,record); n.log_record(out,{'marker':'M05_R6B2_INTENT_ONLY_CRASH_RECOVERY_OK'});return
            q.require(a['state']=='RECONCILING' and a['active']==a['pending']==1,'unexpected recovery state');time.sleep(1)
        raise q.Failure('recovery not settled; preserve evidence')


def main():
    p=argparse.ArgumentParser(description=__doc__); sub=p.add_subparsers(dest='mode',required=True)
    sub.add_parser('build')
    for mode in ('deploy','run'):
        a=sub.add_parser(mode);a.add_argument('--deployment',type=Path,required=True)
        a.add_argument('--confirm-exclusive-offline-pilot' if mode=='deploy' else '--confirm-disposable-test-project',action='store_true',required=True)
        if mode=='run':a.add_argument('--report',type=Path,required=True)
    args=p.parse_args()
    try:
        {'build':lambda _:build(),'deploy':deploy,'run':fault_run}[args.mode](args)
    except Exception as exc:
        # Only fixed/sanitized pilot errors are printed; no subprocess payloads or credentials.
        print('R6B2 stopped: '+type(exc).__name__,file=sys.stderr)
        if type(exc).__name__ in ('Failure','ValueError'):print(str(exc),file=sys.stderr)
        sys.exit(1)

if __name__=='__main__':main()
