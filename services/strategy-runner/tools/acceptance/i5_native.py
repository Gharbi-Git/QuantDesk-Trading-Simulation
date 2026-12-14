"""I5 authority acceptance. Runs only against the exclusive disposable P9B8 pilot.
No worker credentials, DB writes, clipboard access, or researcher-controlled faults.
"""
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime
import json
import re
import subprocess
import sys
import time
import uuid
from pathlib import Path

import p9b_native as q


def timestamp(value):
    q.require(isinstance(value, str), 'missing authority timestamp')
    result = datetime.fromisoformat(value.replace('Z', '+00:00'))
    q.require(result.tzinfo is not None, 'authority timestamp lacks timezone')
    return result


def audit_authority(db, execution):
    e = q.guid(execution)
    return db.query(f"""SELECT json_build_object(
      'state',e.state,'stopReason',e.stop_reason,'resultPresent',e.result_json IS NOT NULL,
      'attemptId',a.id,'fence',a.fence_generation,'released',a.released_at_utc IS NOT NULL,
      'quarantined',a.quarantined,'worker',a.worker_id,
      'ownershipExpires',a.lease_expires_at_utc,'releasedAt',a.released_at_utc,
      'cleanupDeadline',a.cleanup_deadline_utc,
      'claimId',(SELECT request_id FROM research_worker_claim_receipts WHERE attempt_id=a.id),
      'receipts',COALESCE((SELECT json_agg(json_build_object('id',r.request_id,
          'directive',r.directive,'fence',r.fence_generation,'executionExpires',r.lease_expires_at_utc,
          'ownershipExpires',r.ownership_expires_at_utc) ORDER BY r.request_id)
          FROM research_worker_renewal_receipts r WHERE r.attempt_id=a.id),'[]'::json),
      'attempts',(SELECT count(*) FROM research_execution_attempts WHERE execution_id=e.id),
      'outstanding',(SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL))
      FROM research_executions e LEFT JOIN research_execution_attempts a ON a.execution_id=e.id WHERE e.id='{e}'""")


def verify_receipts(a, worker, minimum=1):
    q.require(a['attempts'] == 1 and a['worker'] == worker and a['claimId'], 'missing exclusive claim identity')
    prefix = a['claimId'] + '-lease-'
    by_sequence = {}
    for r in a['receipts']:
        q.require(r['id'].startswith(prefix), 'renewal not bound to claim')
        suffix = r['id'][len(prefix):]
        q.require(bool(re.fullmatch(r'0|[1-9][0-9]*', suffix)), 'invalid renewal sequence')
        seq = int(suffix)
        q.require(seq not in by_sequence and r['fence'] == 1, 'duplicate sequence or stale fence accepted')
        by_sequence[seq] = r
    q.require(sorted(by_sequence) == list(range(len(by_sequence))), 'renewal sequence gap')
    runs, stops, split = [], [], 0
    for n in range(len(by_sequence)):
        r = by_sequence[n]
        compute = timestamp(r['executionExpires'])
        own = timestamp(r['ownershipExpires'])
        q.require(compute <= own, 'execution authorization exceeds ownership')
        if r['directive'] == 'RUN_ALLOWED':
            q.require(not stops, 'computation authority revived after STOP_ONLY')
            runs.append(own)
            split += int(compute < own)
        else:
            q.require(r['directive'] == 'STOP_ONLY', 'unexpected durable directive')
            q.require(compute == own, 'STOP_ONLY wire TTL mismatch')
            stops.append(own)
    q.require(len(runs) >= minimum, 'insufficient independent RUN_ALLOWED receipts')
    if minimum > 1:
        q.require(len(set(runs)) >= minimum, 'renewals did not extend distinct ownership caps')
    return {'runGrants':len(runs),'stopGrants':len(stops),'splitGrants':split,'renewalReceipts':len(by_sequence)}


def verify_release(a):
    q.require(a['fence'] == 1 and a['released'] is True and a['quarantined'] is False
              and a['outstanding'] == 0, 'unreleased or quarantined authority')
    q.require(timestamp(a['releasedAt']) < timestamp(a['ownershipExpires']), 'release outside ownership authority')


