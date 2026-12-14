"""I7F live exclusive single-worker pilot gates. No direct DB mutations.
Only the previously approved disposable project and environment are used.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import math
import os
from pathlib import Path
import ssl
import statistics
import subprocess
import sys
import time
import urllib.error
import urllib.request
import uuid
import p9b_native as q
import i67_native as n
import i5_host_audit as host
import i7f_deploy as deployment

WORKER=n.WORKER_CONTAINER

def require_pilot(cfg,db):
    g=db.guard(cfg.project,cfg.worker)
    q.require(g['database']=='quantdesk_m03_test' and g['migration']==q.MIGRATION and g['worker'] is True and (g['name'] or '').startswith('P9B8-') and g['active']==g['pending']==0,'exclusive approved idle pilot required')
    n.sole_owner(); host.audit(WORKER)
    return g

def prepare(c,cfg,delay=3):
    marker='QD_I7F_'+uuid.uuid4().hex
    code=f"import time, sys\nprint({marker!r}, flush=True)\ntime.sleep({delay})\nimport numpy as np\nassert int(np.array([1,2,3]).sum()) == 6\nprint('numerical-ok', flush=True)\nprint('i7f stderr', file=sys.stderr, flush=True)\n"
    prefix=f'/api/research/projects/{cfg.project}'
    old=c.request('GET',prefix+'/workspace')
    q.require(old['project']['id']==cfg.project and old['project']['name'].startswith('P9B8-'),'not disposable project')
    rev=c.request('PUT',prefix+'/workspace',body={'expectedRevisionId':old['revision']['id'] if old['revision'] else None,'workspace':{'nodes':[{'id':'i7f-main','parentId':None,'name':'main.py','kind':'file','content':code}]}})['revision']
    request={'contractVersion':'1.0','projectId':cfg.project,'expectedRevision':q.guid(rev['id']),'entryPointFileId':'i7f-main','mode':'SCRIPT','environmentProfileId':cfg.profile,'resourceProfileId':'standard','parameters':{},'datasets':[]}
    return {'prefix':prefix,'revision':rev['id'],'archive':q.digest(rev['archiveDigest']),'request':request,'marker':marker}

def submit(c,schemas,job):
    key='i7f-'+uuid.uuid4().hex; start=time.monotonic()
    # Each request uses its own opener; cookies/CSRF are identical, no shared mutation.
    receipt=c.request('POST',job['prefix']+'/executions',(202,),job['request'],key)
    schemas.check('receipt',receipt); q.require(receipt['state']=='QUEUED','not queued')
    e=q.guid(receipt['executionId'])
    q.require(c.request('POST',job['prefix']+'/executions',(200,),job['request'],key)==receipt,'idempotent replay changed execution')
    print('execution='+e,flush=True)
    return {'id':e,'start':start,'runningMs':None,'endMs':None}

def observe(db,e):
    a=n.snapshot(db,e)
    q.require(a is not None,'execution missing')
    return a

def poll_db(db,records,timeout):
    end=time.monotonic()+timeout
    while time.monotonic()<end:
        for rec in records:
            a=observe(db,rec['id'])
            q.require(a['attempts']<=1,'duplicate attempt')
            q.require(a['state']!='RECONCILING','unresolved attempt; preserve evidence')
            if a['state']=='RUNNING' and rec['runningMs'] is None: rec['runningMs']=round((time.monotonic()-rec['start'])*1000)
            if a['state'] in q.TERMINAL and rec['endMs'] is None: rec['endMs']=round((time.monotonic()-rec['start'])*1000)
        if all(r['endMs'] is not None for r in records): return
        time.sleep(.25)
    raise q.Failure('terminal settlement not observed; do not resubmit')

def verify_success(c,schemas,db,cfg,job,rec,cold=False):
    e=q.guid(rec['id']); path='/api/research/executions/'+e
    status=c.request('GET',path); result=c.request('GET',path+'/result')
    q.verify_public_status(schemas,status,result)
    q.require(c.request('GET',path+'/result')==result,'result replay mismatch')
    events=q.collect_events(c,schemas,path,e,status['latestEventSequence']); audit=db.audit(e,cfg.worker)
    q.verify(events,result,status,audit,cfg.worker,job['revision'],job['archive'],cfg.environment,'SUCCEEDED',job['marker'],cold,0,schemas)
    q.require('numerical-ok' in ''.join(v['payload']['text'] for v in events if v['type']=='STDOUT'),'numerical result not observed')
    q.require('i7f stderr' in ''.join(v['payload']['text'] for v in events if v['type']=='STDERR'),'stderr not observed')
    return {'executionId':e,'state':status['state'],'prepareReceipts':audit['prepare'],'firstRunningPollMs':rec['runningMs'],'endToEndMs':rec['endMs']}

def serial_inventory(db,ids):
    ids=','.join("'"+q.guid(e)+"'" for e in ids)
    return db.query(f"""SELECT json_build_object('attempts',count(*),'overlap',
      (SELECT count(*) FROM research_execution_attempts a JOIN research_execution_attempts b ON a.id<b.id
      AND a.claimed_at_utc < b.released_at_utc AND b.claimed_at_utc < a.released_at_utc
      WHERE a.execution_id IN ({ids}) AND b.execution_id IN ({ids})),
      'released',count(*) FILTER (WHERE released_at_utc IS NOT NULL AND NOT quarantined),
      'workers',count(DISTINCT worker_id)) FROM research_execution_attempts WHERE execution_id IN ({ids})""")

def queue_case(c,schemas,db,cfg):
    job=prepare(c,cfg)
    def one(_):
        child=q.Client(cfg.origin,cfg.ca_file,c.cookies);child.csrf=c.csrf
        return submit(child,schemas,job)
    start=time.monotonic()
    with ThreadPoolExecutor(max_workers=cfg.batch) as pool: records=list(pool.map(one,range(cfg.batch)))
    q.require(len({r['id'] for r in records})==cfg.batch,'distinct intents collapsed')
    poll_db(db,records,cfg.timeout)
    inv=serial_inventory(db,[r['id'] for r in records]);q.require(inv=={'attempts':cfg.batch,'overlap':0,'released':cfg.batch,'workers':1},'single-slot reservation/contention invariant failed')
    results=[verify_success(c,schemas,db,cfg,job,r) for r in records]
    host.audit(WORKER)
    return {'case':'single-slot-concurrent-submissions','results':results,'inventory':inv,'wallMs':round((time.monotonic()-start)*1000)}

def percentile(values,p):
    q.require(bool(values) and 0<p<=1,'invalid percentile')
    return sorted(values)[math.ceil(len(values)*p)-1]

def benchmark_summary(records,elapsed):
    values=[r['endToEndMs'] for r in records]
    q.require(elapsed>0 and values and all(type(x) is int and x>0 for x in values),'invalid timing samples')
    return {'samples':len(values),'meanMs':round(statistics.mean(values),2),'medianMs':statistics.median(values),'p95NearestRankMs':percentile(values,.95),'minMs':min(values),'maxMs':max(values),'wallMs':round(elapsed*1000),'completedPerMinute':round(60*len(values)/elapsed,2),'scope':'single-slot end-to-end acceptance; not Python compute or production SLA'}

def api_pid():
    ps="@(Get-NetTCPConnection -State Listen -LocalPort 7257 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique) | ForEach-Object { $_ }"
    r=subprocess.run(['powershell.exe','-NoProfile','-Command',ps],capture_output=True,text=True,timeout=12)
    q.require(r.returncode==0,'API listener audit unavailable')
    p=[int(x.strip()) for x in r.stdout.splitlines() if x.strip()]
    q.require(len(p)<=1,'multiple API listener identities')
    return p[0] if p else None

def api_restart(c,schemas,db,cfg):
    before=api_pid();q.require(before is not None,'API listener missing')
    job=prepare(c,cfg,40);rec=submit(c,schemas,job);e=rec['id'];end=time.monotonic()+cfg.timeout
    while time.monotonic()<end:
        a=observe(db,e)
        if a['state']=='RUNNING' and any(d['operation']=='progress' and d['ack'] for d in a['deliveries']):break
        q.require(a['state'] not in q.TERMINAL|{'RECONCILING'},'restart window missed');time.sleep(.3)
    else:raise q.Failure('no durable RUNNING state')
    print('I7F_RESTART_NOW: In the API terminal press Ctrl+C, then immediately rerun Start-I7FPilot.ps1 -Mode Api. Leave this terminal and worker alone.',flush=True)
    # Verify real listener disappearance/replacement while the execution is active.
    observed_down=False;after=None
    while time.monotonic()<end:
        current=api_pid();a=observe(db,e)
        if current!=before and a['state'] not in q.TERMINAL: observed_down=True
        if current is not None and current!=before and observed_down:after=current;break
        if a['state'] in q.TERMINAL and not observed_down: raise q.Failure('API restart was not observed during active execution')
        time.sleep(.4)
    q.require(after is not None and after!=before,'API replacement not verified')
    # Health may still be starting. Validate API identity through HTTPS, not process name alone.
    while time.monotonic()<end:
        try: c.request('GET','/api/me');break
        except (q.Failure,OSError,urllib.error.URLError):time.sleep(.5)
    else:raise q.Failure('replacement API unavailable')
    while time.monotonic()<end:
        a=observe(db,e)
        if a['state']=='RECONCILING' or (a['state'] in q.TERMINAL and a['quarantined']):
            record=n.wait_for_recovery(db,cfg,e);n.check_public(c,schemas,e,db);record.update({'case':'api-restart','settlement':'authorized-recovery','oldPid':before,'newPid':after});return record
        if a['state'] in q.TERMINAL:
            rec['endMs']=round((time.monotonic()-rec['start'])*1000)
            result=verify_success(c,schemas,db,cfg,job,rec);host.audit(WORKER);result.update({'case':'api-restart','settlement':'normal','oldPid':before,'newPid':after});return result
        time.sleep(.5)
    raise q.Failure('restart case not settled; preserve evidence')

def prepare_rows(db,e,worker):
    e=q.guid(e);worker=q.identifier(worker)
    return db.query(f"""SELECT json_build_object('prepares',(SELECT count(*) FROM research_environment_preflights f WHERE f.worker_id='{worker}' AND f.decision='PREPARE' AND f.recorded_at_utc>=e.submitted_at_utc AND f.recorded_at_utc<=COALESCE(e.completed_at_utc,now())), 'attempts',(SELECT count(*) FROM research_execution_attempts WHERE execution_id=e.id),'state',e.state) FROM research_executions e WHERE e.id='{e}'""")

def interrupt_case(c,schemas,db,cfg):
    control=cfg.control/'control';arm=control/'arm.json';evidence=control/'interrupted.json'
    q.require(arm.is_file() and not evidence.exists() and q.parse(arm.read_bytes())=={'digest':cfg.environment,'boundary':'unpublished-before-helper'},'interruption not armed')
    info=deployment.inspect(WORKER)
    q.require(info['Config']['Cmd']==['--config','/i7f/worker.json'] and deployment.daemon_path(deployment.mount(info['Mounts'],'/i7f-control',True)).parent.name==cfg.control.name,'wrong on-demand deployment')
    cache=deployment.STATE()/cfg.environment[7:]; volume='quantdesk-m05-env-'+cfg.environment[7:]
    q.require(not (cache/'receipt.json').exists() and volume not in n.docker('volume','ls','--format','{{.Name}}').splitlines(),'cache not cold')
    job=prepare(c,cfg);rec=submit(c,schemas,job);e=rec['id'];end=time.monotonic()+cfg.timeout
    while time.monotonic()<end:
        a=prepare_rows(db,e,cfg.worker);state=n.docker('inspect',WORKER,'--format','{{.State.Status}}')
        q.require(a['attempts']==0,'attempt allocated before preparation completed')
        if evidence.is_file() and state=='exited':break
        q.require(a['state']=='QUEUED','interruption window missed');time.sleep(.4)
    else:raise q.Failure('interruption not observed')
    q.require(a['prepares']>=1 and not arm.exists() and q.parse(evidence.read_bytes())=={'digest':cfg.environment,'boundary':'unpublished-before-helper'},'missing durable PREPARE/interruption evidence')
    q.require(not (cache/'receipt.json').exists() and not (deployment.STATE()/'.admin-lock').exists(),'unexpected publication or stale administrator lock')
    q.require(volume in n.docker('volume','ls','--format','{{.Name}}').splitlines(),'unpublished volume not retained')
    q.require(not n.docker('ps','-aq','--filter','volume='+volume),'unpublished volume has consumers')
    for prefix in ('quantdesk-m05-dependency-helper-','quantdesk-m05-dependency-smoke-'):
        q.require(not n.docker('ps','-aq','--filter','name='+prefix),'helper still present; manual reconciliation required')
    n.sole_owner(stopped=True);n.docker('start',WORKER)
    # No execution was launched; queue remains durable. Startup uses trusted W8
    # recoverUnpublished on a fresh PREPARE decision, not a fabricated receipt.
    poll_db(db,[rec],cfg.timeout)
    r=verify_success(c,schemas,db,cfg,job,rec,cold=True)
    q.require((cache/'receipt.json').is_file(),'reconstructed receipt missing')
    host.audit(WORKER)
    warm=q.run_case(c,schemas,db,cfg,'success',False);host.audit(WORKER)
    return {'case':'preparation-interruption-before-helper','interruptedBeforeAttempt':True,'recovered':r,'warm':warm}

def auth_status(origin,ca,body,headers):
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}),q.NoRedirect(),urllib.request.HTTPSHandler(context=ssl.create_default_context(cafile=ca)))
    req=urllib.request.Request(q.origin(origin)+'/internal/worker-adapter',data=json.dumps(body).encode(),headers={'Content-Type':'application/json',**headers},method='POST')
    try:
        with opener.open(req,timeout=5) as r:return r.status
    except urllib.error.HTTPError as e:return e.code

def auth_gate(c,cfg):
    body={'operation':'health','requestId':'i7f-auth-'+uuid.uuid4().hex,'workerId':cfg.worker,'payload':{}}
    cases={'missingBearer':{},'invalidBearer':{'Authorization':'Bearer '+uuid.uuid4().hex+uuid.uuid4().hex},'playerOnly':{'Cookie':'; '.join(f'{k}={v}' for k,v in c.cookies.items())}}
    result={k:auth_status(cfg.origin,cfg.ca_file,body,v) for k,v in cases.items()}
    q.require(set(result.values())=={401},'private worker authorization boundary failed')
    return {'case':'private-worker-auth-negative','statuses':result,'independentRecoveryCredentialRotation':'NOT_IMPLEMENTED'}

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('mode',choices=['queue','benchmark','api-restart','interrupt','auth']);p.add_argument('--origin',default='https://localhost:7257');p.add_argument('--ca-file');p.add_argument('--project',type=q.guid,required=True);p.add_argument('--worker',type=q.identifier,default='quantdesk-worker-01');p.add_argument('--environment',type=q.digest,required=True);p.add_argument('--profile',type=q.identifier,default='python-default');p.add_argument('--control',type=Path);p.add_argument('--batch',type=int,choices=[2],default=2);p.add_argument('--samples',type=int,choices=range(3,11),default=5);p.add_argument('--timeout',type=int,default=300);p.add_argument('--report',type=Path,required=True);p.add_argument('--confirm-disposable-test-project',action='store_true',required=True);cfg=p.parse_args();cfg.numerical=True
    deployment.check_report(cfg.report);q.require(120<=cfg.timeout<=600 and cfg.environment==deployment.DIGEST,'invalid pilot timeout/environment')
    q.require(cfg.mode!='interrupt' or cfg.control is not None,'control directory required')
    db=q.Database();schemas=q.Schemas();guard=require_pilot(cfg,db);client=n.make_client(cfg,guard)
    with cfg.report.open('x',encoding='utf-8') as out:
        if cfg.mode=='queue':record=queue_case(client,schemas,db,cfg);marker='M05_I7F_SERIAL_CONTENTION_OK'
        elif cfg.mode=='api-restart':record=api_restart(client,schemas,db,cfg);marker='M05_I7F_API_RESTART_OK'
        elif cfg.mode=='interrupt':record=interrupt_case(client,schemas,db,cfg);marker='M05_I7F_PREPARATION_INTERRUPTION_OK'
        elif cfg.mode=='auth':record=auth_gate(client,cfg);marker='M05_I7F_PRIVATE_AUTH_NEGATIVE_OK'
        else:
            start=time.monotonic();records=[]
            for _ in range(cfg.samples):
                r=q.run_case(client,schemas,db,cfg,'success',False);host.audit(WORKER);records.append(r);n.log_record(out,r)
            record=benchmark_summary(records,time.monotonic()-start);marker='M05_I7F_BENCHMARK_OK'
        n.log_record(out,record);n.log_record(out,{'marker':marker})

if __name__=='__main__':
    try:main()
    except (q.Failure,ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError) as e:
        print(str(e) if isinstance(e,q.Failure) else 'I7F stopped: '+type(e).__name__,file=sys.stderr);sys.exit(1)
