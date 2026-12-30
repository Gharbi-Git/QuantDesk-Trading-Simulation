"""Lifecycle oracle tests. Structural validation of every wire fixture used here."""
import unittest
from copy import deepcopy
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
from jsonschema import Draft202012Validator, FormatChecker
from referencing import Registry, Resource
from validate_qec import SCHEMAS, FIXTURES, read_json
from qec_lifecycle import Coordinator, Rejected, TERMINAL, TRANSITIONS
from qec_semantics import BASE, SemanticError

schemas={s['$id']:s for p in SCHEMAS.glob('*/v1/research-execution-*.schema.json') for s in [read_json(p)]}
registry=Registry().with_resources((sid,Resource.from_contents(s)) for sid,s in schemas.items())
validators={sid:Draft202012Validator(s,registry=registry,format_checker=FormatChecker()) for sid,s in schemas.items()}
manifest={c['file'].split('/')[-1]:c['schema'] for p in FIXTURES.glob('manifest-*.json') for c in read_json(p) if c['valid']}

def fixture(n):return read_json(FIXTURES/'valid'/(n+'.json'))
def validated(n,v):validators[manifest[n+'.json']].validate(v);return v

class LifecycleTests(unittest.TestCase):
    def setUp(self):
        self.c=Coordinator();self.owner='player-a';self.worker='worker-a'
        self.intent=fixture('submission-minimal'); self.spec=fixture('specification-script')
        self.eid=self.submit();self.attempt=None;self.fence=1
    def submit(self,key='key-1',owner=None,**kw):
        return self.c.submit(owner or self.owner,key,validated('submission-minimal',self.intent),validated('specification-script',self.spec),**kw)
    def record(self):return self.c.read(self.owner,self.eid)
    def state(self,s):self.assertEqual(self.record().state,s)
    def claim(self):
        self.eid,self.attempt,self.fence=self.c.claim(self.worker,'claim-1',BASE);return self.eid,self.attempt,self.fence
    def message(self,n,seq=None,**changes):
        r=fixture(n);seq=seq if seq is not None else len(self.record().reports)+1
        r.update(executionId=self.eid,attemptId=self.attempt,fenceGeneration=self.fence,reportSequence=seq,reportId=f'report-{seq:03d}')
        r.update(changes);return validated(n,r)
    def report(self,n,**kwargs):return self.c.report(self.worker,self.message(n),verified=kwargs.get('verified',True))
    def start(self):self.claim();self.c.advance(3000);self.report('c-report-process_started');self.state('RUNNING')
    def exit(self):self.c.advance(4000);self.report('c-report-process_exited')
    def cleanup(self):self.report('c-report-finalization_observed');self.state('FINALIZING')
    def finish(self):self.exit();self.cleanup();return self.report('c-report-terminal_proposal')
    def renew(self,key='renew-1'):return self.c.renew(self.worker,self.eid,self.attempt,self.fence,key)
    def recovery(self):
        r=fixture('c-recovery');r.update(executionId=self.eid,originalAttemptId=self.attempt,originalFenceGeneration=self.fence);return validated('c-recovery',r)
    def rejects(self,code,fn,*args,**kwargs):
        with self.assertRaisesRegex((Rejected,SemanticError),'^'+code+'$'):fn(*args,**kwargs)
    def race(self,first,second):
        b=Barrier(2)
        def go(fn):b.wait();return fn()
        with ThreadPoolExecutor(max_workers=2) as pool:
            a=pool.submit(go,first);z=pool.submit(go,second);return a.result(timeout=5),z.result(timeout=5)
    def test_01_admission(self):self.state('QUEUED');self.assertEqual(self.record().revision,1)
    def test_02_rejected_admission_not_reserved(self):
        self.rejects('ADMISSION_REJECTED',self.submit,'new',admitted=False); self.assertEqual(self.submit('new'),'execution-002')
    def test_03_idempotent_submission(self):self.assertEqual(self.submit(),self.eid);self.assertEqual(len(self.c.executions),1)
    def test_04_different_intent_same_key(self):
        self.intent['entryPointFileId']='file-other';self.rejects('IDEMPOTENCY_CONFLICT',self.submit)
    def test_05_owner_scopes_key(self):self.assertNotEqual(self.submit(owner='player-b'),self.eid)
    def test_06_duplicate_submission_race(self):
        a,b=self.race(lambda:self.submit('new'),lambda:self.submit('new'));self.assertEqual(a,b);self.assertEqual(len(self.c.executions),2)
    def test_07_snapshot_frozen(self):
        self.spec['source']['revisionId']='revision-changed';self.assertEqual(self.record().spec['source']['revisionId'],'revision-012')
        r=self.record();r.spec['mode']='MODEL';self.assertEqual(self.record().spec['mode'],'SCRIPT')
    def test_08_queue_quota(self):self.submit('new');self.rejects('QUOTA_EXCEEDED',self.submit,'third')
    def test_09_claim_race(self):
        a,b=self.race(lambda:self.c.claim('worker-a','a',BASE),lambda:self.c.claim('worker-b','b',BASE));self.assertEqual(sum(x is not None for x in [a,b]),1);self.state('PREPARING')
    def test_10_claim_replay(self):
        first=self.claim();self.assertEqual(self.c.claim(self.worker,'claim-1',BASE),first)
    def test_11_no_job_replay_cannot_claim_later(self):
        c=Coordinator();self.assertIsNone(c.claim(self.worker,'empty',BASE));c.submit(self.owner,'k',self.intent,self.spec);self.assertIsNone(c.claim(self.worker,'empty',BASE));self.assertIsNotNone(c.claim(self.worker,'new',BASE))
    def test_12_claim_capability(self):self.assertIsNone(self.c.claim(self.worker,'weak',{'python-entrypoint'}));self.state('QUEUED')
    def test_13_unregistered_worker(self):self.rejects('WORKER_UNAUTHORIZED',self.c.claim,'impostor','x',BASE)
    def test_14_active_quota(self):
        self.submit('new');self.claim();self.assertIsNone(self.c.claim('worker-b','second',BASE))
    def test_15_cancel_before_claim(self):
        self.assertEqual(self.c.cancel(self.owner,self.eid),'CANCELLED');self.assertIsNone(self.c.claim(self.worker,'claim-1',BASE));self.assertFalse(self.record().launched)
    def test_16_claim_then_cancel(self):self.claim();self.c.cancel(self.owner,self.eid);self.state('STOPPING');self.assertEqual(self.renew()[0],'STOP_ONLY')
    def test_17_cancel_claim_race(self):
        self.race(lambda:self.c.cancel(self.owner,self.eid),lambda:self.c.claim(self.worker,'claim-1',BASE));self.assertIn(self.record().state,{'CANCELLED','STOPPING'})
    def test_18_cross_user_cancel(self):self.rejects('ACCESS_DENIED',self.c.cancel,'player-b',self.eid);self.state('QUEUED')
    def test_19_cross_user_read(self):self.rejects('ACCESS_DENIED',self.c.read,'player-b',self.eid)
    def test_20_success_path(self):
        self.start();self.assertEqual(self.finish(),'TERMINAL_COMMITTED');self.state('SUCCEEDED');self.assertEqual([v for _,k,v in self.record().events if k=='STATE_CHANGED'],['QUEUED','PREPARING','RUNNING','FINALIZING','SUCCEEDED'])
    def test_21_duplicate_start(self):
        self.start();self.rejects('ILLEGAL_REPORT',self.report,'c-report-process_started');self.state('RUNNING')
    def test_22_launch_racing_stop(self):
        self.claim();self.c.cancel(self.owner,self.eid);self.c.advance(3000);self.report('c-report-process_started');self.state('STOPPING');self.assertTrue(self.record().launched)
    def test_23_stop_ack_not_termination(self):
        self.start();self.c.cancel(self.owner,self.eid);r=self.record().stop[2];self.c.acknowledge_stop(self.worker,self.eid,self.attempt,self.fence,r);self.state('STOPPING');self.assertIsNone(self.record().outcome)
    def test_24_first_stop_wins(self):
        self.start();self.c.cancel(self.owner,self.eid);old=self.record().stop;self.report('c-report-stop_observed');self.c.cancel(self.owner,self.eid);self.assertEqual(old,self.record().stop)
    def test_25_cancel_running(self):
        self.start();self.c.cancel(self.owner,self.eid);self.exit();self.state('STOPPING');self.cleanup();self.report('c-terminal-cancelled');self.state('CANCELLED')
    def test_26_cancel_after_exit_before_terminal(self):
        self.start();self.exit();self.cleanup();self.c.cancel(self.owner,self.eid);self.cleanup();self.rejects('OUTCOME_CONFLICT',self.report,'c-report-terminal_proposal');self.report('c-terminal-cancelled');self.state('CANCELLED')
    def test_27_cancel_after_terminal(self):
        self.start();self.finish();old=self.record();self.c.cancel(self.owner,self.eid);self.assertEqual(old,self.record())
    def test_28_unverified_cleanup(self):
        self.start();self.exit();self.rejects('EVIDENCE_UNVERIFIED',self.report,'c-report-finalization_observed',verified=False);self.state('FINALIZING');self.assertIsNone(self.record().cleanup)
    def test_29_terminal_without_cleanup(self):
        self.start();self.exit();self.rejects('FINALIZATION_REQUIRED',self.report,'c-report-terminal_proposal');self.state('FINALIZING')
    def test_30_preparation_failure(self):
        self.claim();r=self.message('c-report-finalization_observed');r['payload']={'stage':'STARTED'};self.c.report(self.worker,validated('c-report-finalization_observed',r));
        p=fixture('c-terminal-preparation-failure')['payload']['cleanupEvidence'];r=self.message('c-report-finalization_observed');r['payload']['cleanupEvidence']=p;self.c.report(self.worker,validated('c-report-finalization_observed',r),verified=True);self.report('c-terminal-preparation-failure');self.state('FAILED');self.assertFalse(self.record().launched)
    def test_31_queue_deadline(self):self.c.advance(120000);self.state('TIMED_OUT');self.assertIsNone(self.c.claim(self.worker,'claim-1',BASE))
    def test_32_lease_expiry(self):
        self.start();self.c.advance(15000);self.state('RECONCILING');self.assertEqual(self.record().fence,2);self.rejects('ATTEMPT_STALE',self.renew)
    def test_33_renewal_idempotent(self):
        self.claim();self.c.advance(5000);a=self.renew();self.c.advance(6000);self.assertEqual(a,self.renew());self.assertEqual(a[1],20000)
    def test_34_old_renewal_after_stop(self):
        self.claim();self.renew();self.c.cancel(self.owner,self.eid);self.rejects('ATTEMPT_STALE',self.renew);self.assertEqual(self.renew('new')[0],'STOP_ONLY')
    def test_35_claim_replay_after_launch(self):self.start();self.rejects('ATTEMPT_STALE',self.c.claim,self.worker,'claim-1',BASE)
    def test_36_claim_replay_after_fence(self):self.claim();self.c.advance(15000);self.rejects('ATTEMPT_STALE',self.c.claim,self.worker,'claim-1',BASE)
    def test_37_no_redispatch(self):
        self.claim();self.c.advance(15000);self.assertIsNone(self.c.claim('worker-b','new',BASE));self.state('RECONCILING')
    def test_38_reconcile_holds_capacity(self):
        self.c.capacity=1;self.submit('new',owner='player-b');self.claim();self.c.advance(15000);self.assertIsNone(self.c.claim('worker-b','new',BASE));self.c.recover('recovery-service',self.recovery(),verified=True);self.assertIsNotNone(self.c.claim('worker-b','newer',BASE))
    def test_39_stale_report(self):
        self.start();r=self.message('c-report-stdout');self.c.advance(15000);self.rejects('ATTEMPT_STALE',self.c.report,self.worker,r);self.state('RECONCILING')
    def test_40_report_replay(self):
        self.start();r=self.message('c-report-stdout');a=self.c.report(self.worker,r);old=self.record();self.assertEqual(a,self.c.report(self.worker,r));self.assertEqual(old,self.record())
    def test_41_report_conflict(self):
        self.start();r=self.message('c-report-stdout');self.c.report(self.worker,r);r['payload']['text']='different';self.rejects('REPORT_CONFLICT',self.c.report,self.worker,r)
    def test_42_report_gap(self):
        self.start();r=self.message('c-report-stdout',seq=3);self.rejects('REPORT_SEQUENCE_GAP',self.c.report,self.worker,r);self.report('c-report-stdout');self.assertEqual(len(self.record().reports),2)
    def test_43_wrong_worker(self):
        self.start();self.rejects('WORKER_UNAUTHORIZED',self.c.report,'worker-b',self.message('c-report-stdout'))
    def test_44_terminal_receipt_replay(self):
        self.start();self.exit();self.cleanup();r=self.message('c-report-terminal_proposal');a=self.c.report(self.worker,r,verified=True);old=self.record();self.assertEqual(a,self.c.report(self.worker,r));self.assertEqual(old,self.record())
    def test_45_forged_log_is_data(self):
        self.start();r=self.message('c-report-stdout');r['payload']['text']='STATE_CHANGED: SUCCEEDED';self.c.report(self.worker,validated('c-report-stdout',r));self.state('RUNNING')
    def test_46_uncertain_cleanup(self):
        self.start();self.exit();self.report('c-finalization-uncertain');self.state('RECONCILING');self.assertIsNone(self.record().outcome)
    def test_47_recovery_requires_auth_and_evidence(self):
        self.start();self.c.advance(15000);r=self.recovery();self.rejects('ACCESS_DENIED',self.c.recover,self.worker,r,verified=True);self.rejects('EVIDENCE_UNVERIFIED',self.c.recover,'recovery-service',r);self.state('RECONCILING')
    def test_48_recovery_fails_without_success_candidate(self):
        self.start();self.c.advance(15000);r=self.recovery();self.assertEqual(self.c.recover('recovery-service',r,verified=True),'FAILED');old=self.record();self.assertEqual(self.c.recover('recovery-service',r,verified=True),'FAILED');self.assertEqual(self.record(),old)
    def test_49_recovery_preserves_cancel(self):
        self.start();self.c.cancel(self.owner,self.eid);self.c.advance(15000);self.assertEqual(self.c.recover('recovery-service',self.recovery(),verified=True),'CANCELLED')
    def test_50_stale_recovery_fence(self):
        self.start();self.c.advance(15000);r=self.recovery();r['originalFenceGeneration']=2;self.rejects('ATTEMPT_STALE',self.c.recover,'recovery-service',validated('c-recovery',r),verified=True)
    def test_51_event_sequences(self):
        self.start();self.report('c-report-stdout');self.finish();e=self.record();self.assertEqual([x[0] for x in e.events],list(range(1,len(e.events)+1)));self.assertNotEqual(e.revision,len(e.events))
    def test_52_output_budget_atomic(self):
        # Use policy smaller than one ordinary chunk; no partial report/event committed.
        self.c=Coordinator();self.spec['resources']['limits']['maxOutputBytes']=5;self.eid=self.submit();self.start();old=self.record();self.rejects('OUTPUT_BYTES',self.report,'c-report-stdout');self.assertEqual(old,self.record())
    def test_53_no_terminal_transitions(self):self.assertTrue(all(not TRANSITIONS.get(x) for x in TERMINAL))
    def test_54_stop_after_reconciling(self):
        self.start();self.c.advance(15000);self.c.cancel(self.owner,self.eid);self.state('RECONCILING');self.assertEqual(self.c.recover('recovery-service',self.recovery(),verified=True),'CANCELLED')
    def test_55_clean_exit_not_running_timeout(self):
        self.c=Coordinator();self.spec['resources']['limits']['wallTimeMs']=2000;self.eid=self.submit()
        self.start();self.exit();self.c.advance(10000);self.assertEqual(self.renew()[0],'FINALIZE_ONLY');self.state('FINALIZING');self.cleanup();self.report('c-report-terminal_proposal');self.state('SUCCEEDED')
    def test_56_worker_deadline_evidence(self):
        self.start();self.report('c-report-stop_observed');self.state('STOPPING');self.assertEqual(self.record().stop[0],'DEADLINE_EXCEEDED');self.c.advance(15000);self.assertEqual(self.c.recover('recovery-service',self.recovery(),verified=True),'TIMED_OUT')
    def test_57_stop_ack_wrong_revision(self):
        self.claim();self.c.cancel(self.owner,self.eid);self.rejects('INVALID_DIRECTIVE',self.c.acknowledge_stop,self.worker,self.eid,self.attempt,self.fence,1)
    def test_58_receipt_replay_does_not_revive(self):
        self.start();r=self.message('c-report-stdout');self.c.report(self.worker,r);self.c.advance(15000);self.assertEqual(self.c.report(self.worker,r),'ACCEPTED');self.state('RECONCILING');self.rejects('ATTEMPT_STALE',self.renew)
    def test_59_worker_recovery_no_launch_proof_contradiction(self):
        self.start();self.c.advance(15000);r=self.recovery();r['cleanupEvidence']['sandboxDisposition']='NEVER_CREATED';self.rejects('EVIDENCE_UNVERIFIED',self.c.recover,'recovery-service',validated('c-recovery',r),verified=True)
    def test_60_replay_after_terminal_submission(self):self.start();self.finish();self.assertEqual(self.submit(),self.eid);self.state('SUCCEEDED')

    def test_61_preparation_deadline_with_renewals(self):
        self.claim()
        for t in range(5000,60000,5000):self.c.advance(t);self.renew(f'renew-{t}')
        self.c.advance(60000);self.state('RECONCILING');self.assertEqual(self.record().stop[0],'DEADLINE_EXCEEDED')
        self.assertEqual(self.c.recover('recovery-service',self.recovery(),verified=True),'TIMED_OUT')
    def test_62_running_wall_deadline_with_renewals(self):
        self.start()
        for t in range(8000,63000,5000):self.c.advance(t);self.renew(f'renew-{t}')
        self.c.advance(63000);self.state('RECONCILING');self.assertEqual(self.record().stop[0],'DEADLINE_EXCEEDED')
        self.assertEqual(self.c.recover('recovery-service',self.recovery(),verified=True),'TIMED_OUT')
    def test_63_finalization_deadline(self):
        self.start();self.exit()
        for t in range(9000,34000,5000):self.c.advance(t);self.renew(f'renew-{t}')
        self.c.advance(34000);self.state('RECONCILING');self.assertIsNone(self.record().outcome)
    def test_64_lease_expiry_before_running_deadline(self):
        self.start();self.c.advance(63000);self.state('RECONCILING');self.assertIsNone(self.record().stop)
    def test_65_terminal_cancel_concurrent(self):
        self.start();self.exit();self.cleanup();r=self.message('c-report-terminal_proposal')
        def terminal():
            try:return self.c.report(self.worker,r,verified=True)
            except Rejected as ex:return str(ex)
        a,b=self.race(terminal,lambda:self.c.cancel(self.owner,self.eid))
        if a=='TERMINAL_COMMITTED':self.state('SUCCEEDED')
        else:
            self.assertEqual(a,'FINALIZATION_REQUIRED');self.state('STOPPING');self.cleanup();self.report('c-terminal-cancelled');self.state('CANCELLED')
    def test_66_recovery_conflict(self):
        self.start();self.c.advance(15000);r=self.recovery();self.c.recover('recovery-service',r,verified=True);r['cleanupEvidence']['evidenceRef']='another-proof';self.rejects('REPORT_CONFLICT',self.c.recover,'recovery-service',validated('c-recovery',r),verified=True)
    def test_67_snapshot_binding(self):
        self.spec['source']['revisionId']='revision-999';self.rejects('SPECIFICATION_MISMATCH',self.submit,'new');self.assertEqual(len(self.c.executions),1)

if __name__=='__main__':unittest.main(verbosity=2)
