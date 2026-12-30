"""Exclusive local pilot I6/I7 acceptance. No direct database mutations."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import time
import uuid

import p9b_native as q
import i5_native as i5
import i5_host_audit as host

WORKER_CONTAINER = 'quantdesk-p9b8-worker'
STATE_VOLUME = 'quantdesk-p9b8-worker-state'

def docker(*args):
    r = subprocess.run(['docker', *args], cwd=q.ROOT, capture_output=True, text=True, timeout=210)
    q.require(r.returncode == 0, 'Docker operation failed: ' + args[0])
    return r.stdout.strip()

def snapshot(db, execution):
    e = q.guid(execution)
    return db.query(f"""SELECT json_build_object('execution',e.id,'project',e.project_id,
      'state',e.state,'stopReason',e.stop_reason,'result',e.result_json::jsonb,
      'attempt',a.id,'worker',a.worker_id,'fence',a.fence_generation,'quarantined',a.quarantined,
      'released',a.released_at_utc IS NOT NULL,'leaseExpired',now() >= a.lease_expires_at_utc,
      'attempts',(SELECT count(*) FROM research_execution_attempts WHERE execution_id=e.id),
      'active',(SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL),
      'pending',(SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')),
      'deliveries',COALESCE((SELECT json_agg(json_build_object('operation',d.operation,'id',d.request_id,
         'fence',d.fence_generation,'ack',d.acknowledged,'at',d.received_at_utc) ORDER BY d.received_at_utc,d.request_id)
         FROM research_worker_deliveries d WHERE d.attempt_id=a.id),'[]'::json),
      'grantActive',EXISTS(SELECT 1 FROM research_worker_deliveries d WHERE d.attempt_id=a.id AND d.operation='recoverGrant' AND d.received_at_utc+interval '60 seconds'>now()))
      FROM research_executions e LEFT JOIN research_execution_attempts a ON a.execution_id=e.id WHERE e.id='{e}'""")

def verify_recovery(a, cfg):
    q.require(a['project']==cfg.project and a['worker']==cfg.worker and a['attempts']==1,'recovery identity mismatch')
    q.require(a['fence']==2 and a['quarantined'] is True and a['released'] is True and a['active']==a['pending']==0,'fenced attempt not settled')
    expected={'USER_CANCELLED':'CANCELLED','DEADLINE_EXCEEDED':'TIMED_OUT'}.get(a['stopReason'],'FAILED')
    q.require(a['state']==expected and a['result']['state']==expected,'recovery outcome changed committed stop')
    r=a['result']; q.require(r['executionId']==a['execution'],'result identity mismatch')
    d=a['deliveries']; starts=[x for x in d if x['operation']=='progress' and x['ack']]
    q.require(len(starts)==1,'known launch evidence missing')
    p=r['process']; q.require(p['launched'] is True and p.get('startedAt') and p.get('exitCode') is None and p.get('exitedAt') is None,'recovery invented exit or lost launch')
    q.require(r['output']['status']=='UNAVAILABLE','recovery fabricated output completeness')
    grants={x['id']:x for x in d if x['operation']=='recoverGrant' and x['ack'] and x['fence']==1}
    proofs=[x for x in d if x['operation']=='recovered' and x['ack']]
    q.require(len(proofs)==1 and proofs[0]['fence']==1,'missing unique durable recovery acknowledgement')
    proof=proofs[0]; q.require(proof['id'].endswith('-evidence') and proof['id'][:-9] in grants,'recovery evidence not bound to grant')
    grant=grants[proof['id'][:-9]]
    delta=(i5.timestamp(proof['at'])-i5.timestamp(grant['at'])).total_seconds()
    q.require(0<=delta<60,'recovery evidence outside grant window')
    return {'executionId':a['execution'],'attemptId':a['attempt'],'state':expected,'fence':2,'recoveryGrant':grant['id'],'recoveryAcknowledged':True}

def sole_owner(stopped=False):
    state=docker('inspect',WORKER_CONTAINER,'--format','{{.State.Status}}')
    mounts=q.parse(docker('inspect',WORKER_CONTAINER,'--format','{{json .Mounts}}'))
    q.require(any(m.get('Name')==STATE_VOLUME and m.get('Destination')=='/state' and m.get('RW') for m in mounts),'wrong persistent journal volume')
    owners=docker('ps','--filter','volume='+STATE_VOLUME,'--format','{{.Names}}').splitlines()
    q.require(owners==([] if stopped else [WORKER_CONTAINER]),'unexpected concurrent journal owner')
    q.require(state==('exited' if stopped else 'running'),'worker state mismatch')

def wait_for_recovery(db,cfg,execution):
    end=time.monotonic()+cfg.timeout
    started=False
    while time.monotonic()<end:
        a=snapshot(db,execution)
        q.require(a and a['project']==cfg.project and a['worker']==cfg.worker and a['attempts']==1,'not the original pilot attempt')
        if a['state'] in q.TERMINAL:
            record=verify_recovery(a,cfg)
            if docker('inspect',WORKER_CONTAINER,'--format','{{.State.Status}}')=='exited' and not started:
                sole_owner(stopped=True); docker('start',WORKER_CONTAINER); started=True
            # DB commit can precede journal acknowledgement. Wait for clean host.
            host.audit(WORKER_CONTAINER)
            return record
        q.require(a['active']==a['pending']==1,'unexpected other live work')
        state=docker('inspect',WORKER_CONTAINER,'--format','{{.State.Status}}')
        if state=='exited' and not started and a['state']=='RECONCILING' and a['fence']==2 and a['quarantined'] and a['leaseExpired'] and not a['grantActive']:
            sole_owner(stopped=True)
            docker('start',WORKER_CONTAINER)
            started=True
        elif state=='exited' and started:
            raise q.Failure('authorized restart exited; inspect worker logs and preserve evidence')
        elif state not in ('running','exited'):
            raise q.Failure('unexpected worker state; preserve evidence')
        time.sleep(1)
    raise q.Failure('recovery not settled within bound; preserve journal and DB')

def log_record(out,record):
    out.write(json.dumps(record)+'\n'); out.flush(); print(json.dumps(record),flush=True)

def make_client(cfg,guard):
    raw=input('Paste fresh local PLAYER session cookie (visible; exclude from logs): ').strip()
    q.require(raw,'cookie required')
    c=q.Client(cfg.origin,cfg.ca_file,q.session_cookies(raw if raw.startswith('QuantDesk.Session=') else 'QuantDesk.Session='+raw))
    c.request('GET','/api/me')
    w=c.request('GET',f'/api/research/projects/{cfg.project}/workspace')
    q.require(w['project']['name']==guard['name'] and w['project']['currentRevisionId']==guard['revision'],'API and database disagree')
    c.csrf=c.request('GET','/api/auth/csrf')['csrfToken']; return c

def check_public(c,schemas,execution,db):
    path='/api/research/executions/'+q.guid(execution)
    status=c.request('GET',path); result=c.request('GET',path+'/result')
    q.verify_public_status(schemas,status,result)
    q.require(result==c.request('GET',path+'/result')==snapshot(db,execution)['result'],'durable result replay mismatch')
    events=q.collect_events(c,schemas,path,execution,status['latestEventSequence'])
    q.require(sum(e['type']=='RESULT_AVAILABLE' for e in events)==1 and sum(e['type']=='EXECUTION_COMPLETED' for e in events)==1,'duplicate/missing terminal events')

def crash_case(c,schemas,db,cfg):
    sole_owner(); host.audit(WORKER_CONTAINER)
    _,_,_,_,_,_,receipt=i5.prepare(c,cfg,'worker-crash')
    execution=q.guid(receipt['executionId']); print('crash execution='+execution,flush=True)
    end=time.monotonic()+cfg.timeout
    while time.monotonic()<end:
        a=snapshot(db,execution)
        if a and a['state']=='RUNNING' and any(d['operation']=='progress' and d['ack'] for d in a['deliveries']):
            q.require(a['active']==a['pending']==1 and a['worker']==cfg.worker,'not exclusive active pilot')
            sole_owner(); docker('kill','--signal=KILL',WORKER_CONTAINER); break
        if a and a['state'] in q.TERMINAL|{'RECONCILING'}: raise q.Failure('crash window missed')
        time.sleep(.25)
    else: raise q.Failure('did not observe durable running state; no crash injected')
    return wait_for_recovery(db,cfg,execution)

def arm_client(client,control,operation):
    original=client.request
    def request(method,path,expected=(200,),body=None,key=None,csrf=True,authenticated=True):
        reply=original(method,path,expected,body,key,csrf,authenticated)
        if method=='POST' and path.endswith('/executions') and expected==(202,):
            e=q.guid(reply['executionId']); tmp=control/'arm.tmp'
            with tmp.open('x',encoding='ascii') as f: json.dump({'executionId':e,'operation':operation},f)
            tmp.replace(control/'arm.json')
        return reply
    client.request=request
    return original

def verify_drop(control,execution,operation,db):
    evidence=q.parse((control/(execution+'-dropped.json')).read_bytes())
    replay=q.parse((control/(execution+'-replayed.json')).read_bytes())
    q.require(evidence==replay and evidence['executionId']==execution and evidence['operation']==operation,'exact response replay not observed')
    a=snapshot(db,execution)
    q.require(evidence['attemptId']==a['attempt'] and a['state']=='SUCCEEDED' and a['attempts']==1 and a['released'] and not a['quarantined'],'delivery retry did not settle normally')
    rows=[d for d in a['deliveries'] if d['operation']==operation and d['id']==evidence['requestId']]
    q.require(len(rows)==1 and rows[0]['ack'] and rows[0]['fence']==1,'missing unique durable delivery receipt')
    return {'operation':operation,'exactReplayObserved':True,'requestId':evidence['requestId']}

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('mode',choices=['recover','delivery','crash','warm','cold'])
    p.add_argument('--origin',default='https://localhost:7257'); p.add_argument('--ca-file')
    p.add_argument('--project',type=q.guid,required=True); p.add_argument('--worker',type=q.identifier,default='quantdesk-worker-01')
    p.add_argument('--environment',type=q.digest,required=True); p.add_argument('--profile',type=q.identifier,default='python-default')
    p.add_argument('--execution',type=q.guid); p.add_argument('--control',type=Path)
    p.add_argument('--report',type=Path,required=True); p.add_argument('--timeout',type=int,default=300)
    p.add_argument('--confirm-disposable-test-project',required=True,action='store_true'); cfg=p.parse_args(); cfg.numerical=True
    q.require(120<=cfg.timeout<=600 and cfg.report.is_absolute() and not cfg.report.exists() and not cfg.report.resolve().is_relative_to(q.ROOT),'invalid timeout/report')
    db=q.Database(); schemas=q.Schemas(); guard=db.guard(cfg.project,cfg.worker)
    q.require(guard['database']=='quantdesk_m03_test' and guard['migration']==q.MIGRATION and guard['worker'] is True and (guard['name'] or '').startswith('P9B8-'),'not established pilot')
    if cfg.mode!='recover': q.require(guard['active']==guard['pending']==0,'unresolved work; recover first')
    else: q.require(cfg.execution,'existing execution ID required')
    if cfg.mode=='delivery':
        q.require(cfg.control and cfg.control.is_absolute() and cfg.control.is_dir() and not any(cfg.control.iterdir()) and not cfg.control.resolve().is_relative_to(q.ROOT),'fresh external fault control required')
    client=make_client(cfg,guard)
    with cfg.report.open('x',encoding='utf-8') as out:
        if cfg.mode=='recover':
            rec=wait_for_recovery(db,cfg,cfg.execution); check_public(client,schemas,cfg.execution,db); log_record(out,rec)
            marker='M05_I6_EXISTING_RECOVERY_OK'
        elif cfg.mode=='crash':
            rec=crash_case(client,schemas,db,cfg); check_public(client,schemas,rec['executionId'],db); log_record(out,rec); marker='M05_I6_WORKER_CRASH_RECOVERY_OK'
        elif cfg.mode=='delivery':
            sole_owner(); host.audit(WORKER_CONTAINER)
            for op in ('outputReport','result'):
                original=arm_client(client,cfg.control,op)
                try: rec=q.run_case(client,schemas,db,cfg,'success',False)
                finally: client.request=original
                host.audit(WORKER_CONTAINER)
                rec.update(verify_drop(cfg.control,rec['executionId'],op,db)); log_record(out,rec)
            marker='M05_I6_DELIVERY_REPLAY_OK'
        else:
            sole_owner(); host.audit(WORKER_CONTAINER)
            for i in range(2):
                rec=q.run_case(client,schemas,db,cfg,'success',cfg.mode=='cold' and i==0)
                host.audit(WORKER_CONTAINER); log_record(out,rec)
            marker='M05_I7_ON_DEMAND_COLD_WARM_OK' if cfg.mode=='cold' else 'M05_I7_LIVE_WARM_OK'
        log_record(out,{'marker':marker})

if __name__=='__main__':
    try: main()
    except (q.Failure,ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError) as exc:
        print(str(exc) if isinstance(exc,q.Failure) else 'I6/I7 stopped: '+type(exc).__name__,file=sys.stderr); sys.exit(1)
