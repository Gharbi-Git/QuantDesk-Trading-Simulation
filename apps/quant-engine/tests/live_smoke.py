import json
from urllib.request import Request,urlopen
from .test_q01 import fixture
q=fixture()
with urlopen(Request('http://127.0.0.1:8071/api/quant/analytics',data=json.dumps(q).encode(),headers={'Content-Type':'application/json'}),timeout=30) as r:
    a=json.load(r)
assert a['observations']==180
assert abs(sum(a['minimum_variance']['weights'])-1)<1e-8
assert a['minimum_variance']['volatility']<=a['equal_weight']['volatility']+1e-8
print('LIVE API: PASS (180 returns, feasible weights, lower/equal volatility)')
