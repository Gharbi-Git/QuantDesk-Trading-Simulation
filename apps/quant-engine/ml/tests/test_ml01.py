import json
import tempfile
import unittest
from pathlib import Path
from datetime import date
import numpy as np
import pandas as pd
from ml.prepare_data import synthetic, write_dataset
from ml.data_quality import load_snapshot, session_returns, calendar_sessions
from ml.financial_math import moments, portfolio_statistics, asset_statistics, observed_wealth, drawdown
from ml.experiments.eda import run


class MathTests(unittest.TestCase):
    def setUp(self):
        self.r=np.array([[.01,.02],[-.01,.02],[.01,-.02],[-.01,-.02]])

    def test_covariance_manual_and_numpy(self):
        mu,cov,corr=moments(self.r)
        np.testing.assert_allclose(mu,[0,0],atol=1e-14)
        np.testing.assert_allclose(cov, np.diag([.0004/3*252,.0016/3*252]),atol=1e-14)
        np.testing.assert_allclose(cov,np.cov(self.r,rowvar=False)*252)
        np.testing.assert_allclose(corr,np.eye(2),atol=1e-14)

    def test_negative_risk_contribution_and_euler_identity(self):
        m=portfolio_statistics([.8,.2],[.1,.02],[[.04,-.018],[-.018,.01]])
        self.assertLess(m['risk_contribution'][1],0)
        self.assertAlmostEqual(sum(m['risk_contribution']),m['annual_volatility'])
        self.assertAlmostEqual(sum(m['risk_share']),1)
        self.assertAlmostEqual(m['annual_arithmetic_mean'],.084)

    def test_zero_volatility_undefined(self):
        m=portfolio_statistics([.5,.5],[0,0],np.zeros((2,2)))
        self.assertIsNone(m['risk_share']); self.assertIsNone(m['illustrative_sharpe'])
        _,_,corr=moments(np.zeros((4,2)))
        self.assertTrue(np.isnan(corr).all())

    def test_reject_bad_weights_or_covariance(self):
        for w,c in [([.6,.6],np.eye(2)), ([-.1,1.1],np.eye(2)),([.5,.5],[[1,2],[2,1]])]:
            with self.assertRaises(ValueError): portfolio_statistics(w,[.1,.1],c)

    def test_compounding_and_drawdown(self):
        p=pd.DataFrame({'A':[100,120,90], 'B':[100,100,100]},index=pd.bdate_range('2024-01-02',periods=3))
        w=observed_wealth(p,[.5,.5]); np.testing.assert_allclose(w,[1,1.1,.9625])
        self.assertAlmostEqual(drawdown(w).min(),-.125)

    def test_arithmetic_mean_vs_cagr(self):
        p=pd.DataFrame({'A':[100,120,100], 'B':[100,110,121]},index=pd.to_datetime(['2020-01-01','2020-07-01','2021-01-01']))
        s=asset_statistics(p,p.pct_change(fill_method=None).iloc[1:])
        self.assertAlmostEqual(s.loc['A','calendar_cagr'],0.)
        self.assertGreater(s.loc['A','annual_arithmetic_mean'],0)

    def test_invalid_returns(self):
        with self.assertRaises(ValueError): moments([[.1,.1],[-1,.1]])
        with self.assertRaises(ValueError): moments([[.1,np.nan],[.1,.1]])


