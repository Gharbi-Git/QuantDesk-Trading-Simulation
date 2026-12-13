import unittest
import contextlib
import io
import tempfile
from pathlib import Path
import numpy as np
import pandas as pd
from scipy.optimize import minimize
from ml.unsupervised import (standardized, correlation_pca, correlation_distance, cluster_assets,
                             hrp_weights, capped_projection, factor_risk, analyze)
from ml.prepare_data import synthetic,write_dataset
from ml.recommendation import training_window
from ml.experiments.unsupervised import run

class UnsupervisedTests(unittest.TestCase):
    def setUp(self):
        rng=np.random.default_rng(17)
        f=rng.normal(0,.01,(300,3))
        self.x=f[:,[0,0,1,1,2,2]]+rng.normal(0,.002,(300,6))
        self.z,self.mu,self.cov,self.corr=standardized(self.x)

    def test_standardization(self):
        np.testing.assert_allclose(self.z.mean(0),0,atol=1e-12)
        np.testing.assert_allclose(self.z.std(0,ddof=1),1)

    def test_pca_reconstructs(self):
        p=correlation_pca(self.z)
        v=p['vectors'];l=p['eigenvalues']
        np.testing.assert_allclose(v.T@v,np.eye(6),atol=1e-12)
        np.testing.assert_allclose((v*l)@v.T,self.corr,atol=1e-12)
        np.testing.assert_allclose(np.cov(p['scores'],rowvar=False),np.diag(l),atol=1e-12)
        self.assertAlmostEqual(p['ratios'].sum(),1)
        self.assertTrue(p['sklearn_verified'])

    def test_pca_tied_eigenvalues(self):
        z=np.array([[1,1],[1,-1],[-1,1],[-1,-1]],float)*np.sqrt(.75)
        p=correlation_pca(z)
        np.testing.assert_allclose(p['eigenvalues'],[1,1])

    def test_pca_invalid(self):
        with self.assertRaises(ValueError):standardized(np.ones((300,3)))
        with self.assertRaises(ValueError):correlation_pca(self.x)

    def test_distance(self):
        c=np.array([[1,.5,-.5],[.5,1,0],[-.5,0,1.]])
        d=correlation_distance(c)
        self.assertAlmostEqual(d[0,1],.5)
        self.assertAlmostEqual(d[0,2],np.sqrt(.75))
        np.testing.assert_allclose(np.diag(d),0)
        with self.assertRaises(ValueError):correlation_distance([[1,2],[2,1]])

    def test_cluster_distance_matches_features(self):
        g=cluster_assets(self.z,self.corr)
        f=g['features']
        np.testing.assert_allclose(np.linalg.norm(f[:,None,:]-f[None,:,:],axis=2),g['distance'],atol=1e-12)

    def test_clusters_recover_pairs(self):
        g=cluster_assets(self.z,self.corr)
        for key in ['kmeans','hierarchical']:
            v=g[key]
            self.assertEqual(len(set(v)),3)
            for i in [0,2,4]:self.assertEqual(v[i],v[i+1])

    def test_reproducible(self):
        a=cluster_assets(self.z,self.corr);b=cluster_assets(self.z,self.corr)
        np.testing.assert_array_equal(a['kmeans'],b['kmeans'])
        np.testing.assert_array_equal(a['order'],b['order'])
        self.assertEqual(a['k_sweep'],b['k_sweep'])

    def test_invalid_cluster_count(self):
        for k in [1,6]:
            with self.assertRaises(ValueError):cluster_assets(self.z,self.corr,k)

    def test_hrp_two_assets(self):
        w,t=hrp_weights(np.diag([.04,.16]),[0,1])
        np.testing.assert_allclose(w,[.8,.2])
        self.assertEqual(len(t),1)

    def test_hrp_diagonal(self):
        v=np.array([.01,.02,.04,.08,.16,.32])
        w,t=hrp_weights(np.diag(v),[5,2,1,3,0,4])
        np.testing.assert_allclose(w,(1/v)/(1/v).sum())
        self.assertEqual(len(t),5)

    def test_hrp_invalid(self):
        with self.assertRaises(ValueError):hrp_weights(self.cov,[0]*6)
        with self.assertRaises(ValueError):hrp_weights(np.diag([0,1]),[0,1])

    def test_cap_projection(self):
        w=np.array([.7,.2,.1]);v=capped_projection(w,.4)
        np.testing.assert_allclose(v,[.4,.35,.25])
        ref=minimize(lambda u:np.sum((u-w)**2),[1/3]*3,bounds=[(0,.4)]*3,
                     constraints=[{'type':'eq','fun':lambda u:u.sum()-1}])
        np.testing.assert_allclose(v,ref.x,atol=1e-6)
        np.testing.assert_allclose(capped_projection(w,1/3),[1/3]*3)
        with self.assertRaises(ValueError):capped_projection(w,.3)

    def test_factor_risk(self):
        w=np.ones(6)/6;p=correlation_pca(self.z)
        shares=factor_risk(w,self.cov,p)
        self.assertAlmostEqual(shares.sum(),1)
        self.assertTrue(np.all(shares>=0))

    def test_compare_cap(self):
        a=analyze(self.x,cap=.2)
        for r in a['strategies']:
            self.assertAlmostEqual(sum(r['weights']),1)
            if r['strategy']!='hrp_standard':self.assertTrue(r['within_cap'])
        self.assertIn('hrp_standard',[r['strategy'] for r in a['strategies']])

    def test_cutoff_future_invariance(self):
        ix=pd.bdate_range('2014-01-01',periods=301)
        prices=pd.DataFrame(100*np.exp(np.vstack([np.zeros(6),np.cumsum(self.x,axis=0)])),index=ix)
        asof=ix[200];meta={'kind':'synthetic'}
        first,_=training_window(prices,meta,asof,150)
        changed=prices.copy();changed.loc[changed.index>asof]*=10
        second,_=training_window(changed,meta,asof,150)
        pd.testing.assert_frame_equal(first,second)
        a,b=analyze(first),analyze(second)
        np.testing.assert_allclose(a['pca']['ratios'],b['pca']['ratios'])
        np.testing.assert_array_equal(a['clusters']['kmeans'],b['clusters']['kmeans'])
        np.testing.assert_allclose(a['strategies'][3]['weights'],b['strategies'][3]['weights'])

class IntegrationTests(unittest.TestCase):
    def test_synthetic_end_to_end(self):
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            write_dataset(root/'data/processed/synthetic',synthetic(),'synthetic',{})
            with contextlib.redirect_stdout(io.StringIO()):
                a,out=run('synthetic',root=root,figures=False)
                b,out2=run('synthetic',root=root,figures=False,lookback=252)
            self.assertNotEqual(out,out2)
            self.assertTrue((out/'summary.json').exists())
            self.assertTrue((out/'pca_scores.csv').exists())
            self.assertEqual(b['window']['valid_returns'],252)
            self.assertTrue(a['pca']['sklearn_verified'])

if __name__=='__main__':unittest.main()
