"""Public-only recovered result extension; ordinary/private process stays boolean."""
import copy
import unittest
from pathlib import Path
from jsonschema import Draft202012Validator, FormatChecker
from referencing import Registry, Resource
from validate_qec import read_json, SCHEMAS, FIXTURES
import qec_semantics

class UnknownLaunchTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        schemas = [read_json(p) for p in SCHEMAS.glob('*/v1/research-execution-*.schema.json')]
        registry = Registry().with_resources((s['$id'], Resource.from_contents(s)) for s in schemas)
        cls.validators = {s['$id'].split('/json-schema/')[1]: Draft202012Validator(s, registry=registry, format_checker=FormatChecker()) for s in schemas}
        cls.public = cls.validators['api/v1/research-execution-result.schema.json']
        cls.common = cls.validators['strategy/v1/research-execution-output-common.schema.json']
        cls.process = cls.common.evolve(schema=cls.common.schema['$defs']['process'])
        cls.original = read_json(FIXTURES/'valid'/'b-result-failed.json')

    def setUp(self):
        self.result = copy.deepcopy(self.original)
        self.result.update(process={'launched': None, 'launchStatus':'UNKNOWN'},
            output={'status':'UNAVAILABLE','reason':'COLLECTION_FAILED','stdout':{'capturedBytes':0},'stderr':{'capturedBytes':0}},
            resourceUsage={}, error={'code':'INFRASTRUCTURE_FAILURE','message':'Verified recovery; launch history unknown.','retryable':False})

    def valid(self):
        self.public.validate(self.result)
        qec_semantics.result(self.result)

    def invalid(self):
        self.assertFalse(self.public.is_valid(self.result))

    def test_failed_unknown(self): self.valid()
    def test_cancelled_unknown(self):
        self.result.update(state='CANCELLED',stopReason='USER_CANCELLED'); self.result.pop('error'); self.valid()
    def test_timed_out_unknown(self):
        self.result.update(state='TIMED_OUT',stopReason='DEADLINE_EXCEEDED'); self.result.pop('error'); self.valid()
    def test_old_result_still_valid(self): self.public.validate(self.original)
    def test_private_process_rejects_null(self): self.assertFalse(self.process.is_valid(self.result['process']))
    def test_private_terminal_rejects_unknown(self):
        value=read_json(FIXTURES/'valid'/'c-terminal-preparation-failure.json')
        # This fixture is a worker terminal report envelope with a payload.
        self.assertIn('process',value['payload'])
        value['payload']['process']=self.result['process']
        # All worker report envelopes must continue rejecting an unknown launch.
        validator=self.validators['strategy/v1/research-execution-worker-report.schema.json']
        self.assertFalse(validator.is_valid(value))
    def test_reject_success(self): self.result['state']='SUCCEEDED'; self.result.pop('error'); self.invalid()
    def test_require_unknown_marker(self): self.result['process'].pop('launchStatus'); self.invalid()
    def test_reject_missing_launch_flag(self): self.result['process'].pop('launched'); self.invalid()
    def test_reject_mixed_known_and_unknown(self): self.result['process']['launched']=False; self.invalid()
    def test_reject_fake_start(self): self.result['process']['startedAt']=self.result['submittedAt']; self.invalid()
    def test_reject_fake_exit(self): self.result['process']['exitCode']=143; self.invalid()
    def test_reject_fake_usage(self): self.result['resourceUsage']['wallTimeMs']=1; self.invalid()
    def test_reject_fake_output(self): self.result['output']['stdout']['capturedBytes']=1; self.invalid()
    def test_reject_fake_discarded_output(self): self.result['output']['stderr']['discardedBytes']=1; self.invalid()
    def test_reject_not_applicable(self): self.result['output']['status']='NOT_APPLICABLE'; self.result['output'].pop('reason'); self.invalid()
    def test_reject_wrong_unavailable_reason(self): self.result['output']['reason']='BUFFER_LIMIT'; self.invalid()
    def test_reject_retryable(self): self.result['error']['retryable']=True; self.invalid()
    def test_reject_python_error(self): self.result['error']['code']='PROCESS_FAILED'; self.invalid()

if __name__=='__main__': unittest.main()
