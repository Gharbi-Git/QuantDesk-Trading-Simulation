import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path
import numpy as np
import pandas as pd
from ml.prepare_data import write_dataset, synthetic
from ml.recommendation import (Preference, Unavailable, PROFILES, training_window, model_portfolio,
                               baseline, validate_current, risk_bounded_return, current_analysis)
from ml.optimization import PortfolioProblem
from ml.financial_math import moments
from ml.experiments.recommend import run

class PreferenceTests(unittest.TestCase):
    def setUp(self):
        self.mu=np.array([.18,.07,.10])
        self.cov=np.array([[.09,-.012,.018],[-.012,.025,.003],[.018,.003,.04]])
        self.names=['A','B','C']

    def solve(self,profile,**kwargs):
        return model_portfolio(self.mu,self.cov,self.names,Preference(profile,cap=.6,**kwargs))

    def test_parameters(self):
        for params in [{'capital':0},{'max_volatility':0},{'risk_aversion':-1},{'rf':float('nan')},{'cap':1.1}]:
            with self.assertRaises(ValueError): Preference('balanced',**params)
        with self.assertRaises(ValueError): Preference('unknown')

    def test_all_profiles_feasible(self):
        for profile in PROFILES:
            r=self.solve(profile)
            w=np.array(list(r['weights'].values()))
            self.assertAlmostEqual(w.sum(),1,places=7)
            self.assertTrue((w>=0).all() and (w<=.6+1e-8).all())
            self.assertAlmostEqual(sum(x['virtual_amount'] for x in r['positions']),10000,places=3)
            self.assertAlmostEqual(sum(x['risk_share'] for x in r['positions']),1,places=8)

    def test_conservative_matches_optimizer(self):
        r=self.solve('conservative')
        p=PortfolioProblem(self.mu,self.cov,.6,.03)
        np.testing.assert_allclose(list(r['weights'].values()),p.minimum_variance().weights)

    def test_balanced_risk_aversion(self):
        a=self.solve('balanced',risk_aversion=1)
        b=self.solve('balanced',risk_aversion=20)
        self.assertLessEqual(b['annual_volatility'],a['annual_volatility'])
        self.assertLessEqual(b['annual_mean'],a['annual_mean'])

    def test_growth_risk_ceiling(self):
        p=PortfolioProblem(self.mu,self.cov,.6,.03)
        lo=p.minimum_variance(); hi=p.maximum_return()
        ceiling=(lo.volatility+hi.volatility)/2
        a,gap=risk_bounded_return(p,ceiling)
        self.assertLessEqual(a.volatility,ceiling+1e-10)
        self.assertLessEqual(gap,1e-7)
        self.assertGreater(a.mean,lo.mean)
        # Independent exhaustive grid on this 3-asset simplex.
        vals=[]
        for i in range(61):
            for j in range(61):
                w=np.array([i,j,100-i-j])/100
                if w.min()>=0 and w.max()<=.6 and w@self.cov@w<=ceiling**2:
                    vals.append(w@self.mu)
        self.assertGreaterEqual(a.mean,max(vals)-1e-7)

    def test_growth_unreachable_ceiling(self):
        with self.assertRaises(Unavailable): self.solve('growth',max_volatility=.001)

    def test_growth_slack_ceiling(self):
        a=self.solve('growth',max_volatility=1)
        self.assertAlmostEqual(a['annual_mean'],PortfolioProblem(self.mu,self.cov,.6).max_mean)
        self.assertEqual(a['return_bracket_width'],0)

    def test_target_and_infeasible(self):
        self.assertGreaterEqual(self.solve('target',target_return=.12)['annual_mean'],.12-2e-8)
        with self.assertRaises(Unavailable): self.solve('target',target_return=.9)

    def test_sharpe_undefined(self):
        with self.assertRaises(Unavailable): self.solve('risk_adjusted',rf=.5)

    def test_weights_and_turnover(self):
        current={'A':1.}
        a=model_portfolio(self.mu,self.cov,self.names,Preference('conservative',cap=.6),current)
        self.assertAlmostEqual(a['one_way_turnover'],1-a['weights']['A'])
        self.assertEqual(current_analysis(self.mu,self.cov,self.names,current,.6,.03)['above_model_weight_cap'],['A'])
        for bad in [{'Z':1},{'A':.5},{'A':1.1,'B':-.1},{'A':True},{'A':float('nan')}]:
            with self.assertRaises(ValueError): validate_current(self.names,bad)

    def test_effective_holdings(self):
        a=baseline(self.mu,self.cov,self.names,.6,.03,10000)
        self.assertAlmostEqual(a['effective_holdings'],3)

class WindowTests(unittest.TestCase):
    def setUp(self):
        ix=pd.bdate_range('2014-01-01',periods=400)
        rng=np.random.default_rng(19)
        self.prices=pd.DataFrame(100*np.exp(np.cumsum(rng.normal(.0002,.01,(400,3)),axis=0)),index=ix,columns=['A','B','C'])
        self.meta={'kind':'synthetic'}

    def test_cutoff_future_invariance(self):
        date=self.prices.index[250]
        r,d=training_window(self.prices,self.meta,date,126)
        modified=self.prices.copy()
        modified.loc[modified.index>date]*=100
        rr,dd=training_window(modified,self.meta,date,126)
        pd.testing.assert_frame_equal(r,rr)
        self.assertEqual(d,dd)
        m,c,_=moments(r); mm,cc,_=moments(rr)
        np.testing.assert_allclose(m,mm); np.testing.assert_allclose(c,cc)

    def test_gap_retains_session_count(self):
        past=self.prices.drop(self.prices.index[-5])
        r,d=training_window(past,self.meta,lookback=140)
        self.assertEqual(d['window_sessions'],140)
        self.assertEqual(len(r),138)
        self.assertEqual(len(d['excluded_return_dates']),2)

    def test_subset_and_validation(self):
        r,d=training_window(self.prices,self.meta,lookback=130,symbols=['C','A'])
        self.assertEqual(list(r.columns),['C','A'])
        for kw in [{'symbols':['A','A']},{'lookback':10},{'as_of':'2030-01-01'},{'as_of':'2014-01-02'}]:
            with self.assertRaises(ValueError): training_window(self.prices,self.meta,**kw)

    def test_weekend_cutoff(self):
        r,d=training_window(self.prices,self.meta,as_of='2014-10-11',lookback=126)
        self.assertEqual(d['last_observed_close'],'2014-10-10')

class IntegrationTests(unittest.TestCase):
    def test_synthetic_run_and_nonoverwriting_reports(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            write_dataset(root/'data/processed/synthetic',synthetic(),'synthetic',{})
            with contextlib.redirect_stdout(io.StringIO()):
                a,out=run('synthetic',root=root,figures=False)
                b,out2=run('synthetic',profile='growth',root=root,figures=False,lookback=252,
                           max_volatility=.001)
            self.assertNotEqual(out,out2)
            self.assertTrue((out/'summary.json').exists() and (out2/'summary.json').exists())
            self.assertEqual(len(a['profiles']),6)
            self.assertEqual(b['profiles'][1]['status'],'unavailable')
            self.assertEqual(b['window']['valid_returns'],252)
            self.assertEqual(json.loads((out/'summary.json').read_text())['dataset'],'synthetic')

if __name__=='__main__': unittest.main()
