"""Offline I5 driver and fault bridge tests. No real backend or Docker required."""
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import Mock, patch
import uuid
import i5_native as i
import i5_fault_bridge as f
import p9b_native as q
import i5_host_audit as h

E='11111111-1111-4111-8111-111111111111'
A='22222222-2222-4222-8222-222222222222'


def receipt(n,directive='RUN_ALLOWED',compute='2026-12-14T02:00:10+00:00',own='2026-12-14T02:00:15+00:00'):
    return {'id':f'claim-1-lease-{n}','directive':directive,'fence':1,'executionExpires':compute,'ownershipExpires':own}


def audit():
    return {'attempts':1,'worker':'worker','claimId':'claim-1','receipts':[
        receipt(0),receipt(1,compute='2026-12-14T02:00:11+00:00',own='2026-12-14T02:00:16+00:00'),
        receipt(2,'STOP_ONLY',compute='2026-12-14T02:00:18+00:00',own='2026-12-14T02:00:18+00:00')],
        'fence':1,'released':True,'quarantined':False,'outstanding':0,
        'releasedAt':'2026-12-14T02:00:17+00:00','ownershipExpires':'2026-12-14T02:00:18+00:00','attemptId':A}


class AuthorityTests(unittest.TestCase):
    def test_valid_receipts_and_release(self):
        self.assertEqual(i.verify_receipts(audit(),'worker',2),{'runGrants':2,'stopGrants':1,'splitGrants':2,'renewalReceipts':3})
        i.verify_release(audit())
    def test_order_numeric_not_lexical(self):
        a=audit(); a['receipts']=[receipt(n) for n in range(12)]; a['receipts'].sort(key=lambda r:r['id'])
        self.assertEqual(i.verify_receipts(a,'worker')['runGrants'],12)
    def test_gap_duplicate_wrong_fence_wrong_claim(self):
        for changed in [dict(id='claim-1-lease-4'),dict(id='claim-1-lease-0'),dict(fence=2),dict(id='other-lease-1')]:
            a=audit();a['receipts'][1].update(changed)
            with self.subTest(changed=changed),self.assertRaises(q.Failure):i.verify_receipts(a,'worker')
    def test_no_run_after_stop(self):
        a=audit();a['receipts'].append(receipt(3))
        with self.assertRaisesRegex(q.Failure,'revived'):i.verify_receipts(a,'worker')
    def test_invalid_authority_caps(self):
        for changes in [dict(ownershipExpires=None),dict(ownershipExpires='2026-12-14T01:00:00+00:00')]:
            a=audit();a['receipts'][0].update(changes)
            with self.assertRaises(q.Failure):i.verify_receipts(a,'worker')
        a=audit();a['receipts'][2]['executionExpires']='2026-12-14T02:00:17+00:00'
        with self.assertRaisesRegex(q.Failure,'STOP_ONLY'):i.verify_receipts(a,'worker')
    def test_repeated_receipt_not_renewal(self):
        a=audit();a['receipts'][1]['ownershipExpires']=a['receipts'][0]['ownershipExpires']
        with self.assertRaisesRegex(q.Failure,'distinct'):i.verify_receipts(a,'worker',2)
    def test_release_requires_current_fence_and_ownership(self):
        for changes in [dict(fence=2),dict(quarantined=True),dict(released=False),dict(outstanding=1),dict(releasedAt='2026-12-14T02:00:18+00:00')]:
            with self.subTest(changes=changes),self.assertRaises(q.Failure):i.verify_release(dict(audit(),**changes))
    def test_audit_read_only_and_guid_validation(self):
        db=Mock();i.audit_authority(db,E)
        sql=db.query.call_args.args[0];self.assertIn('research_worker_renewal_receipts',sql);self.assertIn('ownership_expires_at_utc',sql)
        with self.assertRaises(ValueError):i.audit_authority(db,"';DROP")
    def test_inventory_rejects_leftovers(self):
        with patch.object(i,'docker_ids',side_effect=[[],['volume']]):
            with self.assertRaisesRegex(q.Failure,'volume remains'):i.verify_inventory(E)
    def test_fault_evidence_requires_committed_receipt(self):
        with tempfile.TemporaryDirectory() as t:
            path=Path(t); evidence={'executionId':E,'attemptId':A,'directive':'RUN_ALLOWED','fence':1,'requestId':'claim-1-lease-1'}
            (path/'dropped.json').write_text(json.dumps(evidence))
            self.assertFalse(i.read_fault(path,E,audit())['exactReplayObserved'])
            (path/'replayed.json').write_text(json.dumps(evidence))
            self.assertTrue(i.read_fault(path,E,audit())['exactReplayObserved'])
            evidence['requestId']='absent';(path/'dropped.json').write_text(json.dumps(evidence))
            with self.assertRaises(q.Failure):i.read_fault(path,E,audit())
    def test_control_arm_requires_empty_dir(self):
        with tempfile.TemporaryDirectory() as t:
            path=Path(t);i.write_arm(path,E)
            self.assertEqual(json.loads((path/'arm.json').read_text()),{'executionId':E})
            with self.assertRaises(q.Failure):i.write_arm(path,E)


