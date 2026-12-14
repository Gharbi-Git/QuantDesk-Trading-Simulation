"""Read-only verifier tests. No external services or user credentials."""
import unittest
from types import SimpleNamespace
import i7f_recover_unknown as r

class RecoveryTests(unittest.TestCase):
    def setUp(self):
        self.cfg=SimpleNamespace(project='p',worker='w',execution='e',attempt='a')
        self.audit={'attemptId':'a','worker':'w','attempts':1,'starts':0,'runGrants':2}
        self.a={'execution':'e','attempt':'a','project':'p','worker':'w','attempts':1,'fence':2,'quarantined':True,
                'released':True,'active':0,'pending':0,'stopReason':None,'state':'FAILED',
                'result':{'executionId':'e','state':'FAILED','process':{'launched':None,'launchStatus':'UNKNOWN'},
                          'output':{'status':'UNAVAILABLE','reason':'COLLECTION_FAILED','stdout':{'capturedBytes':0},'stderr':{'capturedBytes':0}},
                          'error':{'code':'INFRASTRUCTURE_FAILURE','retryable':False},'resourceUsage':{},'diagnostics':[],
                          'structuredResults':{'status':'DISABLED','metrics':[],'tables':[],'charts':[]},
                          'artifacts':{'status':'DISABLED','entries':[]}},
                'deliveries':[{'operation':'recoverGrant','id':'1-2-recovery-0','ack':True,'fence':1,'at':'2026-12-14T11:30:00Z'},
                              {'operation':'recovered','id':'1-2-recovery-0-evidence','ack':True,'fence':1,'at':'2026-12-14T11:30:03Z'}]}
    def verify(self): return r.verify(self.a,self.audit,self.cfg)
    def invalid(self):
        with self.assertRaises(r.q.Failure): self.verify()
    def test_valid(self): self.assertEqual('UNKNOWN',self.verify()['launchStatus'])
    def test_cancelled(self):
        self.a['stopReason']='USER_CANCELLED'; self.a['state']='CANCELLED'; self.a['result'].update(state='CANCELLED',stopReason='USER_CANCELLED'); self.a['result'].pop('error'); self.assertEqual('CANCELLED',self.verify()['state'])
    def test_wrong_attempt(self): self.a['attempt']='b'; self.invalid()
    def test_known_launch(self): self.audit['starts']=1; self.invalid()
    def test_known_nonlaunch(self): self.audit['runGrants']=0; self.invalid()
    def test_unreleased(self): self.a['released']=False; self.invalid()
    def test_pending_other_work(self): self.a['pending']=1; self.invalid()
    def test_wrong_fence(self): self.a['fence']=1; self.invalid()
    def test_false_launch(self): self.a['result']['process']['launched']=False; self.invalid()
    def test_fake_exit(self): self.a['result']['process']['exitCode']=143; self.invalid()
    def test_fake_output(self): self.a['result']['output']['status']='COMPLETE'; self.invalid()
    def test_wrong_grant(self): self.a['deliveries'][1]['id']='1-2-recovery-1-evidence'; self.invalid()
    def test_expired_proof(self): self.a['deliveries'][1]['at']='2026-12-14T11:31:00Z'; self.invalid()
    def test_unacknowledged_proof(self): self.a['deliveries'][1]['ack']=False; self.invalid()
    def test_preflight(self):
        self.a.update(state='RECONCILING',released=False,leaseExpired=True,active=1,pending=1,result=None,grantActive=False)
        r.preflight(self.a,self.audit,self.cfg)
        self.a['grantActive']=True
        with self.assertRaises(r.q.Failure): r.preflight(self.a,self.audit,self.cfg)

if __name__=='__main__': unittest.main()
