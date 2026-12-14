"""Exercise actual frozen QEC schemas and semantic oracle (offline)."""
import copy
import os
from pathlib import Path
import sys
import unittest
from jsonschema import Draft202012Validator, FormatChecker
from referencing import Registry, Resource
from qec_terminal import batch

ROOT=Path(os.environ.get('QD_QEC_ROOT',Path(__file__).resolve().parents[4]))
sys.path.insert(0,str(ROOT/'tests/contracts'))
import validate_qec
import qec_semantics

SCHEMAS=[validate_qec.read_json(p) for p in (ROOT/'contracts/json-schema').glob('*/v1/research-execution-*.schema.json')]
REGISTRY=Registry().with_resources((s['$id'],Resource.from_contents(s)) for s in SCHEMAS)
SCHEMA=next(s for s in SCHEMAS if s['$id'].endswith('worker-report.schema.json'))
VALIDATOR=Draft202012Validator(SCHEMA,registry=REGISTRY,format_checker=FormatChecker())


def fixture():
    key={'executionId':'e','attemptId':'a','workerId':'w','fenceGeneration':1}
    e={'record':{'key':key},'requiresReconciliation':False,'outcome':'Succeeded','gateReleased':True,'processExitCode':0,'neverAllocated':None,'sandboxRemoved':True,'sourceDisposed':True,'stopReason':None,'stopDirective':None,'controlSignal':None,'stdout':'ok\n','stderr':'','stdoutCapturedBytes':3,'stdoutObservedBytes':3,'stderrCapturedBytes':0,'stderrObservedBytes':0,'capturedBytes':3,'observedBytes':3,'captureStatus':'Complete','cpuUsageUsec':2500,'oomKilled':False}
    f={'key':copy.deepcopy(key),'observedAt':'2026-12-10T00:00:03Z','cleanupEvidence':{'sandboxDisposition':'REMOVED','verifiedAt':'2026-12-10T00:00:02Z','evidenceRef':'cleanup-1'},'process':{'launched':True,'startedAt':'2026-12-10T00:00:00Z','exitedAt':'2026-12-10T00:00:01Z','exitCode':0},'processStartedRef':'start-1','processExitedRef':'exit-1'}
    return e,f


class MappingTests(unittest.TestCase):
    def validate(self,e,f):
        reports=batch(e,f);self.assertEqual(reports,batch(e,f))
        for i,r in enumerate(reports,1):
            VALIDATOR.validate(r);self.assertEqual(r['reportSequence'],i)
        qec_semantics.terminal_report(reports[-1]);return reports[-1]['payload']
    def test_success(self):
        e,f=fixture();self.assertEqual(self.validate(e,f)['proposedState'],'SUCCEEDED')
    def test_failed(self):
        e,f=fixture();e.update(outcome='Failed',processExitCode=7);f['process']['exitCode']=7
        self.assertEqual(self.validate(e,f)['error']['code'],'PROCESS_FAILED')
    def test_all_authoritative_stops(self):
        for reason,state in [('USER_CANCELLED','CANCELLED'),('DEADLINE_EXCEEDED','TIMED_OUT'),('POLICY_REVOKED','FAILED'),('RESOURCE_LIMIT','FAILED'),('INFRASTRUCTURE_FAILURE','FAILED')]:
            e,f=fixture();f.update(firstStopReason=reason,stopEvidenceRef='stop-1')
            self.assertEqual(self.validate(e,f)['proposedState'],state)
    def test_never_created(self):
        e,f=fixture();e.update(outcome='PreparationFailed',gateReleased=False,neverAllocated=True,sandboxRemoved=False,sourceDisposed=False,stdout='',stdoutCapturedBytes=0,stdoutObservedBytes=0,capturedBytes=0,observedBytes=0,captureStatus='NotApplicable',processExitCode=None);f['process']={'launched':False};f['cleanupEvidence']['sandboxDisposition']='NEVER_CREATED'
        self.assertEqual(self.validate(e,f)['output']['status'],'NOT_APPLICABLE')
    def test_output_limit(self):
        e,f=fixture();e.update(outcome='OutputLimit',stdout='x'*1048576,stdoutCapturedBytes=1048576,stdoutObservedBytes=1048577,capturedBytes=1048576,observedBytes=1048577,captureStatus='Partial',stopReason='ResourceLimit',processExitCode=137);f['process']['exitCode']=137;f.update(firstStopReason='RESOURCE_LIMIT',stopEvidenceRef='stop-1')
        self.assertEqual(self.validate(e,f)['output']['reason'],'OUTPUT_LIMIT')
    def test_transactional_oracle_replay_and_cancel_race(self):
        from qec_lifecycle import Coordinator, Rejected
        from qec_semantics import BASE
        root=ROOT/'contracts/fixtures/executions/research/valid'
        for cancel in (False,True):
            c=Coordinator();owner='player-a';worker='worker-a'
            spec=validate_qec.read_json(root/'specification-script.json')
            eid=c.submit(owner,'key-1',validate_qec.read_json(root/'submission-minimal.json'),spec)
            eid,attempt,fence=c.claim(worker,'claim-1',BASE)
            e,f=fixture();key={'executionId':eid,'attemptId':attempt,'workerId':worker,'fenceGeneration':fence};e['record']['key']=key;f['key']=copy.deepcopy(key)
            reports=batch(e,f)
            for report in reports[:-1]:
                VALIDATOR.validate(report);self.assertEqual(c.report(worker,report,verified=True),'ACCEPTED')
                self.assertEqual(c.report(worker,report,verified=True),'ACCEPTED')
            if cancel:
                c.cancel(owner,eid)
                with self.assertRaisesRegex(Rejected,'FINALIZATION_REQUIRED|OUTCOME_CONFLICT'):
                    c.report(worker,reports[-1],verified=True)
                # This initial-batch mapper cannot rewrite an already committed
                # report prefix. A real coordinator must arbitrate atomically.
                self.assertEqual(c.read(owner,eid).state,'STOPPING')
            else:
                qec_semantics.terminal_report(reports[-1],spec)
                self.assertEqual(c.report(worker,reports[-1],verified=True),'TERMINAL_COMMITTED')
                self.assertEqual(c.report(worker,reports[-1],verified=True),'TERMINAL_COMMITTED')
                self.assertEqual(c.read(owner,eid).state,'SUCCEEDED')

    def test_split_authority_faults_require_recovery(self):
        for signal in ('CoordinationAuthorityLost', 'OwnershipAuthorityLost', 'CoordinationAuthorityUnverified'):
            e,f=fixture();e['controlSignal']=signal
            with self.subTest(signal=signal), self.assertRaises(ValueError):
                batch(e,f)
    def test_reject_uncertain_or_substituted(self):
        for mutate in [lambda e,f:e.update(requiresReconciliation=True),lambda e,f:f['key'].update(fenceGeneration=2),lambda e,f:e.update(sourceDisposed=False),lambda e,f:f.pop('processStartedRef'),lambda e,f:e.update(stopReason='UserCancelled'),lambda e,f:e.update(oomKilled=True),lambda e,f:f['cleanupEvidence'].update(verifiedAt='2026-12-10T00:00:00Z')]:
            e,f=fixture();mutate(e,f)
            with self.assertRaises((ValueError,KeyError)):batch(e,f)

if __name__=='__main__':unittest.main()
