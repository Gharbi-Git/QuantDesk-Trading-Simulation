"""Offline tests for the I6/I7 gates; never call Docker or PostgreSQL."""
import copy
import json
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import i67_native as n
import i6_delivery_bridge as b
import i7_cache_cycle as c

E='2d46ea48-96eb-4828-b204-f6b8ce1a25f4'
A='f6c38cfc-0048-455c-a088-fc80feec8ffb'
P='9366b902-5cd0-469a-890f-5cd18bf30fe9'
W='quantdesk-worker-01'

class RecoveryTests(unittest.TestCase):
    def setUp(self):
        self.cfg=SimpleNamespace(project=P,worker=W)
        self.a={'project':P,'execution':E,'attempt':A,'worker':W,'attempts':1,'fence':2,'quarantined':True,'released':True,'active':0,'pending':0,'stopReason':None,'state':'FAILED','result':{'executionId':E,'state':'FAILED','process':{'launched':True,'startedAt':'2026-12-14T03:29:42Z'},'output':{'status':'UNAVAILABLE'}},'deliveries':[{'operation':'progress','ack':True},{'operation':'recoverGrant','id':'1-2-recovery-0','fence':1,'ack':True,'at':'2026-12-14T03:33:00Z'},{'operation':'recovered','id':'1-2-recovery-0-evidence','fence':1,'ack':True,'at':'2026-12-14T03:33:05Z'}]}
    def test_valid_recovery(self): self.assertTrue(n.verify_recovery(self.a,self.cfg)['recoveryAcknowledged'])
    def test_reject_unreleased(self):
        self.a['released']=False
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_wrong_fence(self):
        self.a['fence']=1
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_second_attempt(self):
        self.a['attempts']=2
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_missing_progress(self):
        self.a['deliveries'].pop(0)
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_expired_grant(self):
        self.a['deliveries'][-1]['at']='2026-12-14T03:34:00Z'
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_wrong_grant(self):
        self.a['deliveries'][-1]['id']='1-2-recovery-1-evidence'
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_fabricated_exit(self):
        self.a['result']['process']['exitCode']=0
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_reject_complete_output(self):
        self.a['result']['output']['status']='COMPLETE'
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)
    def test_preserve_cancel(self):
        self.a['stopReason']='USER_CANCELLED';self.a['state']=self.a['result']['state']='CANCELLED'
        self.assertEqual(n.verify_recovery(self.a,self.cfg)['state'],'CANCELLED')
    def test_reject_stop_rewrite(self):
        self.a['stopReason']='DEADLINE_EXCEEDED'
        with self.assertRaises(n.q.Failure): n.verify_recovery(self.a,self.cfg)

class BridgeTests(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory(); self.addCleanup(tmp.cleanup); self.root=Path(tmp.name)
        self.key={'executionId':E,'attemptId':A,'workerId':W,'fenceGeneration':1}
        self.req={'protocol':'qd-local-worker-v1','operation':'result','requestId':'r','payload':{'record':{'key':self.key}}}
        self.reply={'requestId':'r','key':self.key,'accepted':True}
        self.arm('result')
    def arm(self,op): (self.root/'arm.json').write_text(json.dumps({'executionId':E,'operation':op}))
    def test_drop_once_exact_replay(self):
        self.assertTrue(b.decide(self.root,self.req,self.reply,b'x'))
        self.assertFalse(b.decide(self.root,self.req,self.reply,b'x'))
        self.assertEqual((self.root/(E+'-dropped.json')).read_bytes(),(self.root/(E+'-replayed.json')).read_bytes())
    def test_no_replay_on_payload_change(self):
        self.assertTrue(b.decide(self.root,self.req,self.reply,b'x'))
        self.assertFalse(b.decide(self.root,self.req,self.reply,b'y'))
        self.assertFalse((self.root/(E+'-replayed.json')).exists())
    def test_reject_unacknowledged(self):
        self.reply['accepted']=False;self.assertFalse(b.decide(self.root,self.req,self.reply,b'x'))
    def test_reject_wrong_response_identity(self):
        self.reply['requestId']='other';self.assertFalse(b.decide(self.root,self.req,self.reply,b'x'))
    def test_wrong_target(self):
        self.key['executionId']=P;self.assertFalse(b.decide(self.root,self.req,self.reply,b'x'))
    def test_output_report(self):
        self.arm('outputReport'); self.req['operation']='outputReport'; self.req['payload']={'key':self.key,'report':{'reportId':'r'}};self.reply['reportId']='r'
        self.assertTrue(b.decide(self.root,self.req,self.reply,b'x'))

class CacheTests(unittest.TestCase):
    def test_busy_guard_prevents_any_mutation(self):
        with patch.object(c,'verify_offline',side_effect=n.q.Failure('busy')),patch.object(c.admin,'exclusive') as lock:
            with self.assertRaises(n.q.Failure): c.cycle(None,None,None)
            lock.assert_not_called()
    def test_no_eviction_if_warm_verification_fails(self):
        import contextlib
        cfg=SimpleNamespace(state_dir=Path('/unused'),image='image',wheelhouse=Path('/w'),catalog=Path('/c'),request=Path('/r'),cache_slots=8,environment='digest')
        with patch.object(c,'verify_offline'),patch.object(c.admin,'exclusive',return_value=contextlib.nullcontext()),patch.object(c,'check_inputs',return_value=(Path('/lock'),Path('/receipt'),'volume')),patch.object(c.admin,'prepare',side_effect=ValueError('unverified')),patch.object(c.admin,'evict') as evict:
            with self.assertRaises(ValueError): c.cycle(cfg,None,None)
            evict.assert_not_called()

if __name__=='__main__': unittest.main()
