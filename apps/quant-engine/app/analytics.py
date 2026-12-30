"""Q01: daily, aligned, single-currency, fully-invested long-only research."""
from datetime import date
import numpy as np
from scipy.optimize import minimize

VERSION = 'q01.1'
TOL = 1e-8

class ResearchError(ValueError):
    pass

def calculate(req):
    symbols = req.symbols
    n = len(symbols)
    if len(set(symbols)) != n:
        raise ResearchError('Duplicate symbols.')
    dates = [r.date for r in req.prices]
    if any(a >= b for a,b in zip(dates,dates[1:])):
        raise ResearchError('Dates must be unique and strictly increasing.')
    if req.as_of > date.today():
        raise ResearchError('As-of cannot be in the future.')
    rows = [r for r in req.prices if r.date <= req.as_of and (req.start_date is None or r.date >= req.start_date)]
    if len(rows) < 31:
        raise ResearchError('At least 31 aligned daily prices (30 returns) are required.')
    if req.start_date and req.start_date > req.as_of:
        raise ResearchError('Start date must precede as-of.')
    if any(len(r.values)!=n for r in req.prices):
        raise ResearchError('Every price row must have one value per symbol.')
    p = np.array([r.values for r in rows], dtype=float)
    if not np.isfinite(p).all() or (p<=0).any():
        raise ResearchError('Prices must be finite and strictly positive; align missing rows before import.')
    with np.errstate(over='ignore', invalid='ignore', divide='ignore'):
        r = p[1:] / p[:-1] - 1
        log_r = np.diff(np.log(p),axis=0)
    if not np.isfinite(r).all() or np.max(np.abs(r))>100:
        raise ResearchError('Invalid or extreme daily price change; review data and corporate actions.')
    k = req.periods_per_year
    mu = r.mean(axis=0)*k
    cov = np.atleast_2d(np.cov(r,rowvar=False,ddof=1))*k
    cov = (cov+cov.T)/2
    sd = np.sqrt(np.maximum(np.diag(cov),0))
    denom = np.outer(sd,sd)
    corr = np.divide(cov,denom,out=np.zeros_like(cov),where=denom>0)
    corr = np.clip(corr,-1,1)
    corr_list = [[float(corr[i,j]) if denom[i,j]>0 else None for j in range(n)] for i in range(n)]
    equal = np.full(n,1/n)
    w = np.array(req.weights if req.weights is not None else equal, dtype=float)
    if w.shape!=(n,) or not np.isfinite(w).all() or (w<0).any() or abs(w.sum()-1)>TOL:
        raise ResearchError('Current weights must be nonnegative, one per asset, and sum to 1.')
    w = w/w.sum()
    cap = req.max_weight
    if n*cap < 1-1e-14:
        raise ResearchError('Infeasible maximum weight: number of assets × cap must be at least 100%.')
    # Scale objective to keep solver tolerances meaningful for low-variance portfolios.
    scale = float(np.max(np.abs(cov)))
    if scale==0 or abs(n*cap-1)<=1e-14:
        opt=equal.copy()
        solver='analytic: zero covariance or unique feasible allocation'
    else:
        c = cov/scale
        sol = minimize(lambda x: float(x@c@x), equal, jac=lambda x:2*c@x,
            method='SLSQP', bounds=[(0,cap)]*n,
            constraints=[{'type':'eq','fun':lambda x:float(x.sum()-1),'jac':lambda x:np.ones(n)}],
            options={'ftol':1e-12,'maxiter':1000})
        if not sol.success or not np.isfinite(sol.x).all() or abs(sol.x.sum()-1)>TOL or sol.x.min() < -TOL or sol.x.max()>cap+TOL:
            raise ResearchError('Minimum variance solver did not converge to a feasible solution.')
        opt=np.clip(sol.x,0,cap)
        opt/=opt.sum()
        if opt.max()>cap+TOL or opt@c@opt > equal@c@equal+TOL:
            raise ResearchError('Solution failed independent feasibility or benchmark check.')
        solver='SciPy SLSQP: converged, feasibility and equal-weight checked'
    def metrics(x):
        daily=r@x
        if (daily<=-1).any():
            raise ResearchError('Invalid portfolio return.')
        pathlog=np.r_[0.,np.cumsum(np.log1p(daily))]
        if np.max(np.abs(pathlog))>100 or abs(pathlog[-1]*k/len(daily))>100:
            raise ResearchError('Compounded return out of numerical range.')
        wealth=np.exp(pathlog)
        vol=float(np.sqrt(max(0,x@cov@x)))
        er=float(x@mu)
        rc=x*(cov@x)/vol if vol>0 else None
        return {'weights':x.tolist(),'expected_return':er,'volatility':vol,
                'sharpe':(er-req.risk_free_rate)/vol if vol>1e-12 else None,
                'cumulative_return':float(wealth[-1]-1),'annualized_geometric_return':float(np.expm1(pathlog[-1]*k/len(daily))),
                'max_drawdown':float(np.min(np.expm1(pathlog-np.maximum.accumulate(pathlog)))),
                'risk_contributions':rc.tolist() if rc is not None else [None]*n,
                'wealth':wealth.tolist()}
    return {'version':VERSION,'symbols':symbols,'currency':req.currency,'source':req.source,'price_basis':req.price_basis,
        'as_of':req.as_of.isoformat(),'dates':[row.date.isoformat() for row in rows], 'observations':len(r),
        'periods_per_year':k,'risk_free_rate':req.risk_free_rate,'max_weight':cap,'solver':solver,
        'asset_expected_returns':mu.tolist(),'asset_volatilities':sd.tolist(),'covariance':cov.tolist(),'correlation':corr_list,
        'asset_mean_daily_log_returns':log_r.mean(axis=0).tolist(),
        'current':metrics(w),'equal_weight':metrics(equal),'minimum_variance':metrics(opt),
        'warnings':['In-sample, constant-weight daily rebalanced illustration, without costs; not a backtest.',
                    'Annualization assumes the declared number of observations per year; input calendar is not independently verified.',
                    'Data source and price adjustment are user-declared, not independently verified.'] + (['Unadjusted prices: splits and dividends can distort results.'] if req.price_basis!='adjusted' else [])}
