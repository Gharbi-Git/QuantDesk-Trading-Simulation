import unittest
import numpy as np
import pandas as pd
from ml.hybrid import forecast_covariance,allocations,realized_risk,experiment,STRATEGIES
from ml.forecasting import make_panel,chronological_split

def grid(n=1200):
    rng=np.random.default_rng(71)
    return pd.DataFrame(rng.normal(0,[.009,.013,.021],(n,3)),
                        index=pd.bdate_range('2000-01-03',periods=n),columns=['A','B','C'])

class HybridTests(unittest.TestCase):
    def test_covariance_identity(self):
        d=np.array([.1,.2]);c=np.array([[1,-.5],[-.5,1]])
        np.testing.assert_allclose(forecast_covariance(d,c),[[.01,-.01],[-.01,.04]])
    def test_invalid_covariance(self):
        for d,c in [([0,.1],np.eye(2)),([.2,.1],[[1,2],[2,1]]),([.2,.1],[[1,0],[.1,1]])]:
            with self.assertRaises(ValueError):forecast_covariance(d,c)
    def test_constraints(self):
        a=allocations(grid(100),[.15,.2,.25])
        self.assertEqual(tuple(a),STRATEGIES)
        for w,v,g,c in a.values():
            self.assertAlmostEqual(w.sum(),1)
            self.assertGreaterEqual(w.min(),-1e-10)
            self.assertLessEqual(w.max(),.4+1e-10)
            self.assertAlmostEqual(v,np.sqrt(w@c@w))
            self.assertLessEqual(g,2e-6)
    def test_fixed_cap(self):
        for w,*_ in allocations(grid(100),[.15,.2,.25],cap=1/3).values():
            np.testing.assert_allclose(w,[1/3]*3,atol=1e-8)
    def test_persistence_equivalence(self):
        g=grid(100);vol=np.sqrt(252*(g.iloc[-63:]**2).mean()).to_numpy()
        a=allocations(g,vol)
        np.testing.assert_allclose(a['selected_forecast_gmv'][0],a['persistence63_gmv'][0],atol=1e-9)
        np.testing.assert_allclose(a['selected_forecast_gmv'][3],a['persistence63_gmv'][3])
    def test_future_not_used_in_decision(self):
        g=grid(100);t=g.index[70];h=g.copy();h.loc[h.index>t]*=3
        a=allocations(g.loc[:t],[.15,.2,.25])
        b=allocations(h.loc[:t],[.15,.2,.25])
        for name in a:np.testing.assert_allclose(a[name][0],b[name][0])
    def test_reject_incomplete_history(self):
        g=grid(100);g.iloc[-1,0]=np.nan
        with self.assertRaises(ValueError):allocations(g,[.15,.2,.25])
    def test_realized_risk(self):
        a=np.tile([.01,-.01],(21,1))
        self.assertAlmostEqual(realized_risk(a,[.5,.5]),0)
        self.assertAlmostEqual(realized_risk(a,[1,0]),.01*np.sqrt(252))
        with self.assertRaises(ValueError):realized_risk(a[:-1],[.5,.5])
    def test_integration(self):
        g=grid();s,r,w,a,m=experiment(g)
        self.assertEqual(len(r),5*s['origins'])
        self.assertEqual(len(a),3*s['origins'])
        self.assertEqual(len(m),5)
        self.assertTrue((w.weight<=.4+1e-8).all())
        np.testing.assert_allclose(w.groupby(['origin','strategy']).weight.sum(),1)
        _,_,test=chronological_split(make_panel(g))
        self.assertEqual(s['origins'],test.origin.nunique())
        self.assertLess(pd.Timestamp(s['forecast_metrics']['splits']['final_train']['last_target_end']),test.origin.min())
        for row in r.itertuples():
            weights=w[(w.origin==row.origin)&(w.strategy==row.strategy)].set_index('symbol').reindex(g.columns).weight
            i=g.index.get_loc(row.origin)
            self.assertAlmostEqual(row.realized_volatility,realized_risk(g.iloc[i+1:i+22],weights))
    def test_fixed_split_future_perturbation(self):
        # With complete future windows preserved, changing all test returns
        # cannot affect fitted model selection or first-test allocation.
        g=grid();_,_,t=chronological_split(make_panel(g));cut=t.origin.min()
        s,r,w,_,_=experiment(g)
        h=g.copy();h.loc[h.index>cut]*=1.5
        ss,rr,ww,_,_=experiment(h)
        self.assertEqual(s['selected_on_validation'],ss['selected_on_validation'])
        np.testing.assert_allclose(w[w.origin==cut].weight,ww[ww.origin==cut].weight,atol=1e-10)
        self.assertFalse(np.allclose(r[r.origin==cut].realized_volatility,rr[rr.origin==cut].realized_volatility))

if __name__=='__main__':unittest.main()
