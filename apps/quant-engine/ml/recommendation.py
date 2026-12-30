"""ML03: transparent educational model portfolios; not a suitability assessment.
All returns, weights and risk parameters are decimals.
"""
from dataclasses import dataclass
import math
import numpy as np
import pandas as pd
from ml.data_quality import audit_snapshot
from ml.financial_math import moments, portfolio_statistics
from ml.optimization import PortfolioProblem

PROFILES = {
    'conservative': 'Minimize estimated variance',
    'balanced': 'Maximize mean minus a variance penalty',
    'growth': 'Maximize estimated mean subject to a volatility ceiling',
    'risk_adjusted': 'Maximize positive-excess Sharpe ratio',
    'target': 'Minimize variance subject to an estimated return floor',
}

class Unavailable(ValueError):
    """A requested educational objective is infeasible or undefined."""

@dataclass(frozen=True)
class Preference:
    profile: str
    cap: float = .4
    rf: float = .03
    risk_aversion: float = 10.
    max_volatility: float = .20
    target_return: float | None = None
    capital: float = 10000.

    def __post_init__(self):
        if self.profile not in PROFILES: raise ValueError('Unknown profile.')
        vals = [self.cap,self.rf,self.risk_aversion,self.max_volatility,self.capital]
        if not np.isfinite(vals).all() or not 0<self.cap<=1 or self.risk_aversion<0 or self.max_volatility<=0 or self.capital<=0:
            raise ValueError('Invalid preference parameters.')
        if self.target_return is not None and not math.isfinite(self.target_return):
            raise ValueError('Invalid return target.')

def training_window(prices, meta, as_of=None, lookback=0, symbols=None, minimum=126):
    """Only observed closes at or before cutoff enter the estimates.
    Lookback counts expected return sessions (0 = expanding history).
    Missing endpoints remain missing; do not compress before selecting window.
    """
    if not isinstance(lookback,int) or lookback<0 or not isinstance(minimum,int) or minimum<2:
        raise ValueError('Invalid lookback or minimum sample.')
    requested = list(prices.columns) if symbols is None else list(symbols)
    if len(requested)<2 or len(set(requested))!=len(requested) or not set(requested)<=set(prices.columns):
        raise ValueError('Choose at least two distinct available symbols.')
    if as_of is None: cutoff=prices.index[-1]
    else:
        try: cutoff=pd.Timestamp(as_of)
        except Exception as exc: raise ValueError('Invalid as-of date.') from exc
        if pd.isna(cutoff) or cutoff.tz is not None or cutoff!=cutoff.normalize():
            raise ValueError('As-of must be a date, not a timestamp.')
    if cutoff>prices.index[-1]: raise ValueError('As-of exceeds dataset coverage; no extrapolation.')
    past=prices.loc[prices.index<=cutoff,requested]
    if len(past)<minimum+1: raise ValueError('Insufficient historical observations before as-of.')
    grid,audit=audit_snapshot(past,meta)
    if audit['unexpected_observed_dates']: raise ValueError('Unexpected historical session dates.')
    grid=grid.iloc[1:]
    if lookback: grid=grid.tail(lookback)
    daily=grid.dropna(how='any')
    if len(daily)<minimum: raise ValueError(f'Need at least {minimum} valid one-session returns; got {len(daily)}.')
    details={'as_of_requested':str(cutoff.date()),'last_observed_close':str(past.index[-1].date()),
             'window_first_return_session':str(grid.index[0].date()),
             'window_last_return_session':str(grid.index[-1].date()),
             'first_valid_return':str(daily.index[0].date()),'last_valid_return':str(daily.index[-1].date()),
             'lookback_sessions_requested':lookback,'window_sessions':len(grid),'valid_returns':len(daily),
             'excluded_return_dates':[str(x.date()) for x in grid.index[grid.isna().any(axis=1)]],
             'calendar_audit_through_last_close':audit}
    return daily,details

def risk_bounded_return(problem, ceiling):
    """Maximize mean subject to estimated volatility <= ceiling.
    Bisection over feasible target-return QPs. Returns feasible lower
    bound and bracket width in annual return units (not an exact certificate).
    """
    if not math.isfinite(ceiling) or ceiling<=0: raise ValueError('Invalid volatility ceiling.')
    low=problem.minimum_variance()
    high=problem.maximum_return()
    if low.volatility>ceiling+1e-10:
        raise Unavailable(f'Volatility ceiling {ceiling:.2%} below feasible minimum {low.volatility:.2%}.')
    if high.volatility<=ceiling:
        return high,0.
    lo,hi=low.mean,high.mean
    best=low
    for _ in range(45):
        if hi-lo<=1e-7: break
        mid=(lo+hi)/2
        candidate=problem.target_return(mid)
        if candidate.volatility<=ceiling:
            lo,best=mid,candidate
        else: hi=mid
    if best.volatility>ceiling+1e-10: raise RuntimeError('Risk ceiling violated.')
    return best,float(hi-lo)