def docker_ids(args):
    r = subprocess.run(['docker', *args], cwd=q.ROOT, capture_output=True, text=True, timeout=15)
    q.require(r.returncode == 0, 'Docker inventory failed')
    return [x for x in r.stdout.splitlines() if x.strip()]


def verify_inventory(execution):
    label = 'label=io.quantdesk.execution=' + q.guid(execution)
    q.require(not docker_ids(['ps','-aq','--filter',label]), 'attempt container remains')
    q.require(not docker_ids(['volume','ls','-q','--filter',label]), 'attempt volume remains')


def concurrent_replay(client, cfg, path, request, key, receipt):
    # Independent HTTP clients, same PLAYER session, no shared mutable cookie jar.
    def replay():
        peer = q.Client(cfg.origin, cfg.ca_file, client.cookies.copy())
        peer.csrf = client.csrf
        return peer.request('POST', path, (200,), request, key)
    with ThreadPoolExecutor(max_workers=3) as pool:
        replies = list(pool.map(lambda _: replay(), range(3)))
    q.require(all(reply == receipt for reply in replies), 'concurrent idempotent replay changed receipt')


def prepare(client, cfg, name):
    marker = 'QD_I5_' + uuid.uuid4().hex
    delay = 32 if name == 'extended-renewal' else 90
    # Distinct completion marker allows the fault test to reject completion
    # after a failed RUN_ALLOWED response. Output is bounded and non-sensitive.
    code = f"import time\nprint({marker!r}, flush=True)\ntime.sleep({delay})\nprint('I5_NORMAL_COMPLETION', flush=True)\n"
    prefix = f'/api/research/projects/{cfg.project}'
    old = client.request('GET', prefix + '/workspace')
    q.require(old['project']['id'] == cfg.project and old['project']['name'].startswith('P9B8-'), 'disposable project required')
    previous = old['revision']['id'] if old['revision'] else None
    saved = client.request('PUT',prefix+'/workspace',body={'expectedRevisionId':previous,'workspace':{'nodes':[{'id':'i5-main','parentId':None,'name':'main.py','kind':'file','content':code}]}})
    rev = q.guid(saved['revision']['id']); archive = q.digest(saved['revision']['archiveDigest'])
    request = {'contractVersion':'1.0','projectId':cfg.project,'expectedRevision':rev,'entryPointFileId':'i5-main','mode':'SCRIPT','environmentProfileId':cfg.profile,'resourceProfileId':'standard','parameters':{},'datasets':[]}
    key = 'i5-' + uuid.uuid4().hex
    print(f'{name}: submitting revision={rev} idempotencyKey={key}', flush=True)
    receipt = client.request('POST',prefix+'/executions',(202,),request,key)
    return marker,prefix,rev,archive,request,key,receipt


def write_arm(control, execution):
    q.require(control.is_dir() and not any(control.iterdir()), 'fault control must be a fresh empty directory')
    tmp = control / 'arm.tmp'
    with tmp.open('x', encoding='ascii') as out:
        json.dump({'executionId':q.guid(execution)}, out)
    tmp.replace(control/'arm.json')


def read_fault(control, execution, a):
    marker = control/'dropped.json'
    q.require(marker.is_file(), 'fault was not injected; no outage acceptance')
    evidence = q.parse(marker.read_bytes())
    q.require(evidence['executionId'] == execution and evidence['attemptId'] == a['attemptId']
              and evidence['directive'] == 'RUN_ALLOWED' and evidence['fence'] == 1,
              'fault evidence identity mismatch')
    q.require(any(r['id'] == evidence['requestId'] and r['directive'] == 'RUN_ALLOWED' for r in a['receipts']),
              'dropped response not backed by committed receipt')
    replay = control/'replayed.json'
    if replay.exists():
        q.require(q.parse(replay.read_bytes()) == evidence, 'fault replay identity mismatch')
    return {'droppedRequestId': evidence['requestId'], 'exactReplayObserved': replay.exists()}


