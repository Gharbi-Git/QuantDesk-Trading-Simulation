"""ML09A: bounded, read-only educational analysis with an injectable price provider."""
from dataclasses import dataclass
from typing import Protocol
import hashlib
import json
import numpy as np
import pandas as pd
from scipy.cluster.hierarchy import linkage, leaves_list
from scipy.spatial.distance import squareform
from threadpoolctl import threadpool_limits
from ml.data_quality import load_snapshot, audit_snapshot
from ml.prepare_data import ROOT
from ml.recommendation import Preference, training_window, model_portfolio, baseline, current_analysis, validate_current
from ml.financial_math import moments, portfolio_statistics
from ml.optimization import PortfolioProblem
from ml.unsupervised import correlation_distance, hrp_weights, capped_projection, standardized, correlation_pca
from ml.forecasting import make_panel, models, FEATURES
from ml.explainability import sample_origins, exact_values
from ml.hybrid import allocations

VERSION = "ML09A-1"
DATASETS = ("kaggle", "synthetic")

@dataclass(frozen=True)
class MarketSnapshot:
    prices: pd.DataFrame
    metadata: dict

class PriceProvider(Protocol):
    def load(self, dataset: str) -> MarketSnapshot: ...

class PreparedPriceProvider:
    """Future D1 adapter must satisfy the same snapshot contract; no arbitrary URL."""
    def __init__(self, root=ROOT):
        self.root = root
    def load(self, dataset):
        if dataset not in DATASETS:
            raise ValueError("Unknown data source.")
        try:
            p, meta = load_snapshot(dataset, self.root)
        except FileNotFoundError:
            raise ValueError("Prepared dataset unavailable. Run ML00 preparation first.") from None
        return MarketSnapshot(p, meta)

def check(snapshot):
    p, m = snapshot.prices, snapshot.metadata
    if m.get("currency") != "USD" or m.get("kind") not in ("historical_research", "synthetic"):
        raise ValueError("ML09A supports daily USD equity/ETF research and synthetic weekdays only.")
    if m.get("kind") == "historical_research" and m.get("price_basis") != "adjusted":
        raise ValueError("Historical research requires declared adjusted prices.")
    if (not isinstance(p.index, pd.DatetimeIndex) or p.index.tz is not None or
        not p.index.equals(p.index.normalize()) or not p.index.is_unique or
        not p.index.is_monotonic_increasing or p.columns.has_duplicates or
        not 31 <= len(p) <= 5000 or not 2 <= len(p.columns) <= 16 or
        not all(isinstance(s,str) and 0 < len(s) <= 24 for s in p.columns) or
        not np.isfinite(p.to_numpy(dtype=float)).all() or (p <= 0).any().any()):
        raise ValueError("Invalid bounded daily price snapshot.")
    return p, m

def catalog(provider):
    rows=[]
    for dataset in DATASETS:
        try:
            p,m=check(provider.load(dataset))
            rows.append(dict(id=dataset,available=True,symbols=list(p.columns),
                first=str(p.index[0].date()),last=str(p.index[-1].date()),kind=m["kind"],
                currency=m["currency"],price_basis=m.get("price_basis"),source=m.get("source")))
        except (ValueError, OSError, KeyError, TypeError):
            rows.append(dict(id=dataset,available=False,reason="Missing or invalid prepared snapshot. See ML00 guide."))
    return {"version":VERSION,"datasets":rows,"live_available":False}

def forward_risk(grid, cap, explain_symbol):
    """Fixed ML08 RF recipe, refitted using only labels matured strictly before origin."""
    x=grid.iloc[-63:]
    if len(x)!=63 or not np.isfinite(x.to_numpy()).all():
        raise ValueError("Forecast requires 63 consecutive complete daily returns.")
    panel=make_panel(grid)
    train=panel[panel.target_end < grid.index[-1]].copy()
    if train.origin.nunique()<30:
        raise ValueError("Forecast needs at least 30 complete matured training origins.")
    v={f"rv{n}":np.sqrt(252*x.iloc[-n:].pow(2).mean()) for n in (5,21,63)}
    v.update({f"momentum{n}":np.expm1(np.log1p(x.iloc[-n:]).sum()) for n in (5,21,63)})
    v["downside21"]=np.sqrt(252*x.iloc[-21:].clip(upper=0).pow(2).mean())
    v["market_rv21"]=float(np.sqrt(252*x.iloc[-21:].mean(axis=1).pow(2).mean()))
    features=pd.DataFrame(v,index=x.columns)[FEATURES]
    model=models()["random_forest"]
    with threadpool_limits(limits=1):
        model.fit(train[FEATURES],np.log(np.maximum(train.target.to_numpy(),1e-8)))
        def predict(a):
            return np.exp(model.predict(pd.DataFrame(np.asarray(a),columns=FEATURES)))
        pred=predict(features)
        symbol=explain_symbol or str(x.columns[0])
        if symbol not in x.columns:
            raise ValueError("Explanation asset is not selected.")
        bg=sample_origins(train,4)
        base,phi,out=exact_values(predict,bg[FEATURES],features.loc[[symbol]])
    a=allocations(grid,pred,cap)["selected_forecast_gmv"]
    digest=hashlib.sha256(train.to_csv(index=False).encode()).hexdigest()
    return dict(status="available",model="random_forest",recipe="ML08 fixed RF recipe; not reselected on this sample",
        training_sha256=digest,origin=str(grid.index[-1].date()),horizon_sessions=21,
        training_origins=int(train.origin.nunique()),training_rows=len(train),
        last_training_target_end=str(train.target_end.max().date()),
        assets=[dict(symbol=s,forecast=float(pred[i]),persistence21=float(features.loc[s,"rv21"]),
                     persistence63=float(features.loc[s,"rv63"])) for i,s in enumerate(x.columns)],
        explanation=dict(symbol=symbol,base=float(base),prediction=float(out[0]),
                         contributions=dict(zip(FEATURES,phi[0].tolist())),background_rows=len(bg),
                         residual=float(base+phi[0].sum()-out[0])),
        hybrid=dict(weights=dict(zip(x.columns,a[0].tolist())),estimated_volatility=float(a[1])),
        warnings=["Forecast of annualized next-21-session RMS volatility, not price or return.",
                  "Finite empirical background exact interventional Shapley values; not causal.",
                  "Hybrid covariance uses forecast RMS scales and historical 63-session correlation.",
                  "No new independent out-of-sample validation is implied by this fit."])

