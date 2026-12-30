import unittest
import numpy as np
import pandas as pd
from ml.forecasting import make_panel,chronological_split,evaluate,FEATURES,HORIZON

def grid(n=1250):
    rng=np.random.default_rng(42)
    return pd.DataFrame(rng.normal(0,.01,(n,3)),index=pd.bdate_range('2000-01-03',periods=n),columns=['A','B','C'])

class ForecastTests(unittest.TestCase):
    def test_target_alignment(self):
        g=grid();p=make_panel(g);r=p.iloc[0];i=g.index.get_loc(r.origin)
        self.assertAlmostEqual(r.target,np.sqrt(252*np.mean(g.A.iloc[i+1:i+22]**2)))
        self.assertAlmostEqual(r.rv21,np.sqrt(252*np.mean(g.A.iloc[i-20:i+1]**2)))
    def test_future_changes_do_not_change_features(self):
        g=grid();p=make_panel(g);t=p.origin.iloc[0];h=g.copy();h.loc[h.index>t]*=2
        q=make_panel(h)
        np.testing.assert_allclose(p.loc[p.origin==t,FEATURES],q.loc[q.origin==t,FEATURES])
        self.assertFalse(np.allclose(p.loc[p.origin==t,'target'],q.loc[q.origin==t,'target']))
    def test_missing_window_rejected(self):
        g=grid();g.iloc[65]=np.nan;p=make_panel(g)
        self.assertNotIn(g.index[63],set(p.origin))
        self.assertNotIn(g.index[84],set(p.origin))
    def test_split_purge(self):
        tr,v,t=chronological_split(make_panel(grid()))
        self.assertLess(tr.target_end.max(),v.origin.min())
        self.assertLess(v.target_end.max(),t.origin.min())
        self.assertTrue(set(tr.origin).isdisjoint(t.origin))
    def test_nonoverlap(self):
        p=make_panel(grid()).drop_duplicates('origin').sort_values('origin')
        self.assertTrue((p.target_end.iloc[:-1].to_numpy()<=p.origin.iloc[1:].to_numpy()).all())
    def test_evaluation(self):
        p=make_panel(grid());s,pred=evaluate(p)
        self.assertEqual(s['selected_on_validation'],min(s['validation'],key=lambda k:s['validation'][k]['mae']))
        self.assertTrue(np.isfinite(pred.prediction).all())
        self.assertTrue((pred.prediction>=0).all())
        self.assertEqual(len(s['test']),5)
    def test_invalid_returns(self):
        g=grid();g.iloc[80,0]=-1
        with self.assertRaises(ValueError): make_panel(g)
    def test_insufficient_history(self):
        with self.assertRaises(ValueError): chronological_split(make_panel(grid(300)))

if __name__=='__main__':unittest.main()