def run_case(client, schemas, db, cfg, name):
    start = time.monotonic()
    marker,prefix,rev,archive,request,key,receipt = prepare(client,cfg,name)
    schemas.check('receipt',receipt)
    q.require(receipt['state'] == 'QUEUED', 'unexpected admission state')
    execution = q.guid(receipt['executionId'])
    print(f'{name}: execution={execution}', flush=True)
    fault = name == 'renewal-response-loss'
    if fault:
        write_arm(cfg.fault_control, execution)
    concurrent_replay(client,cfg,prefix+'/executions',request,key,receipt)
    conflict = client.request('POST',prefix+'/executions',(409,),dict(request,entryPointFileId='i5-other'),key)
    schemas.check('error',conflict)
    q.require(conflict['error']['code'] == 'IDEMPOTENCY_CONFLICT','conflicting replay accepted')
    path = '/api/research/executions/' + execution
    observed = False; cancelled = False; state_revision = 0
    while time.monotonic() - start < cfg.timeout:
        status = client.request('GET',path)
        schemas.check('status',status)
        q.require(status['executionId'] == execution and status['stateRevision'] >= state_revision,'state identity or revision regression')
        state_revision = status['stateRevision']; state = status['state']
        if state == 'RUNNING':
            observed = True
            if name == 'cancel-replay' and not cancelled:
                time.sleep(2)
                a = client.request('POST',path+'/cancel')
                b = client.request('POST',path+'/cancel')
                for v in (a,b):
                    schemas.check('status',v)
                    q.require(v['executionId'] == execution and v.get('stopReason') == 'USER_CANCELLED','cancel lost durable authority')
                q.require(b['stateRevision'] >= a['stateRevision'],'cancel replay regressed state')
                cancelled = True
        if state == 'RECONCILING' or state in q.TERMINAL:
            break
        time.sleep(.25)
    else:
        raise q.Failure('execution did not settle; retain evidence, do not resubmit')
    a = audit_authority(db,execution)
    counts = verify_receipts(a,cfg.worker,3 if name == 'extended-renewal' else 1)
    if fault:
        info = read_fault(cfg.fault_control,execution,a)
        q.require(observed or a['claimId'], 'fault did not affect an assigned attempt')
        q.require(state != 'SUCCEEDED', 'computation reported success after failed renewal')
        if state == 'RECONCILING':
            # Deliberate fail-closed outcome: this is NOT a complete settlement.
            q.require(a['state'] == state and a['fence'] == 2 and a['quarantined'] is True and a['released'] is False
                      and a['resultPresent'] is False and a['outstanding'] == 1,'uncertain authority released or published a result')
            client.request('GET',path+'/result',(409,))
            verify_inventory(execution)
            return {'case':name,'executionId':execution,'state':state,'outcome':'CONTAINED_REQUIRES_I6',**counts,**info}
        # Only an independently proven terminal failure is acceptable here.
        # Never classify local transport loss as a user cancellation or timeout.
        q.require(state == 'FAILED' and status.get('stopReason') in (None,'INFRASTRUCTURE_FAILURE','POLICY_REVOKED'), 'transport failure misclassified')
        result = client.request('GET',path+'/result')
        q.verify_public_status(schemas,status,result)
        events = q.collect_events(client,schemas,path,execution,status['latestEventSequence'])
        q.verify(events,result,status,db.audit(execution,cfg.worker),cfg.worker,rev,archive,cfg.environment,'FAILED',marker,False,None,schemas)
        verify_release(a); verify_inventory(execution)
        stdout = ''.join(e['payload']['text'] for e in events if e['type']=='STDOUT')
        q.require('I5_NORMAL_COMPLETION' not in stdout,'computation resumed after lost response')
        return {'case':name,'executionId':execution,'state':state,'outcome':'SETTLED',**counts,**info}
    expected = {'extended-renewal':'SUCCEEDED','cancel-replay':'CANCELLED','deadline':'TIMED_OUT'}[name]
    q.require(observed and state == expected and (name != 'cancel-replay' or cancelled),'unexpected live terminal state')
    result = client.request('GET',path+'/result')
    q.verify_public_status(schemas,status,result)
    q.require(client.request('GET',path+'/result') == result,'terminal read replay changed')
    events = q.collect_events(client,schemas,path,execution,status['latestEventSequence'])
    q.verify(events,result,status,db.audit(execution,cfg.worker),cfg.worker,rev,archive,cfg.environment,expected,marker,False,0 if expected=='SUCCEEDED' else None,schemas)
    verify_release(a); verify_inventory(execution)
    if name == 'deadline':
        q.require(counts['splitGrants'] >= 1,'no durable split execution/ownership cap observed')
    stdout = ''.join(e['payload']['text'] for e in events if e['type']=='STDOUT')
    q.require(('I5_NORMAL_COMPLETION' in stdout) == (expected=='SUCCEEDED'),'unexpected computation completion marker')
    history = client.request('GET',prefix+'/executions?limit=100')
    matches = [x['status'] for x in history if x['status']['executionId']==execution]
    q.require(len(matches)==1,'history duplicate or missing')
    q.verify_public_status(schemas,matches[0],result)
    return {'case':name,'executionId':execution,'state':state,'elapsedMs':round((time.monotonic()-start)*1000),**counts}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--origin',required=True); p.add_argument('--ca-file')
    p.add_argument('--project',type=q.guid,required=True); p.add_argument('--worker',type=q.identifier,required=True)
    p.add_argument('--environment',type=q.digest,required=True); p.add_argument('--profile',type=q.identifier,required=True)
    p.add_argument('--report',type=Path,required=True); p.add_argument('--timeout',type=int,default=300)
    p.add_argument('--fault-control',type=Path,help='fresh directory mounted as /i5-control only in dedicated fault worker')
    p.add_argument('--confirm-disposable-test-project',required=True,action='store_true')
    cfg = p.parse_args()
    q.require(120 <= cfg.timeout <= 600,'invalid acceptance timeout')
    q.require(cfg.report.is_absolute() and not cfg.report.exists() and not cfg.report.resolve().is_relative_to(q.ROOT),'new report outside repo required')
    if cfg.fault_control:
        q.require(cfg.fault_control.is_absolute() and not cfg.fault_control.resolve().is_relative_to(q.ROOT)
                  and cfg.fault_control.is_dir() and not any(cfg.fault_control.iterdir()),'fresh external fault directory required')
    db = q.Database(); schemas = q.Schemas(); guard = db.guard(cfg.project,cfg.worker)
    q.require(guard['database']=='quantdesk_m03_test' and guard['migration']==q.MIGRATION and guard['worker'] is True
              and guard['active']==guard['pending']==0 and (guard['name'] or '').startswith('P9B8-'),'pilot DB guard failed')
    # Explicit manual paste; no clipboard access. Accept raw or named header.
    raw = input('Paste fresh local PLAYER session cookie (visible; do not share logs): ').strip()
    q.require(bool(raw),'cookie required')
    client = q.Client(cfg.origin,cfg.ca_file,q.session_cookies(raw if raw.startswith('QuantDesk.Session=') else 'QuantDesk.Session='+raw))
    client.request('GET','/api/me')
    workspace = client.request('GET',f'/api/research/projects/{cfg.project}/workspace')
    q.require(workspace['project']['name']==guard['name'] and workspace['project']['currentRevisionId']==guard['revision'],'API and database disagree')
    client.csrf = client.request('GET','/api/auth/csrf')['csrfToken']
    names = ['renewal-response-loss'] if cfg.fault_control else ['extended-renewal','cancel-replay','deadline']
    with cfg.report.open('x',encoding='utf-8') as out:
        for name in names:
            record = run_case(client,schemas,db,cfg,name)
            out.write(json.dumps(record)+'\n'); out.flush()
            print(json.dumps(record),flush=True)
            if record.get('outcome') == 'CONTAINED_REQUIRES_I6':
                print('M05_I5_FAULT_CONTAINED_REQUIRES_I6',flush=True)
                return 2
        marker = 'M05_I5_FAULT_SETTLED_OK' if cfg.fault_control else 'M05_I5_LIVE_AUTHORITY_OK'
        out.write(json.dumps({'marker':marker,'cases':len(names)})+'\n')
        print(marker,flush=True)
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (q.Failure,ValueError,KeyError,OSError,subprocess.SubprocessError) as exc:
        print(str(exc) if isinstance(exc,q.Failure) else f'I5 stopped: {type(exc).__name__}',file=sys.stderr)
        sys.exit(1)
