import tempfile
import unittest
from pathlib import Path
import numpy as np
import pandas as pd
from fastapi.testclient import TestClient
from ml.prepare_data import write_dataset, synthetic
from ml.intelligence import PreparedPriceProvider, MarketSnapshot, analyze, catalog
from ml.intelligence_api import create_app

class TestML09(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp=tempfile.TemporaryDirectory()
        cls.root=Path(cls.temp.name)
        write_dataset(cls.root/'data/processed/synthetic',synthetic(),'synthetic',{})
        cls.provider=PreparedPriceProvider(cls.root)
        cls.client=TestClient(create_app(cls.provider))
        cls.result=analyze(cls.provider,'synthetic',forecast=True)
    @classmethod
    def tearDownClass(cls):
        cls.client.close()
        cls.temp.cleanup()
    def test_catalog_missing_dataset(self):
        d=catalog(self.provider)
        self.assertFalse(d['live_available'])
        self.assertFalse(d['datasets'][0]['available'])
        self.assertTrue(d['datasets'][1]['available'])
    def test_allocation_feasible(self):
        for a in ('objective','benchmark','hrp'):
            w=list(self.result[a]['weights'].values())
            self.assertAlmostEqual(sum(w),1,places=7)
            self.assertLessEqual(max(w),.4000001)
            self.assertGreaterEqual(min(w),0)
    def test_pca_and_correlation(self):
        self.assertAlmostEqual(sum(self.result['pca']['explained_variance_ratio']),1)
        np.testing.assert_allclose(np.diag(self.result['correlation']),1)
    def test_asof_future_invariance(self):
        s=self.provider.load('synthetic')
        date='2013-12-31'
        modified=s.prices.copy()
        modified.loc[modified.index>date]*=1.5
        class Adapter:
            def load(self,dataset): return MarketSnapshot(modified,s.metadata)
        a=analyze(self.provider,'synthetic',as_of=date,forecast=True)
        b=analyze(Adapter(),'synthetic',as_of=date,forecast=True)
        self.assertEqual(a['provenance']['as_of_sha256'],b['provenance']['as_of_sha256'])
        self.assertEqual(a['objective'],b['objective'])
        self.assertEqual(a['forecast']['status'],'available')
        self.assertEqual(a['forecast'],b['forecast'])
    def test_future_cutoff_rejected(self):
        with self.assertRaises(ValueError):
            analyze(self.provider,'synthetic',as_of='2026-12-13')
    def test_cap_rejected(self):
        with self.assertRaises(ValueError):
            analyze(self.provider,'synthetic',cap=.2)
    def test_unknown_asset_rejected(self):
        with self.assertRaises(ValueError):
            analyze(self.provider,'synthetic',symbols=['DEMO_1','UNKNOWN'])
    def test_synthetic_current_rejected(self):
        with self.assertRaises(ValueError):
            analyze(self.provider,'synthetic',current={'DEMO_1':1})
    def test_matured_forecast_and_shap(self):
        f=self.result['forecast']
        self.assertEqual(f['status'],'available')
        self.assertLess(f['last_training_target_end'],f['origin'])
        self.assertGreaterEqual(f['training_origins'],30)
        x=f['explanation']
        self.assertAlmostEqual(x['base']+sum(x['contributions'].values()),x['prediction'],places=10)
        self.assertAlmostEqual(sum(f['hybrid']['weights'].values()),1,places=7)
    def test_short_training_unavailable_but_analysis_works(self):
        a=analyze(self.provider,'synthetic',as_of='2011-01-04',forecast=True)
        self.assertEqual(a['forecast']['status'],'unavailable')
        self.assertIn('objective',a)
    def test_http_success_and_strict_schema(self):
        a=self.client.post('/analyze',json={'dataset':'synthetic'})
        self.assertEqual(a.status_code,200,a.text)
        self.assertEqual(a.json()['provenance']['kind'],'synthetic')
        self.assertEqual(self.client.post('/analyze',json={'dataset':'synthetic','url':'http://example.com'}).status_code,422)
    def test_http_local_policy(self):
        self.assertEqual(self.client.get('/catalog',headers={'Origin':'http://evil.example'}).status_code,403)
        self.assertEqual(self.client.get('/health',headers={'Host':'evil.example'}).status_code,403)
        self.assertEqual(self.client.post('/analyze',content=b'x'*16385).status_code,413)
    def test_http_unavailable(self):
        self.assertEqual(self.client.post('/analyze',json={'dataset':'kaggle'}).status_code,422)
