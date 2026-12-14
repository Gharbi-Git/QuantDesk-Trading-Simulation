"""R6 renewal fault acceptance, restricted to the existing warm disposable pilot."""
import argparse
import getpass
import json
from pathlib import Path
import subprocess
import sys
import time
import uuid
import warnings
import i5_native as i5
import i5_host_audit as host
import i67_native as n
import i7f_deploy as d
import p9b_native as q
import r6_fault_bridge as fault
from r6_deploy import IMAGE_TAG

PROJECT='9366b902-5cd0-469a-890f-5cd18bf30fe9'
WORKER='quantdesk-worker-01'

# Scan completed records inside the trusted worker, return only bound marker state.
LAUNCH_PROBE=r'''
import hashlib,json,sys,stat
from pathlib import Path
key={'executionId':sys.argv[1],'attemptId':sys.argv[2],'workerId':'quantdesk-worker-01','fenceGeneration':1}
root=Path(json.loads(Path('/i7f/worker.json').read_text())['journalDirectory'])
stem=hashlib.sha256(json.dumps(key,separators=(',',':')).encode('ascii')).hexdigest()
record=json.loads((root/(stem+'.done')).read_bytes())
assert record['key']==key
for suffix in ('.launch-intent','.launch-ack'):
 p=root/(stem+suffix); m=p.lstat()
 assert stat.S_ISREG(m.st_mode) and m.st_size==0 and m.st_nlink==1 and m.st_uid==root.stat().st_uid and not m.st_mode&0o077
print('ACKNOWLEDGED')
'''


def verify_fault(directory, mode, execution, a):
    first=fault.read(directory/'drop-1.json')
    q.require(first=={'executionId':execution,'attemptId':a['attemptId'],'fence':1,'directive':'RUN_ALLOWED','requestId':first['requestId']},'fault identity mismatch')
    q.require(fault.read(directory/'running.json')=={k:first[k] for k in ('executionId','attemptId','fence')},'fault not after acknowledged start')
    receipts=[r for r in a['receipts'] if r['id']==first['requestId'] and r['directive']=='RUN_ALLOWED' and r['fence']==1]
    q.require(len(receipts)==1,'lost reply not backed by exactly one durable grant')
    second=directory/'drop-2.json'; replay=directory/'replay.json'
    if mode=='transient':
        q.require(not second.exists() and replay.is_file() and fault.read(replay)==first,'single loss did not replay exactly')
    else:
        q.require(second.is_file() and fault.read(second)==first,'bounded retry did not encounter second loss')
        q.require(not replay.exists() or fault.read(replay)==first,'ownership replay changed identity')
    return {'requestId':first['requestId'],'droppedResponses':fault.MODES[mode],'laterExactReplay':replay.exists()}