def analyze(provider, dataset, symbols=None, as_of=None, lookback=252, profile="balanced",
            cap=.4, rf=.03, capital=10000., risk_aversion=10., max_volatility=.20,
            target_return=None, current=None, forecast=False, explain_symbol=None):
    p,m=check(provider.load(dataset))
    selected=list(p.columns) if symbols is None else list(symbols)
    if not 2<=len(selected)<=16 or len(set(selected))!=len(selected) or not set(selected)<=set(p.columns):
        raise ValueError("Select 2–16 distinct available assets.")
    if current is not None and m["kind"]=="synthetic":
        raise ValueError("Synthetic assets cannot represent current account holdings.")
    if not 126<=lookback<=5000:
        raise ValueError("Lookback must be 126–5000 expected sessions.")
    daily,details=training_window(p,m,as_of,lookback,selected,126)
    mu,cov,corr=moments(daily)
    if not np.isfinite(corr).all():
        raise ValueError("Constant price history: correlation and risk modeling unavailable.")
    pref=Preference(profile,cap,rf,risk_aversion,max_volatility,target_return,capital)
    problem=PortfolioProblem(mu,cov,cap,rf)
    current_w=validate_current(selected,current)
    result=model_portfolio(mu,cov,selected,pref,current)
    bench=baseline(mu,cov,selected,cap,rf,capital,current)
    old=current_analysis(mu,cov,selected,current,cap,rf)
    order=leaves_list(linkage(squareform(correlation_distance(corr)),method="single"))
    hw,_=hrp_weights(cov,order)
    hw=capped_projection(hw,cap)
    hs=portfolio_statistics(hw,mu,cov,rf)
    zz,*_=standardized(daily)
    pc=correlation_pca(zz)
    frontier=[dict(mean=a.mean,volatility=a.volatility) for _,a in problem.frontier(21)]
    cutoff=pd.Timestamp(details["last_observed_close"])
    past=p.loc[p.index<=cutoff,selected]
    grid,_=audit_snapshot(past,m)
    # Fingerprint only observed history through the cutoff, never future prices.
    fingerprint=hashlib.sha256(past.to_csv().encode()).hexdigest()
    out=dict(version=VERSION,provenance=dict(dataset=dataset,kind=m["kind"],source=m.get("source"),
        currency=m["currency"],price_basis=m.get("price_basis"),price_basis_note=m.get("price_basis_note"),
        source_sha256=m.get("prices_sha256"),as_of_sha256=fingerprint,annualization=252,
        live=False,**details),symbols=selected,objective=result,benchmark=bench,current=old,
        hrp=dict(weights=dict(zip(selected,hw.tolist())),annual_mean=hs["annual_arithmetic_mean"],
                 annual_volatility=hs["annual_volatility"],sharpe=hs["illustrative_sharpe"]),
        frontier=frontier,correlation=corr.tolist(),covariance=cov.tolist(),
        asset_statistics=[dict(symbol=s,annual_mean=float(mu[i]),annual_volatility=float(np.sqrt(cov[i,i]))) for i,s in enumerate(selected)],
        pca=dict(explained_variance_ratio=np.asarray(pc["ratios"]).tolist()),
        forecast=dict(status="not_requested"),
        warnings=["Historical arithmetic estimates are not expected future returns.",
                  "Long-only, fully invested risky-asset sleeve; no cash, options or leverage in optimizer.",
                  "Current-account comparisons, if requested, apply historical covariance to current stock weights, not historical account holdings.",
                  "No execution, order submission, tax, spread or transaction-cost estimate.",
                  "Fixed universe and publisher-declared adjustment limitations."])
    if forecast:
        try:
            out["forecast"]=forward_risk(grid,cap,explain_symbol)
        except ValueError as exc:
            out["forecast"]=dict(status="unavailable",reason=str(exc))
    # No NaN/Infinity is allowed on the wire.
    json.dumps(out,allow_nan=False)
    return out
