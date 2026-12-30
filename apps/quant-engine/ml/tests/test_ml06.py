import unittest
import numpy as np
import pandas as pd
from ml.forecasting import make_panel, evaluate, FEATURES
from ml.explainability import exact_values, sample_origins, selected_predictor, explain_panel, verify_shap

def panel_fixture():
    rng=np.random.default_rng(42)
    g=pd.DataFrame(rng.normal(0,.012,(1250,3)),index=pd.bdate_range('2000-01-03',periods=1250),columns=['A','B','C'])
    return make_panel(g)

class AttributionTests(unittest.TestCase):
    def test_linear_exact(self):
        b=np.array([[1.,3.],[2.,5.]])
        x=np.array([[4.,1.]])
        f=lambda a: 2*a[:,0]-3*a[:,1]+1
        base,phi,p=exact_values(f,b,x)
        np.testing.assert_allclose(phi,(x-b.mean(axis=0))*[2,-3])
        np.testing.assert_allclose(base+phi.sum(axis=1),p)
    def test_interaction(self):
        f=lambda a:a[:,0]*a[:,1]
        base,phi,p=exact_values(f,[[0.,0.]],[[2.,3.]])
        np.testing.assert_allclose(phi,[[3.,3.]])
    def test_constant_and_dummy(self):
        base,phi,p=exact_values(lambda a:np.ones(len(a))*0.2,[[1.,2.]],[[3.,4.]])
        np.testing.assert_allclose(phi,0)
        self.assertAlmostEqual(base,.2)
    def test_nonlinear_output(self):
        f=lambda a:np.exp(a[:,0]+a[:,1])
        b=np.array([[0.,0.]])
        base,phi,p=exact_values(f,b,[[.2,.3]])
        self.assertAlmostEqual(base+phi.sum(),np.exp(.5))
    def test_invalid(self):
        with self.assertRaises(ValueError): exact_values(lambda a:a[:,0],[[np.nan]],[[1.]])
    def test_shap_reference(self):
        f=lambda a:np.exp(a[:,0]+a[:,1])
        b=np.array([[0.,0.],[.1,.2]])
        x=np.array([[.2,.3]])
        base,phi,p=exact_values(f,b,x)
        self.assertTrue(verify_shap(f,b,x[0],base,phi[0]))

class IntegrationTests(unittest.TestCase):
    def test_sample_complete_origins(self):
        p=panel_fixture();s=sample_origins(p,3)
        self.assertEqual(s.origin.nunique(),3);self.assertEqual(len(s),9)
        self.assertEqual(s.origin.min(),p.origin.min());self.assertEqual(s.origin.max(),p.origin.max())
    def test_reproduces_ml05(self):
        p=panel_fixture()
        s,pred=evaluate(p)
        winner,f,train,test,_=selected_predictor(p)
        self.assertEqual(winner,s['selected_on_validation'])
        self.assertLess(train.target_end.max(),test.origin.min())
        ref=pred[(pred.split=='test')&(pred.model==winner)]
        np.testing.assert_allclose(f(test[FEATURES]),ref.prediction)
    def test_test_target_invariance(self):
        p=panel_fixture()
        winner,f,train,test,_=selected_predictor(p)
        q=p.copy();q.loc[q.origin>=test.origin.min(),'target']*=10
        w,g,_,_,_=selected_predictor(q)
        self.assertEqual(w,winner);np.testing.assert_allclose(f(test[FEATURES]),g(test[FEATURES]))
    def test_explanation_reconstructs(self):
        s,l,im,b=explain_panel(panel_fixture(),2,2,verify=False)
        self.assertEqual(len(l),6);self.assertEqual(len(b),6)
        self.assertEqual(set(im.feature),set(FEATURES))
        self.assertLess(s['background_last_target_end'],s['first_test_origin'])
        self.assertLess(s['max_additivity_error'],1e-8)
        np.testing.assert_allclose(l.base_volatility+l[['shap_'+f for f in FEATURES]].sum(axis=1),l.prediction)

if __name__=='__main__': unittest.main()