class FaultBridgeTests(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.path=Path(self.tmp.name)
        self.key={'executionId':E,'attemptId':A,'workerId':'worker','fenceGeneration':1}
    def request(self,op,id,payload,**reply):
        req={'protocol':'qd-local-worker-v1','operation':op,'requestId':id,'payload':payload}
        return req,dict(requestId=id,key=self.key,**reply)
    def arm(self):i.write_arm(self.path,E)
    def running(self):
        return f.decide(self.path,*self.request('progress','running',{'key':self.key,'phase':'Running'},accepted=True))
    def renew(self,id='claim-1-lease-1',directive='RUN_ALLOWED'):
        return f.decide(self.path,*self.request('renew',id,self.key,directive=directive))
    def test_unarmed_and_prelaunch_transparent(self):
        self.assertFalse(self.renew());self.arm();self.assertFalse(self.renew())
        self.assertFalse((self.path/'dropped.json').exists())
    def test_drop_exactly_once_then_replay(self):
        self.arm();self.assertFalse(self.running());self.assertTrue(self.renew());self.assertFalse(self.renew())
        self.assertEqual((self.path/'dropped.json').read_text(),(self.path/'replayed.json').read_text())
        self.assertFalse(self.renew('claim-1-lease-2'))
    def test_stop_only_untouched(self):
        self.arm();self.running();self.assertFalse(self.renew(directive='STOP_ONLY'));self.assertTrue(self.renew())
    def test_other_attempt_and_unmatched_reply_untouched(self):
        self.arm();self.running();req,reply=self.request('renew','id',dict(self.key,executionId=str(uuid.uuid4())),directive='RUN_ALLOWED')
        self.assertFalse(f.decide(self.path,req,reply));req,reply=self.request('renew','id',self.key,directive='RUN_ALLOWED');reply['requestId']='other'
        self.assertFalse(f.decide(self.path,req,reply));self.assertFalse((self.path/'dropped.json').exists())
    def test_other_rpc_untouched(self):
        self.arm();self.running();self.assertFalse(f.decide(self.path,*self.request('result','id',{'key':self.key},accepted=True)))

class HostAuditTests(unittest.TestCase):
    def test_host_audit_clean(self):
        with patch.object(h,'probe',return_value={'pending':0,'claimInflight':0}), patch.object(h,'docker_ids',return_value=[]):
            self.assertEqual(h.audit('worker')['executionVolumes'],0)
    def test_host_audit_rejects_pending(self):
        with patch.object(h,'probe',return_value={'pending':1}), patch.object(h,'docker_ids',return_value=[]), patch.object(h.time,'monotonic',side_effect=[0,16]):
            with self.assertRaisesRegex(q.Failure,'native host not clean'):h.audit('worker')

if __name__=='__main__':unittest.main()
