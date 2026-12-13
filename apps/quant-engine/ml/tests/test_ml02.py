import unittest
import numpy as np
from ml.optimization import PortfolioProblem

class OptimizationTests(unittest.TestCase):
    def setUp(self):
        self.mu=np.array([.08,.15])
        self.cov=np.array([[.04,.012],[.012,.09]])
        self.p=PortfolioProblem(self.mu,self.cov,1,.03)

    def check(self,a,cap=1):
        self.assertAlmostEqual(a.weights.sum(),1,places=7)
        self.assertGreaterEqual(a.weights.min(),0)
        self.assertLessEqual(a.weights.max(),cap+1e-9)
        self.assertLessEqual(a.certificate_gap,2e-6)

    def test_gmv_analytic(self):
        a=self.p.minimum_variance()
        w=(.09-.012)/(.04+.09-2*.012)
        np.testing.assert_allclose(a.weights,[w,1-w],atol=1e-6)
        self.check(a)

    def test_sharpe_analytic(self):
        a=self.p.maximum_sharpe()
        w=np.linalg.solve(self.cov,self.mu-.03)
        np.testing.assert_allclose(a.weights,w/w.sum(),atol=1e-6)
        self.check(a)

    def test_max_return(self):
        a=self.p.maximum_return()
        np.testing.assert_allclose(a.weights,[0,1],atol=1e-6)
        self.check(a)

    def test_target(self):
        a=self.p.target_return(.13)
        self.assertAlmostEqual(a.mean,.13,places=7)
        self.assertAlmostEqual(a.weights[1],(.13-.08)/.07,places=6)
        self.check(a)

    def test_target_below_gmv(self):
        np.testing.assert_allclose(self.p.target_return(.07).weights,self.p.minimum_variance().weights,atol=1e-6)

    def test_infeasible_target(self):
        with self.assertRaises(ValueError): self.p.target_return(.151)

    def test_cap_binding(self):
        p=PortfolioProblem(self.mu,self.cov,.6)
        a=p.minimum_variance()
        np.testing.assert_allclose(a.weights,[.6,.4],atol=1e-7)
        self.assertEqual(a.active_upper,[0])
        self.check(a,.6)

    def test_fixed_cap(self):
        p=PortfolioProblem(self.mu,self.cov,.5)
        for a in [p.minimum_variance(),p.maximum_return(),p.maximum_sharpe(),p.mean_variance(5)]:
            np.testing.assert_allclose(a.weights,[.5,.5])
        self.assertEqual(len(p.frontier()),1)

    def test_bad_cap(self):
        for c in [.49,0,1.1,float('nan')]:
            with self.assertRaises(ValueError): PortfolioProblem(self.mu,self.cov,c)

    def test_bad_covariance(self):
        for c in [np.array([[1,2],[2,1]]),np.array([[1,0],[1,1]]),np.ones((3,3)),np.array([[1,0],[0,np.nan]])]:
            with self.assertRaises(ValueError): PortfolioProblem(self.mu,c,1)

    def test_all_nonpositive_excess(self):
        p=PortfolioProblem(self.mu,self.cov,1,.16)
        with self.assertRaisesRegex(ValueError,'positive excess'): p.maximum_sharpe()

    def test_zero_risk(self):
        p=PortfolioProblem(self.mu,np.zeros((2,2)),1)
        self.assertIsNone(p.minimum_variance().sharpe)
        with self.assertRaisesRegex(ValueError,'zero risk'): p.maximum_sharpe()

    def test_mean_variance_analytic(self):
        lam=4
        a=self.p.mean_variance(lam)
        w=(.09-.012+(.08-.15)/lam)/(.04+.09-2*.012)
        np.testing.assert_allclose(a.weights,[w,1-w],atol=1e-6)
        self.check(a)
        np.testing.assert_allclose(self.p.mean_variance(0).weights,self.p.maximum_return().weights)
        with self.assertRaises(ValueError): self.p.mean_variance(-1)

    def test_frontier_monotonic(self):
        f=self.p.frontier(25)
        means=np.array([a.mean for _,a in f]); vols=np.array([a.volatility for _,a in f])
        self.assertTrue((np.diff(means)>=-1e-8).all())
        self.assertTrue((np.diff(vols)>=-1e-8).all())
        self.assertAlmostEqual(means[-1],self.p.max_mean,places=7)
        for t,a in f:
            self.assertGreaterEqual(a.mean,t-2e-8);self.check(a)

    def test_tied_returns(self):
        p=PortfolioProblem([.10,.10],self.cov,1)
        np.testing.assert_allclose(p.maximum_return().weights,p.minimum_variance().weights,atol=1e-6)
        self.assertEqual(len(p.frontier()),1)

    def test_sharpe_mixed_excess_grid(self):
        p=PortfolioProblem([.01,.15],self.cov,1,.03)
        a=p.maximum_sharpe()
        weights=np.linspace(0,1,20001)
        w=np.column_stack([weights,1-weights])
        ss=(w@p.mu-p.rf)/np.sqrt(np.einsum('ij,jk,ik->i',w,p.cov,w))
        self.assertGreaterEqual(a.sharpe+1e-8,ss.max())
        self.check(a)

    def test_three_asset_cap_bruteforce(self):
        p=PortfolioProblem([.08,.12,.15],[[.03,.002,-.004],[.002,.04,.01],[-.004,.01,.08]],.5,.03)
        w=np.array([[i/200,j/200,1-(i+j)/200] for i in range(101) for j in range(101)
                    if .0<=1-(i+j)/200<=.5])
        v=np.einsum('ij,jk,ik->i',w,p.cov,w)
        s=(w@p.mu-p.rf)/np.sqrt(v)
        gmv=p.minimum_variance();sh=p.maximum_sharpe()
        self.assertLessEqual(gmv.volatility**2,v.min()+1e-9)
        self.assertGreaterEqual(sh.sharpe+1e-8,s.max())
        self.check(gmv,.5);self.check(sh,.5)

    def test_aversion_monotonic(self):
        a=[self.p.mean_variance(v) for v in [0,1,3,10,100]]
        self.assertTrue((np.diff([x.volatility for x in a])<=1e-8).all())
        self.assertTrue((np.diff([x.mean for x in a])<=1e-8).all())

if __name__=='__main__': unittest.main()
