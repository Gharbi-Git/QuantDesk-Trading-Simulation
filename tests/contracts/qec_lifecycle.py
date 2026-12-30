"""Test-only serial execution coordinator oracle. No I/O, real auth or sandbox.
Time is injected in integer milliseconds. Calls represent atomic transactions.
"""
from copy import deepcopy
from dataclasses import dataclass, field
from threading import RLock
from functools import wraps
import qec_semantics as sem
from qec_wire_policy import parsed_submission_digest

TERMINAL = frozenset({'SUCCEEDED','FAILED','CANCELLED','TIMED_OUT'})
ACTIVE = frozenset({'PREPARING','RUNNING','STOPPING','FINALIZING'})
TRANSITIONS = {
    'QUEUED': {'PREPARING','CANCELLED','TIMED_OUT','FAILED'},
    'PREPARING': {'RUNNING','STOPPING','FINALIZING','RECONCILING'},
    'RUNNING': {'STOPPING','FINALIZING','RECONCILING'},
    'STOPPING': {'FINALIZING','RECONCILING'},
    'FINALIZING': TERMINAL | {'STOPPING','RECONCILING'},
    'RECONCILING': TERMINAL,
}
STOP_OUTCOME = {'USER_CANCELLED':'CANCELLED','DEADLINE_EXCEEDED':'TIMED_OUT',
                'RESOURCE_LIMIT':'FAILED','POLICY_REVOKED':'FAILED','INFRASTRUCTURE_FAILURE':'FAILED'}

class Rejected(ValueError): pass

def require(ok, code):
    if not ok: raise Rejected(code)

def atomic(fn):
    @wraps(fn)
    def wrapped(self,*a,**kw):
        with self.lock:
            return deepcopy(fn(self,*a,**kw))
    return wrapped

@dataclass
class Execution:
    id: str
    owner: str
    spec: dict
    submitted: int
    queue_deadline: int
    state: str = 'QUEUED'
    revision: int = 1
    events: list = field(default_factory=lambda:[(1,'STATE_CHANGED','QUEUED')])
    worker: str | None = None
    attempt: str | None = None
    fence: int = 0
    lease_until: int = 0
    prep_until: int = 0
    absolute_until: int = 0
    final_until: int | None = None
    launched: bool = False
    started: int | None = None
    exited: dict | None = None
    cleanup: dict | None = None
    stop: tuple | None = None
    reports: dict = field(default_factory=dict)
    renewals: dict = field(default_factory=dict)
    recoveries: dict = field(default_factory=dict)
    outcome: dict | None = None
    captured: int = 0
    acked: bool = False

