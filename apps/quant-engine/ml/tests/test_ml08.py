import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path
import numpy as np
import pandas as pd
from ml.backtesting import rebalance, decisions, simulate, STRATEGIES
from ml.experiments.backtest import run
from ml.prepare_data import write_dataset, synthetic
from ml.forecasting import FEATURES, make_panel

def sample(n=820):
    return pd.DataFrame(np.random.default_rng(83).normal(0,[.01,.015,.02],(n,3)),
                        index=pd.bdate_range('2000-01-03',periods=n),columns=['A','B','C'])

def constant_decisions(past,cap=.4):
    w=np.full(past.shape[1],1/past.shape[1])
    return {k:(w,.1) for k in STRATEGIES}, {'training_origins':30,'training_rows':90,
             'last_training_target_end':past.index[-2],'forecast':np.full(len(w),.1),
             'features':pd.DataFrame(0.,index=past.columns,columns=FEATURES)}

class LedgerTests(unittest.TestCase):
    def test_initial_fee_exact(self):
        new,gross,fee=rebalance([0,0],100,[.5,.5],.01)
        self.assertAlmostEqual(new.sum(),100/1.01)
        self.assertAlmostEqual(gross,new.sum())
        self.assertAlmostEqual(fee,100-new.sum())
    def test_no_trade_no_fee(self):
        new,gross,fee=rebalance([40,60],0,[.4,.6],.01)
        np.testing.assert_allclose(new,[40,60])
        self.assertAlmostEqual(gross,0)
        self.assertAlmostEqual(fee,0)
    def test_trade_both_sides(self):
        new,gross,fee=rebalance([100,0],0,[0,1],.01)
        self.assertAlmostEqual(new.sum(),100*.99/1.01)
        self.assertAlmostEqual(gross,100+new.sum())
        self.assertAlmostEqual(fee,.01*gross)
    def test_bad_inputs(self):
        for h,c,w,f in [([1,2],0,[1,1],.01),([1,2],0,[.5,.5],-1),([-1,2],0,[.5,.5],.01)]:
            with self.assertRaises(ValueError):rebalance(h,c,w,f)
    def test_execution_lag_and_drift(self):
        g=sample(90)*0
        start=g.index[65]
        g.iloc[66]=[.5,0,0] # initial execution day: no exposure
        g.iloc[67]=[.3,0,0]
        g.iloc[68]=[.3,0,0]
        with patch('ml.backtesting.decisions',side_effect=constant_decisions):
            s,d,t,w,f,m=simulate(g,start,capital=300,fee_bps=0)
        eq=d[d.strategy=='equal_weight'].reset_index(drop=True)
        self.assertAlmostEqual(eq.wealth[0],300)
        self.assertAlmostEqual(eq.wealth[1],330)
        self.assertAlmostEqual(eq.wealth[2],369) # 100*1.3*1.3 + 200
        self.assertEqual(eq.date[0],g.index[66])
        self.assertGreater(eq.max_drifted_weight[2],.4)
        self.assertEqual(len(m),2)
        self.assertAlmostEqual(eq.wealth.iloc[-1],369)
    def test_fees_reconcile_and_wealth(self):
        g=sample(100)
        with patch('ml.backtesting.decisions',side_effect=constant_decisions):
            s,d,t,w,f,m=simulate(g,g.index[65],fee_bps=25)
            s0,d0,*_=simulate(g,g.index[65],fee_bps=0)
        np.testing.assert_allclose(t.pre_trade_value-t.post_trade_value,t.fee,atol=1e-9)
        np.testing.assert_allclose(t.gross_traded*.0025,t.fee)
        for a,b in zip(s['metrics'],s0['metrics']):
            self.assertLess(a['final_wealth'],b['final_wealth'])
            self.assertAlmostEqual(a['net_return'],a['final_wealth']/10000-1)
            self.assertLessEqual(a['max_drawdown'],0)
    def test_missing_evaluation_fails_closed(self):
        g=sample(100);g.iloc[80,0]=np.nan
        with self.assertRaisesRegex(ValueError,'Missing evaluation'):
            simulate(g,g.index[65])
    def test_decision_no_future_and_feature_match(self):
        g=sample(850); i=63+21*34
        a,info=decisions(g.iloc[:i+1])
        row=make_panel(g)
        row=row[row.origin==g.index[i]].set_index('symbol')
        np.testing.assert_allclose(info['features'],row[FEATURES].reindex(g.columns),atol=1e-10)
        self.assertLess(info['last_training_target_end'],g.index[i])
        h=g.copy();h.iloc[i+1:]*=3
        b,j=decisions(h.iloc[:i+1])
        np.testing.assert_allclose(info['forecast'],j['forecast'])
        for k in STRATEGIES:
            np.testing.assert_allclose(a[k][0],b[k][0])
            self.assertLessEqual(a[k][0].max(),.4+2e-8)
    def test_actual_short_backtest(self):
        g=sample(820); s,d,t,w,f,m=simulate(g,g.index[780])
        self.assertEqual(len(m),2)
        self.assertEqual(len(s['metrics']),len(STRATEGIES))
        self.assertTrue((m.last_training_target_end<m.signal).all())
        self.assertTrue((m.signal<m.execution).all())
        np.testing.assert_allclose(w.groupby(['execution','strategy']).target_weight.sum(),1,atol=2e-8)
        self.assertTrue((w.target_weight<=.4+2e-8).all())
    def test_synthetic_snapshot_pipeline(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            write_dataset(root/'data/processed/synthetic',synthetic(),'synthetic',{})
            # Late fixed start for a short integration test.
            s,out=run('synthetic',root=root,start='2014-09-01',figures=False)
            self.assertTrue((out/'summary.json').is_file())
            self.assertTrue((out/'decision_audit.csv').is_file())
            self.assertEqual(len(s['metrics']),6)

if __name__=='__main__':unittest.main()