class CalendarTests(unittest.TestCase):
    def test_missing_day_does_not_bridge(self):
        ix=pd.bdate_range('2024-01-08',periods=5)
        p=pd.DataFrame({'A':[100,110,130,140],'B':[100,100,110,120]},index=ix[[0,1,3,4]])
        r,a=session_returns(p,ix)
        self.assertEqual(a['missing_sessions'],['2024-01-10'])
        self.assertEqual(a['excluded_return_end_dates'],['2024-01-10','2024-01-11'])
        self.assertEqual(a['valid_daily_returns'],2)
        self.assertEqual(a['multi_session_observed_intervals'][0]['sessions_spanned'],2)
        self.assertTrue(r.loc[ix[3]].isna().all())
        self.assertAlmostEqual(r.loc[ix[4],'A'],140/130-1)

    def test_weekend_and_holiday_reference(self):
        ix=pd.to_datetime(['2024-07-03','2024-07-05','2024-07-08'])
        p=pd.DataFrame({'A':[100,101,102],'B':[100,99,98]},index=ix)
        s,_=calendar_sessions(p,'historical_research')
        self.assertEqual(list(s),list(ix))
        _,a=session_returns(p,s); self.assertEqual(a['valid_daily_returns'],2)

    def test_unexpected_dates_reported(self):
        ix=pd.bdate_range('2024-01-08',periods=5)
        p=pd.DataFrame({'A':range(100,105),'B':range(110,115)},index=ix)
        r,a=session_returns(p,ix.delete(2))
        self.assertEqual(a['unexpected_observed_dates'],['2024-01-10'])
        self.assertEqual(a['valid_daily_returns'],3)

    def test_historical_reference_count(self):
        p=pd.DataFrame(index=pd.to_datetime(['2007-01-03','2017-11-10']))
        s,_=calendar_sessions(p,'historical_research'); self.assertEqual(len(s),2736)


class IntegrationTests(unittest.TestCase):
    def test_synthetic_end_to_end_and_q01_reconciliation(self):
        with tempfile.TemporaryDirectory() as t:
            root=Path(t)
            write_dataset(root/'data/processed/synthetic',synthetic(),'synthetic',{})
            s=run('synthetic',root,figures=False)
            self.assertEqual(s['calendar_audit']['valid_daily_returns'],1260)
            for p in s['portfolios']:
                self.assertAlmostEqual(p['audited_annual_mean'],p['ml00_annual_mean'],places=12)
                self.assertAlmostEqual(p['audited_annual_volatility'],p['ml00_annual_volatility'],places=12)
            out=root/'outputs/ml01/synthetic'
            self.assertTrue((out/'risk_contributions.csv').is_file())
            self.assertEqual(json.loads((out/'summary.json').read_text())['kind'],'synthetic')

    def test_eight_asset_historical_shape_with_gap(self):
        # Artificial test fixture, not market data or reported historical results.
        with tempfile.TemporaryDirectory() as t:
            root=Path(t)
            frame=pd.DataFrame(index=pd.to_datetime(['2007-01-03','2017-11-10']))
            sessions,_=calendar_sessions(frame,'historical_research')
            missing=sessions[100]
            days=sessions.delete(100)
            rng=np.random.default_rng(7)
            p=100*np.exp(np.vstack([np.zeros(8),np.cumsum(rng.normal(.0002,.01,(len(days)-1,8)),axis=0)]))
            series={f'TEST_{i}':dict(zip(days.date,p[:,i])) for i in range(8)}
            folder=root/'data/processed/kaggle'
            meta=write_dataset(folder,series,'historical_research',{})
            meta['source']='ARTIFICIAL TEST FIXTURE — NOT MARKET DATA'
            (folder/'manifest.json').write_text(json.dumps(meta),encoding='utf-8')
            s=run('kaggle',root,figures=False)
            self.assertEqual(s['calendar_audit']['missing_sessions'],[str(missing.date())])
            self.assertEqual(s['calendar_audit']['valid_daily_returns'],2733)
            self.assertEqual(len(s['assets']),8)

    def test_snapshot_tamper_fails_closed(self):
        with tempfile.TemporaryDirectory() as t:
            folder=Path(t)/'data/processed/synthetic'
            write_dataset(folder,synthetic(),'synthetic',{})
            with (folder/'prices.csv').open('a') as f:f.write('\n')
            with self.assertRaisesRegex(ValueError,'hash mismatch'):load_snapshot('synthetic',Path(t))


if __name__=='__main__': unittest.main()