def validate_current(symbols, current):
    if current is None: return None
    if not isinstance(current,dict) or not set(current)<=set(symbols):
        raise ValueError('Current weights must be an object of selected symbols only.')
    if any(isinstance(v,bool) or not isinstance(v,(int,float)) for v in current.values()):
        raise ValueError('Current weights must be numeric decimals.')
    w=np.array([current.get(s,0.) for s in symbols],float)
    if not np.isfinite(w).all() or (w<0).any() or abs(w.sum()-1)>1e-8:
        raise ValueError('Current weights must be nonnegative and sum to 1; no cash or leverage.')
    return w

def describe(problem, allocation, symbols, capital, current=None):
    w=allocation.weights
    stats=portfolio_statistics(w,problem.mu,problem.cov,problem.rf)
    risk=stats['risk_share']
    hhi=float(w@w)
    entries=[]
    for i,s in enumerate(symbols):
        entries.append({'symbol':s,'weight':float(w[i]),'virtual_amount':float(capital*w[i]),
                        'annual_mean_contribution':float(w[i]*problem.mu[i]),
                        'risk_share':None if risk is None else float(risk[i]),
                        'weight_change':None if current is None else float(w[i]-current[i])})
    return {'annual_mean':allocation.mean,'annual_volatility':allocation.volatility,'sharpe':allocation.sharpe,
            'weights':dict(zip(symbols,w.tolist())), 'positions':entries,
            'effective_holdings':1/hhi,'nonzero_holdings':int(np.count_nonzero(w>1e-7)),
            'active_upper':[symbols[i] for i in allocation.active_upper],
            'active_lower':[symbols[i] for i in allocation.active_lower],
            'solver_certificate_gap':allocation.certificate_gap,
            'one_way_turnover':None if current is None else float(np.abs(w-current).sum()/2),
            'largest_positive_risk_share':None if risk is None else symbols[int(np.argmax(risk))],
            'negative_risk_contributors':[] if risk is None else [s for s,x in zip(symbols,risk) if x< -1e-10]}

def model_portfolio(mu,cov,symbols,pref,current=None):
    if len(symbols)!=len(mu) or len(set(symbols))!=len(symbols): raise ValueError('Invalid symbols.')
    problem=PortfolioProblem(mu,cov,pref.cap,pref.rf)
    current=validate_current(symbols,current)
    gap=None; target=None
    if pref.profile=='conservative': a=problem.minimum_variance()
    elif pref.profile=='balanced': a=problem.mean_variance(pref.risk_aversion)
    elif pref.profile=='growth': a,gap=risk_bounded_return(problem,pref.max_volatility)
    elif pref.profile=='risk_adjusted':
        try: a=problem.maximum_sharpe()
        except ValueError as exc: raise Unavailable(str(exc)) from exc
    else:
        target=pref.target_return
        if target is None: target=(problem.minimum_variance().mean+problem.max_mean)/2
        if target>problem.max_mean+1e-10: raise Unavailable('Return floor exceeds feasible maximum.')
        a=problem.target_return(target)
    result=describe(problem,a,symbols,pref.capital,current)
    result.update({'profile':pref.profile,'objective':PROFILES[pref.profile],
                   'status':'available','return_floor_used':target,
                   'volatility_ceiling_used':pref.max_volatility if pref.profile=='growth' else None,
                   'risk_aversion_used':pref.risk_aversion if pref.profile=='balanced' else None,
                   'return_bracket_width':gap})
    return result

def baseline(mu,cov,symbols,cap,rf,capital,current=None):
    problem=PortfolioProblem(mu,cov,cap,rf)
    result=describe(problem,problem.equal_weight(),symbols,capital,validate_current(symbols,current))
    result.update({'profile':'equal_weight','objective':'Equal-weight benchmark','status':'available'})
    return result

def current_analysis(mu,cov,symbols,current,cap,rf):
    w=validate_current(symbols,current)
    if w is None: return None
    s=portfolio_statistics(w,mu,cov,rf)
    return {'weights':dict(zip(symbols,w.tolist())),'annual_mean':s['annual_arithmetic_mean'],
            'annual_volatility':s['annual_volatility'],'sharpe':s['illustrative_sharpe'],
            'above_model_weight_cap':[symbol for symbol,x in zip(symbols,w) if x>cap+1e-8],
            'risk_shares':None if s['risk_share'] is None else dict(zip(symbols,s['risk_share'].tolist()))}
