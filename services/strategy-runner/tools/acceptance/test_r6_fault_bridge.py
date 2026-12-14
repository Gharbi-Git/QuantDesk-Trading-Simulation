import json
from pathlib import Path
import tempfile
import unittest
import uuid
import r6_fault_bridge as f

class FaultTests(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory();self.addCleanup(self.tmp.cleanup)
        self.root=Path(self.tmp.name)
        self.key={'executionId':str(uuid.uuid4()),'attemptId':str(uuid.uuid4()),'workerId':'quantdesk-worker-01','fenceGeneration':1}
        for mode in f.MODES:(self.root/mode).mkdir()
    def arm(self,mode):f.write_once(self.root/mode/'arm.json',{'executionId':self.key['executionId']})
    def call(self,operation='renew',id='lease-1',key=None,directive='RUN_ALLOWED',phase='Running',accepted=True):
        key=self.key if key is None else key
        req={'protocol':'qd-local-worker-v1','operation':operation,'requestId':id,'payload':key if operation=='renew' else {'key':key,'phase':phase}}
        reply={'key':key,'requestId':id,'directive':directive,'accepted':accepted}
        return f.decide(self.root,req,reply)
    def start(self):self.assertFalse(self.call('progress'))
    def test_unarmed(self):self.start();self.assertFalse(self.call())
    def test_before_start(self):self.arm('transient');self.assertFalse(self.call())
    def test_transient_exact_replay(self):
        self.arm('transient');self.start();self.assertTrue(self.call());self.assertFalse(self.call());self.assertFalse(self.call(id='lease-2'))
        p=self.root/'transient';self.assertEqual(f.read(p/'drop-1.json'),f.read(p/'replay.json'));self.assertFalse((p/'drop-2.json').exists())
    def test_persistent_exact_retry(self):
        self.arm('persistent');self.start();self.assertTrue(self.call());self.assertTrue(self.call());self.assertFalse(self.call());self.assertFalse(self.call(id='lease-2'))
        p=self.root/'persistent';self.assertEqual(f.read(p/'drop-1.json'),f.read(p/'drop-2.json'));self.assertEqual(f.read(p/'drop-2.json'),f.read(p/'replay.json'))
    def test_other_execution(self):
        self.arm('transient');self.start();self.assertFalse(self.call(key=dict(self.key,executionId=str(uuid.uuid4()))))
    def test_other_worker_or_fence(self):
        self.arm('transient');self.start();self.assertFalse(self.call(key=dict(self.key,workerId='other')));self.assertFalse(self.call(key=dict(self.key,fenceGeneration=2)))
    def test_stop_directive_untouched(self):self.arm('persistent');self.start();self.assertFalse(self.call(directive='STOP_ONLY'));self.assertTrue(self.call())
    def test_no_start_if_rejected(self):self.arm('transient');self.assertFalse(self.call('progress',accepted=False));self.assertFalse(self.call())
    def test_wrong_request_id_untouched(self):
        self.arm('transient');self.start();self.assertFalse(f.decide(self.root,{'protocol':'qd-local-worker-v1','operation':'renew','requestId':'a','payload':self.key},{'requestId':'b','key':self.key,'directive':'RUN_ALLOWED'}))
    def test_next_sequence_not_dropped(self):
        self.arm('persistent');self.start();self.assertTrue(self.call());self.assertFalse(self.call(id='lease-2'));self.assertTrue(self.call())