class Coordinator:
    def __init__(self, *, capacity=2, workers=None, recovery_authorities=('recovery-service',)):
        self.lock=RLock(); self.now=0; self.capacity=capacity
        self.workers=workers if workers is not None else {'worker-a':sem.BASE,'worker-b':sem.BASE}
        self.recovery_authorities=set(recovery_authorities)
        self.executions={}; self.keys={}; self.claims={}

    def _event(self,e,kind,value): e.events.append((len(e.events)+1,kind,deepcopy(value)))
    def _transition(self,e,state):
        require(state in TRANSITIONS.get(e.state,()),'ILLEGAL_TRANSITION')
        e.state=state; e.revision+=1; self._event(e,'STATE_CHANGED',state)
        if state=='FINALIZING' and e.final_until is None: e.final_until=self.now+30_000
    def _terminal(self,e,state,proposal=None):
        self._transition(e,state)
        e.outcome={'state':state,'completedMs':self.now,'proposal':deepcopy(proposal)}
        self._event(e,'RESULT_AVAILABLE',state); self._event(e,'EXECUTION_COMPLETED',state)
    def _reconcile(self,e):
        if e.state in ACTIVE:
            e.fence+=1; self._transition(e,'RECONCILING')
    def _stop(self,e,reason):
        require(reason in STOP_OUTCOME,'INVALID_STOP')
        if e.state in TERMINAL or e.stop: return
        e.stop=(reason,self.now,e.revision+1)
        if e.state=='QUEUED': self._terminal(e,STOP_OUTCOME[reason])
        elif e.state=='RECONCILING':
            e.revision+=1; self._event(e,'STATE_CHANGED','RECONCILING')
        else:
            self._transition(e,'STOPPING')
            if e.final_until is None: e.final_until=self.now+30_000
    def _tick(self,e):
        if e.state=='QUEUED' and self.now>=e.queue_deadline: self._stop(e,'DEADLINE_EXCEEDED')
        if e.state not in ACTIVE:return
        # When the simulated clock jumps, preserve which deadline occurred first.
        stage_deadline=(e.prep_until if e.state=='PREPARING' else
                        min(e.absolute_until,e.started+e.spec['resources']['limits']['wallTimeMs']) if e.state=='RUNNING' else e.final_until)
        if stage_deadline is not None and stage_deadline<=self.now and stage_deadline<=e.lease_until:
            if e.state in {'PREPARING','RUNNING'}:
                self._stop(e,'DEADLINE_EXCEEDED')
            else:
                if not e.stop: self._stop(e,'DEADLINE_EXCEEDED')
                self._reconcile(e); return
        if self.now>=e.lease_until: self._reconcile(e)
    @atomic
    def advance(self,now):
        require(type(now) is int and now>=self.now,'CLOCK_REGRESSION')
        self.now=now
        for e in self.executions.values(): self._tick(e)
    @atomic
    def submit(self,owner,key,intent,spec,*,admitted=True):
        k=(owner,key)
        fingerprint=parsed_submission_digest(intent)
        if k in self.keys:
            old,eid=self.keys[k]; require(old==fingerprint,'IDEMPOTENCY_CONFLICT'); return eid
        require(admitted,'ADMISSION_REJECTED')
        sem.submission(intent,{'SCRIPT'},sem.BASE); sem.specification(spec)
        require(intent['projectId']==spec['source']['projectId'] and intent['expectedRevision']==spec['source']['revisionId'] and intent['entryPointFileId']==spec['source']['entryPointFileId'] and intent['mode']==spec['mode'],'SPECIFICATION_MISMATCH')
        require(sum(e.owner==owner and e.state=='QUEUED' for e in self.executions.values())<2,'QUOTA_EXCEEDED')
        eid=f'execution-{len(self.executions)+1:03d}'
        self.executions[eid]=Execution(eid,owner,deepcopy(spec),self.now,self.now+120_000)
        self.keys[k]=(fingerprint,eid); return eid
    def _owned(self,owner,eid):
        e=self.executions.get(eid); require(e is not None and e.owner==owner,'ACCESS_DENIED'); return e
    @atomic
    def read(self,owner,eid): return self._owned(owner,eid)
    @atomic
    def cancel(self,owner,eid):
        e=self._owned(owner,eid); self._tick(e); self._stop(e,'USER_CANCELLED'); return e.state
    def _authority(self,e):
        return {'PREPARING':'RUN_ALLOWED','RUNNING':'RUN_ALLOWED','STOPPING':'STOP_ONLY','FINALIZING':'FINALIZE_ONLY'}[e.state]
    def _active(self,e,worker,attempt,fence):
        require(worker in self.workers and worker==e.worker,'WORKER_UNAUTHORIZED')
        self._tick(e)
        require(e.state in ACTIVE and e.attempt==attempt and e.fence==fence,'ATTEMPT_STALE')
    @atomic
    def claim(self,worker,claim_id,capabilities):
        require(worker in self.workers,'WORKER_UNAUTHORIZED')
        k=(worker,claim_id); caps=frozenset(capabilities)
        require(caps<=set(self.workers[worker]),'WORKER_UNAUTHORIZED')
        if k in self.claims:
            old,eid=self.claims[k]; require(old==caps,'REPORT_CONFLICT')
            if eid is None:return None
            e=self.executions[eid]; self._active(e,worker,e.attempt,1)
            require(e.state=='PREPARING' and not e.launched,'ATTEMPT_STALE'); return e.id,e.attempt,e.fence
        for e in self.executions.values(): self._tick(e)
        reserved=[e for e in self.executions.values() if e.state in ACTIVE|{'RECONCILING'}]
        if len(reserved)<self.capacity:
            for e in self.executions.values():
                if e.state!='QUEUED' or any(r.owner==e.owner for r in reserved) or not set(e.spec['requiredCapabilities'])<=caps:continue
                e.worker=worker; e.attempt=f'{e.id}-attempt-1'; e.fence=1
                e.prep_until=self.now+60_000; e.absolute_until=e.prep_until+e.spec['resources']['limits']['wallTimeMs']
                e.lease_until=min(self.now+15_000,e.absolute_until)
                self._transition(e,'PREPARING'); self.claims[k]=(caps,e.id); return e.id,e.attempt,e.fence
        self.claims[k]=(caps,None); return None
    @atomic
    def renew(self,worker,eid,attempt,fence,renewal_id):
        e=self.executions.get(eid); require(e is not None,'ATTEMPT_STALE'); self._active(e,worker,attempt,fence)
        authority=self._authority(e)
        if renewal_id in e.renewals:
            response=e.renewals[renewal_id]
            require(response[0]==authority and self.now<response[1],'ATTEMPT_STALE')
            return response
        deadline=(min(e.absolute_until,e.prep_until) if e.state=='PREPARING' else min(e.absolute_until,e.started+e.spec['resources']['limits']['wallTimeMs'])) if authority=='RUN_ALLOWED' else e.final_until
        require(deadline is not None and self.now<deadline,'ATTEMPT_STALE')
        e.lease_until=min(self.now+15_000,deadline)
        response=(authority,e.lease_until,e.stop); e.renewals[renewal_id]=response; return response
    @atomic
    def acknowledge_stop(self,worker,eid,attempt,fence,revision):
        e=self.executions.get(eid); require(e is not None,'ATTEMPT_STALE'); self._active(e,worker,attempt,fence)
        require(e.stop is not None and e.stop[2]==revision,'INVALID_DIRECTIVE'); e.acked=True
        return e.state
    @atomic
    def report(self,worker,r,*,verified=False):
        """r is structurally validated by caller. verified represents independent trusted evidence, NOT a wire field."""
        e=self.executions.get(r['executionId']); require(e is not None,'ATTEMPT_STALE'); rid=r['reportId']
        require(worker in self.workers and worker==e.worker,'WORKER_UNAUTHORIZED')
        require(r['attemptId']==e.attempt,'ATTEMPT_STALE')
        if rid in e.reports:
            prior,receipt=e.reports[rid]; require(sem.json_equal(prior,r),'REPORT_CONFLICT'); return receipt
        self._active(e,worker,r['attemptId'],r['fenceGeneration'])
        seq=r['reportSequence']; require(seq==len(e.reports)+1,'REPORT_SEQUENCE_GAP')
        # Apply report on a private transaction copy; validation failure has no partial effects.
        e=deepcopy(e); p=r['payload']; kind=r['type']; receipt='ACCEPTED'
        if kind=='PROCESS_STARTED':
            require(e.state in {'PREPARING','STOPPING'} and not e.launched and e.cleanup is None,'ILLEGAL_REPORT')
            require(verified,'EVIDENCE_UNVERIFIED'); e.launched=True; e.started=self.now
            if e.state=='PREPARING': self._transition(e,'RUNNING')
        elif kind=='PROCESS_EXITED':
            require(e.state in {'RUNNING','STOPPING','PREPARING'} and e.launched and e.exited is None,'ILLEGAL_REPORT')
            require(verified and p['process']['launched'],'EVIDENCE_UNVERIFIED'); e.exited=deepcopy(p['process'])
            if e.state!='STOPPING':self._transition(e,'FINALIZING')
        elif kind=='STOP_OBSERVED':
            require(verified,'EVIDENCE_UNVERIFIED'); self._stop(e,p['reason'])
        elif kind=='FINALIZATION_OBSERVED':
            stage=p['stage']
            if stage=='CLEANUP_UNCERTAIN':self._reconcile(e)
            elif stage=='STARTED':
                require(e.state=='PREPARING' and not e.launched or e.state=='FINALIZING','ILLEGAL_REPORT')
                if e.state=='PREPARING':self._transition(e,'FINALIZING')
            else:
                require(verified,'EVIDENCE_UNVERIFIED')
                require(e.state in {'STOPPING','FINALIZING'} and (not e.launched or e.exited is not None),'ILLEGAL_REPORT')
                require(not(e.launched and p['cleanupEvidence']['sandboxDisposition']=='NEVER_CREATED'),'EVIDENCE_CONTRADICTION')
                require(e.cleanup is None or e.cleanup==p['cleanupEvidence'],'EVIDENCE_CONTRADICTION')
                e.cleanup=deepcopy(p['cleanupEvidence'])
                if e.state=='STOPPING':self._transition(e,'FINALIZING')
        elif kind=='TERMINAL_PROPOSAL':
            sem.terminal_report(r,e.spec)
            require(e.state=='FINALIZING' and verified and e.cleanup is not None,'FINALIZATION_REQUIRED')
            require(e.cleanup==p['cleanupEvidence'] and e.launched==p['process']['launched'] and (not e.launched or e.exited==p['process']),'EVIDENCE_CONTRADICTION')
            outcome=STOP_OUTCOME[e.stop[0]] if e.stop else ('SUCCEEDED' if e.launched and e.exited.get('exitCode')==0 and 'error' not in p else 'FAILED')
            require(p.get('stopReason')==(e.stop[0] if e.stop else None) and p['proposedState']==outcome,'OUTCOME_CONFLICT')
            self._terminal(e,outcome,p); receipt='TERMINAL_COMMITTED'
        elif kind in {'STDOUT','STDERR','PROGRESS','DIAGNOSTIC','OUTPUT_TRUNCATED'}:
            require(e.launched or kind=='DIAGNOSTIC','ILLEGAL_REPORT')
            if kind in {'STDOUT','STDERR'}:
                e.captured+=sem.size(p['text']); require(e.captured<=e.spec['resources']['limits']['maxOutputBytes'],'OUTPUT_BYTES')
            self._event(e,kind,p)
        else: raise Rejected('ILLEGAL_REPORT')
        e.reports[rid]=(deepcopy(r),receipt); self.executions[e.id]=e; return receipt
    @atomic
    def recover(self,authority,r,*,verified=False):
        require(authority in self.recovery_authorities,'ACCESS_DENIED'); e=self.executions.get(r['executionId']); require(e is not None,'ATTEMPT_STALE')
        key=(authority,r['recoveryId'])
        if key in e.recoveries:
            old,outcome=e.recoveries[key]; require(sem.json_equal(old,r),'REPORT_CONFLICT'); return outcome
        require(e.state=='RECONCILING' and r['originalAttemptId']==e.attempt and r['originalFenceGeneration']==e.fence-1,'ATTEMPT_STALE')
        require(verified and not(e.launched and r['cleanupEvidence']['sandboxDisposition']=='NEVER_CREATED'),'EVIDENCE_UNVERIFIED')
        # Conservative MVP subset: no pre-fence durable success candidate is staged by this oracle.
        outcome=STOP_OUTCOME[e.stop[0]] if e.stop else 'FAILED'
        self._terminal(e,outcome); e.recoveries[key]=(deepcopy(r),outcome); return outcome
