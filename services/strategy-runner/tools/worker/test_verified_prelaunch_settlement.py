"""Offline oracle for the restricted prelaunch terminal path; no native facts fabricated in production."""
import copy
import unittest
from jsonschema import Draft202012Validator, FormatChecker
from test_qec_terminal import ROOT, SCHEMAS, REGISTRY, VALIDATOR, fixture
from qec_terminal import batch
from qec_lifecycle import Coordinator
import qec_semantics
import validate_qec


class PrelaunchOracleTests(unittest.TestCase):
    def test_failure_and_stop_batch_lifecycle_and_public_result(self):
        fixture_dir = ROOT / 'contracts/fixtures/executions/research/valid'
        result_schema = next(s for s in SCHEMAS if s['$id'].endswith('research-execution-result.schema.json'))
        result_validator = Draft202012Validator(result_schema, registry=REGISTRY, format_checker=FormatChecker())
        for cancel in (False, True):
            with self.subTest(cancel=cancel):
                c = Coordinator()
                spec = validate_qec.read_json(fixture_dir / 'specification-script.json')
                intent = validate_qec.read_json(fixture_dir / 'submission-minimal.json')
                eid = c.submit('player-a', 'new-run', intent, spec)
                eid, attempt, fence = c.claim('worker-a', 'claim', qec_semantics.BASE)
                key = dict(executionId=eid, attemptId=attempt, workerId='worker-a', fenceGeneration=fence)
                e, f = fixture()
                e.update(record={'key': key}, outcome='PreparationFailed', gateReleased=False,
                         neverAllocated=True, sandboxRemoved=False, sourceDisposed=False, processExitCode=None,
                         oomKilled=None, cpuUsageUsec=None, captureStatus='NotApplicable', stdout='', stderr='',
                         observedBytes=0, capturedBytes=0, stdoutObservedBytes=0, stdoutCapturedBytes=0,
                         stderrObservedBytes=0, stderrCapturedBytes=0)
                f.update(key=copy.deepcopy(key), process={'launched': False})
                f['cleanupEvidence']['sandboxDisposition'] = 'NEVER_CREATED'
                if cancel:
                    c.cancel('player-a', eid)
                    f.update(firstStopReason='USER_CANCELLED', stopEvidenceRef='stop-1')
                reports = batch(e, f)
                self.assertEqual(3, len(reports))
                for i, r in enumerate(reports):
                    VALIDATOR.validate(r)
                    expected = 'TERMINAL_COMMITTED' if i == len(reports) - 1 else 'ACCEPTED'
                    self.assertEqual(expected, c.report('worker-a', r, verified=True))
                    self.assertEqual(expected, c.report('worker-a', r, verified=True))
                state = 'CANCELLED' if cancel else 'FAILED'
                self.assertEqual(state, c.read('player-a', eid).state)
                p = reports[-1]['payload']
                result = {k: copy.deepcopy(p[k]) for k in ('process', 'output', 'diagnostics', 'artifacts', 'resourceUsage')}
                result.update(contractVersion='1.0', executionId=eid, resultId='result-1', state=state,
                              submittedAt='2026-12-10T00:00:00Z', completedAt='2026-12-10T00:00:03Z',
                              structuredResults={'status': 'DISABLED', 'metrics': [], 'tables': [], 'charts': []},
                              reproducibility={k: copy.deepcopy(spec[k]) for k in ('mode', 'source', 'environment', 'resources', 'parameters', 'datasets')})
                for k in ('archiveRef', 'archiveSizeBytes'):
                    result['reproducibility']['source'].pop(k)
                for k in ('stopReason', 'error'):
                    if k in p:
                        result[k] = copy.deepcopy(p[k])
                result_validator.validate(result)
                qec_semantics.result(result, spec)
                # Terminal releases authoritative capacity in the reference model.
                c.submit('player-a', 'second-run', intent, spec)
                self.assertIsNotNone(c.claim('worker-a', 'second-claim', qec_semantics.BASE))


if __name__ == '__main__':
    unittest.main()