def run_case(c,schemas,db,cfg,out):
    directory=cfg.control/cfg.mode
    q.require(directory.is_dir() and not any(directory.iterdir()),'case already armed; preserve evidence')
    # No user-supplied code: existing disposable numerical/sleep fixture.
    marker,prefix,rev,archive,request,key,receipt=i5.prepare(c,cfg,'extended-renewal' if cfg.mode=='transient' else 'renewal-response-loss')
    schemas.check('receipt',receipt)
    q.require(receipt['state']=='QUEUED','unexpected admission state')
    execution=q.guid(receipt['executionId'])
    n.log_record(out,{'stage':'submitted','case':cfg.mode,'executionId':execution,'revisionId':rev})
    i5.write_arm(directory,execution)
    i5.concurrent_replay(c,cfg,prefix+'/executions',request,key,receipt)
    path='/api/research/executions/'+execution
    end=time.monotonic()+cfg.timeout
    revision=0
    while time.monotonic()<end:
        status=c.request('GET',path);schemas.check('status',status)
        q.require(status['executionId']==execution and status['stateRevision']>=revision,'status identity/revision mismatch')
        revision=status['stateRevision']; state=status['state']
        if state=='RECONCILING' or state in q.TERMINAL:break
        time.sleep(.25)
    else:raise q.Failure('case did not settle; preserve evidence')
    a=i5.audit_authority(db,execution)
    evidence=verify_fault(directory,cfg.mode,execution,a)
    n.log_record(out,{'stage':'fault-observed','case':cfg.mode,'executionId':execution,'state':state,**evidence})
    expected='SUCCEEDED' if cfg.mode=='transient' else 'FAILED'
    q.require(state==expected,'unexpected terminal state; do not retry or bypass recovery')
    counts=i5.verify_receipts(a,cfg.worker,3 if cfg.mode=='transient' else 1)
    i5.verify_release(a);i5.verify_inventory(execution)
    result=c.request('GET',path+'/result');q.verify_public_status(schemas,status,result)
    q.require(c.request('GET',path+'/result')==result,'result replay changed')
    events=q.collect_events(c,schemas,path,execution,status['latestEventSequence'])
    q.verify(events,result,status,db.audit(execution,cfg.worker),cfg.worker,rev,archive,cfg.environment,expected,marker,False,0 if expected=='SUCCEEDED' else None,schemas)
    stdout=''.join(e['payload']['text'] for e in events if e['type']=='STDOUT')
    q.require(('I5_NORMAL_COMPLETION' in stdout)==(expected=='SUCCEEDED'),'unexpected computation continuation')
    if expected=='FAILED':
        q.require(result.get('stopReason')=='INFRASTRUCTURE_FAILURE' and result['error']['code']=='INFRASTRUCTURE_FAILURE' and result['error']['retryable'] is False,'transport loss misclassified')
        q.require(result['process'].get('exitCode') not in (None,0),'missing actual failed process exit')
    audit=host.audit(n.WORKER_CONTAINER)
    q.require(n.docker('exec',n.WORKER_CONTAINER,'/usr/bin/python3','-c',LAUNCH_PROBE,execution,a['attemptId'])=='ACKNOWLEDGED','durable launch evidence missing')
    n.log_record(out,{'case':cfg.mode,'executionId':execution,'attemptId':a['attemptId'],'state':state,'launchStage':'acknowledged','hostAudit':audit,**counts,**evidence})
    n.log_record(out,{'marker':'M05_R6_'+cfg.mode.upper()+'_OK'})


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('mode',choices=tuple(fault.MODES));p.add_argument('--control',type=Path,required=True);p.add_argument('--report',type=Path,required=True)
    p.add_argument('--confirm-disposable-test-project',required=True,action='store_true');cfg=p.parse_args()
    cfg.origin='https://localhost:7257';cfg.ca_file=None;cfg.project=PROJECT;cfg.worker=WORKER;cfg.environment=d.DIGEST;cfg.profile='python-default';cfg.timeout=300
    d.check_report(cfg.report)
    q.require(cfg.control.is_absolute() and cfg.control.is_dir() and not cfg.control.resolve().is_relative_to(q.ROOT),'invalid external control directory')
    q.require((cfg.control/cfg.mode).is_dir() and not any((cfg.control/cfg.mode).iterdir()),'case already used')
    n.sole_owner();info=d.inspect(n.WORKER_CONTAINER)
    q.require(info['Image']==q.digest(n.docker('image','inspect',IMAGE_TAG,'--format','{{.Id}}')),'wrong R3 image')
    q.require(d.mount(info['Mounts'],'/bridge.py',False).endswith('/r6_fault_bridge.py'),'fault bridge unavailable')
    q.require(d.mount(info['Mounts'],'/r6-real-bridge.py',False).endswith('/https_bridge.py'),'real bridge unavailable')
    # Round-trip a unique harmless marker to verify the exact shared control directory.
    nonce=uuid.uuid4().hex;probe=cfg.control/('probe-'+nonce);probe.write_text(nonce,encoding='ascii')
    q.require(n.docker('exec',n.WORKER_CONTAINER,'/bin/cat','/r6-control/'+probe.name)==nonce,'control mount mismatch')
    host.audit(n.WORKER_CONTAINER)
    db=q.Database();guard=db.guard(cfg.project,cfg.worker)
    q.require(guard['database']=='quantdesk_m03_test' and guard['migration']==q.MIGRATION and guard['worker'] is True and guard['active']==guard['pending']==0 and (guard['name'] or '').startswith('P9B8-'),'pilot guard failed')
    warnings.simplefilter('error',getpass.GetPassWarning)
    n.input=lambda _:getpass.getpass('Paste fresh local PLAYER session cookie (hidden): ')
    c=n.make_client(cfg,guard);schemas=q.Schemas()
    with cfg.report.open('x',encoding='utf-8') as out:run_case(c,schemas,db,cfg,out)


if __name__=='__main__':
    try:main()
    except (q.Failure,ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError,getpass.GetPassWarning) as e:
        print(str(e) if isinstance(e,q.Failure) else 'R6 stopped: '+type(e).__name__,file=sys.stderr);sys.exit(1)
