import csv
from copy import deepcopy
from pathlib import Path
from datetime import date,timedelta
import numpy as np
import pytest
from fastapi.testclient import TestClient
from app.main import app

client=TestClient(app)

def fixture():
    with (Path(__file__).parents[1]/'app/static/example.csv').open() as f:
        reader=csv.reader(f); symbols=next(reader)[1:];prices=[{'date':r[0],'values':[float(x) for x in r[1:]]} for r in reader]
    return dict(symbols=symbols,prices=prices,as_of=prices[-1]['date'],source='synthetic test',price_basis='adjusted',max_weight=.45)

def run(q=None):
    res=client.post('/api/quant/analytics',json=fixture() if q is None else q)
    assert res.status_code==200,res.text
    return res.json()

def test_health_and_page():
    assert client.get('/api/quant/health').json()['status']=='ok'
    assert 'Quant Lab' in client.get('/').text
    assert client.get('/static/app.js').status_code==200

def test_math_and_covariance():
    q=fixture();a=run(q);p=np.array([r['values'] for r in q['prices']]);r=p[1:]/p[:-1]-1
    np.testing.assert_allclose(a['asset_expected_returns'],r.mean(0)*252)
    np.testing.assert_allclose(a['asset_mean_daily_log_returns'],np.log(p[1:]/p[:-1]).mean(0))
    np.testing.assert_allclose(a['covariance'],np.cov(r.T)*252)
    np.testing.assert_allclose(a['correlation'],np.corrcoef(r.T))
    assert np.min(np.linalg.eigvalsh(a['covariance']))>=-1e-12

def test_minimum_variance():
    a=run();w=np.array(a['minimum_variance']['weights']);assert w.sum()==pytest.approx(1);assert min(w)>=0;assert max(w)<=.45+1e-8
    assert a['minimum_variance']['volatility']<=a['equal_weight']['volatility']+1e-10
    assert sum(a['minimum_variance']['risk_contributions'])==pytest.approx(a['minimum_variance']['volatility'])
    np.testing.assert_allclose(a['equal_weight']['weights'],[.2]*5)

def test_known_analytic_two_assets():
    q=fixture();a=np.array([.01,-.01,.01,-.01]*15);b=np.array([.02,.02,-.02,-.02]*15);p=100*np.vstack([np.ones(2),np.cumprod(1+np.c_[a,b],axis=0)])
    q.update(symbols=['A','B'],prices=[{'date':(date(2024,1,1)+timedelta(days=i)).isoformat(),'values':r.tolist()} for i,r in enumerate(p)],max_weight=1)
    out=run(q);np.testing.assert_allclose(out['minimum_variance']['weights'],[.8,.2],atol=1e-7)

def test_constant_zero_risk():
    q=fixture();[r.update(values=[100]*5) for r in q['prices']];a=run(q)
    assert a['minimum_variance']['volatility']==0;assert a['minimum_variance']['sharpe'] is None;assert a['correlation'][0][0] is None
    assert a['minimum_variance']['max_drawdown']==0

def test_cap_unique():
    q=fixture();q['max_weight']=.2;assert run(q)['minimum_variance']['weights']==[.2]*5

def test_in_sample_wealth_and_drawdown():
    q=fixture();q['weights']=[1,0,0,0,0];a=run(q);p=np.array([r['values'][0] for r in q['prices']]);w=p/p[0]
    np.testing.assert_allclose(a['current']['wealth'],w)
    assert a['current']['max_drawdown']==pytest.approx(min(w/np.maximum.accumulate(w)-1))

def test_asof_fence_and_start():
    q=fixture();q['as_of']=q['prices'][70]['date'];q['start_date']=q['prices'][10]['date'];a=run(q)
    for r in q['prices'][71:]:r['values']=[999999]*5
    assert run(q)==a;assert a['observations']==60

def test_repeatable():
    assert run()==run()

@pytest.mark.parametrize('mutate',[
    lambda q:q.update(max_weight=.1),lambda q:q.update(weights=[.1]*5),lambda q:q.update(weights=[-1,1,1,0,0]),
    lambda q:q.update(symbols=['A']*5),lambda q:q['prices'][2].update(date=q['prices'][1]['date']),
    lambda q:q['prices'][0].update(values=[0]*5),lambda q:q['prices'][0].update(values=[1]*4),
    lambda q:q.update(as_of=q['prices'][10]['date']),lambda q:q.update(as_of='2999-01-01'),
    lambda q:q.update(currency='dollars'),lambda q:q.update(extra_field=True),lambda q:q.update(start_date='2025-01-01')])
def test_invalid(mutate):
    q=fixture();mutate(q);assert client.post('/api/quant/analytics',json=q).status_code==422

def test_origin_and_host():
    assert client.get('/api/quant/health',headers={'origin':'https://evil.example'}).status_code==403
    assert client.get('/api/quant/health',headers={'host':'evil.example'}).status_code==403
