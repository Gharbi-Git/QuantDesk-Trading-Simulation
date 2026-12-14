"""Pure QEC 1.0 terminal/report mapping reference for the Phase 9 coordinator.

Never accepts researcher data as authority. The caller resolves trusted native
observations, persists evidence references and arbitrates the first stop cause.
No publishing, clock invention, database access or sandbox operations here.
"""
from datetime import datetime
import hashlib
import json
import re

LIMIT = 1048576
SAFE = 9007199254740991
STOP = {'USER_CANCELLED': 'CANCELLED', 'DEADLINE_EXCEEDED': 'TIMED_OUT',
        'RESOURCE_LIMIT': 'FAILED', 'POLICY_REVOKED': 'FAILED', 'INFRASTRUCTURE_FAILURE': 'FAILED'}
LOCAL_STOP = {'UserCancelled': 'USER_CANCELLED', 'DeadlineExceeded': 'DEADLINE_EXCEEDED',
              'ResourceLimit': 'RESOURCE_LIMIT', 'PolicyRevoked': 'POLICY_REVOKED',
              'InfrastructureFailure': 'INFRASTRUCTURE_FAILURE'}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def identity(value):
    require(isinstance(value, str) and re.fullmatch(r'[A-Za-z0-9_.:-]{1,128}', value), 'invalid QEC identity')
    return value


def timestamp(value):
    require(isinstance(value, str) and len(value) <= 40 and re.fullmatch(r'\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z', value), 'invalid UTC evidence time')
    return datetime.fromisoformat(value[:-1] + '+00:00')


def count(value):
    require(type(value) is int and 0 <= value <= SAFE, 'invalid evidence count')
    return value


def batch(evidence, facts):
    """Build complete initial report batch (sequence 1 onward).

    facts: exact record key; observedAt, cleanupEvidence; optional process
    {launched,startedAt,exitedAt,exitCode} with processStartedRef/processExitedRef;
    optional firstStopReason and stopEvidenceRef resolved by coordinator.
    Only ordinary verified results; recovery follows separate QEC recovery API.
    This reference assumes no public report has already been published. The
    coordinator must persist the generated batch and re-arbitrate terminal
    acceptance transactionally. Never reinterpret a private outputReport
    receipt as an existing public QEC sequence.
    """
    key = evidence['record']['key']
    require(facts['key'] == key, 'authority identity mismatch')
    require(evidence['requiresReconciliation'] is False and evidence['outcome'] not in {'RecoveredAfterWorkerLoss','ReconciliationRequired','NotCompleted'}, 'recovery required')
    for k in ('executionId','attemptId','workerId'):
        identity(key[k])
    fence = count(key['fenceGeneration']); require(fence > 0, 'invalid fence')
    observed = timestamp(facts['observedAt'])
    cleanup = facts['cleanupEvidence']
    require(set(cleanup) == {'sandboxDisposition','verifiedAt','evidenceRef'}, 'invalid cleanup facts')
    identity(cleanup['evidenceRef']); verified = timestamp(cleanup['verifiedAt'])
    require(verified <= observed, 'cleanup after report')
    launched = evidence['gateReleased'] is True
    process = facts.get('process', {'launched': False})
    require(process['launched'] is launched, 'launch evidence conflict')
    if launched:
        require(set(process) == {'launched','startedAt','exitedAt','exitCode'}, 'verified exit facts required')
        require(type(process['exitCode']) is int and -2147483648 <= process['exitCode'] <= 2147483647 and process['exitCode'] == evidence['processExitCode'], 'exit evidence conflict')
        require(timestamp(process['startedAt']) <= timestamp(process['exitedAt']) <= verified, 'process timestamp conflict')
        identity(facts['processStartedRef']); identity(facts['processExitedRef'])
    else:
        require(process == {'launched':False}, 'unlaunched process cannot have exit fields')
    expected = 'NEVER_CREATED' if evidence.get('neverAllocated') is True else 'REMOVED'
    require(cleanup['sandboxDisposition'] == expected, 'cleanup disposition conflict')
    require((expected == 'NEVER_CREATED' and not launched and not evidence['sandboxRemoved']) or
            (expected == 'REMOVED' and evidence['sandboxRemoved'] is True and evidence['sourceDisposed'] is True), 'cleanup not established')
    stop = facts.get('firstStopReason')
    local = evidence.get('stopReason')
    require(local is None or local in LOCAL_STOP, 'unknown native stop')
    if local is not None or evidence.get('stopDirective') is not None:
        require(stop in STOP, 'authority must arbitrate observed stop')
    if stop is not None:
        require(stop in STOP, 'invalid authoritative stop'); identity(facts['stopEvidenceRef'])
    if evidence.get('controlSignal') in ('CoordinationAuthorityLost', 'OwnershipAuthorityLost', 'CoordinationAuthorityUnverified'):
        raise ValueError('lost authority requires recovery')
    streams = {}; texts = {}; total = 0
    for name in ('stdout','stderr'):
        captured=count(evidence[name+'CapturedBytes']); seen=count(evidence[name+'ObservedBytes'])
        require(captured <= seen, 'stream counters conflict')
        streams[name]={'capturedBytes':captured,'discardedBytes':seen-captured}
        text=evidence[name]; require(isinstance(text,str), 'invalid output text')
        size=len(text.encode('utf-8')); require(size <= captured*3 and (captured==0 or size>0), 'decoded output conflicts with raw capture')
        total += captured; texts[name]=text
    require(total == count(evidence['capturedBytes']) and total <= LIMIT and sum(count(evidence[n+'ObservedBytes']) for n in streams)==count(evidence['observedBytes']), 'combined output counters conflict')
    capture=evidence['captureStatus']
    reason=None
    if not launched:
        require(total==0 and not any(texts.values()), 'unlaunched output cannot publish')
        status='NOT_APPLICABLE'; streams={n:{'capturedBytes':0} for n in streams}
    elif capture=='Complete':
        require(not any(s['discardedBytes'] for s in streams.values()), 'complete output cannot have discarded bytes');status='COMPLETE'
    elif capture in {'Partial','Unavailable'}:
        status=capture.upper();require(status!='UNAVAILABLE' or total==0, 'unavailable output cannot retain bytes')
        reason='OUTPUT_LIMIT' if any(s['discardedBytes'] for s in streams.values()) and evidence['observedBytes']>LIMIT else 'COLLECTION_FAILED'
    else:
        raise ValueError('unsupported capture status')
    # QEC lifecycle oracle bounds published UTF-8 as well as captured raw bytes.
    # Reject rather than silently cut replacement-expanded data or lie about counts.
    require(sum(len(t.encode('utf-8')) for t in texts.values())<=LIMIT,'encoded output budget requires coordinator truncation policy')
    outcome=evidence['outcome']
    success=outcome=='Succeeded'
    require(not success or (launched and process['exitCode']==0 and capture=='Complete' and evidence.get('oomKilled') is not True), 'contradictory success')
    if stop is not None:
        state=STOP[stop]
    else:
        require(outcome not in {'Cancelled','TimedOut','PolicyRevoked','StoppedByControl','ResourceLimit'}, 'unresolved stop classification')
        state='SUCCEEDED' if success else 'FAILED'
    output={'status':status,**streams}
    if reason: output['reason']=reason
    usage={}
    if launched and evidence.get('cpuUsageUsec') is not None: usage['cpuTimeMs']=count(evidence['cpuUsageUsec'])//1000
    # Last memory sample is not a peak; do not publish it as one.
    proposal={'proposedState':state,'process':process,'output':output,'diagnostics':[],
              'structuredResults':{'status':'DISABLED'},'artifacts':{'status':'DISABLED','entries':[]},
              'resourceUsage':usage,'cleanupEvidence':cleanup}
    if stop: proposal['stopReason']=stop
    if state=='FAILED':
        if stop=='POLICY_REVOKED': code='POLICY_REVOKED'
        elif evidence.get('oomKilled') is True: code='MEMORY_LIMIT_EXCEEDED'
        elif stop=='RESOURCE_LIMIT' or outcome in {'ResourceLimit','OutputLimit'}: code='FINALIZATION_FAILED'
        elif outcome=='Failed': code='PROCESS_FAILED'
        elif outcome=='PreparationFailed': code='PREPARATION_FAILED'
        elif outcome=='InvalidAssignment': code='SOURCE_INVALID'
        else: code='INFRASTRUCTURE_FAILURE'
        proposal['error']={'code':code,'message':'Execution did not complete successfully under the authorized policy.','retryable':False}
    prefix=hashlib.sha256(json.dumps(key,sort_keys=True,separators=(',',':')).encode()).hexdigest()
    reports=[]
    def add(kind,payload):
        seq=len(reports)+1; require(seq<=4096,'report limit')
        reports.append({'contractVersion':'1.0','executionId':key['executionId'],'attemptId':key['attemptId'],'fenceGeneration':fence,'reportId':f'w8-{prefix}-{seq}','reportSequence':seq,'observedAt':facts['observedAt'],'type':kind,'payload':payload})
    if launched:
        add('PROCESS_STARTED',{'startedAt':process['startedAt'],'evidenceRef':facts['processStartedRef']})
        for name,text in texts.items():
            while text:
                # Slice by encoded bytes without splitting a Unicode scalar.
                end=min(len(text),16384)
                while len(text[:end].encode('utf-8'))>16384: end=max(1,end//2)
                add(name.upper(),{'text':text[:end]});text=text[end:]
        if reason: add('OUTPUT_TRUNCATED',{'channel':'COMBINED','reason':reason})
    if stop: add('STOP_OBSERVED',{'reason':stop,'evidenceRef':facts['stopEvidenceRef']})
    if launched: add('PROCESS_EXITED',{'process':process,'evidenceRef':facts['processExitedRef']})
    elif not stop: add('FINALIZATION_OBSERVED',{'stage':'STARTED'})
    add('FINALIZATION_OBSERVED',{'stage':'CLEANUP_VERIFIED','cleanupEvidence':cleanup})
    add('TERMINAL_PROPOSAL',proposal)
    return reports
