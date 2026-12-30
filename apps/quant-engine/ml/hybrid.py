"""ML07: risk forecasts -> covariance -> constrained allocation.
All dates and data are retrospective research. No orders, no wealth backtest.
"""
import numpy as np
import pandas as pd
from ml.forecasting import make_panel, chronological_split, evaluate, HORIZON
from ml.optimization import PortfolioProblem

WINDOW=63
STRATEGIES=('equal_weight','historical_gmv','persistence21_gmv','persistence63_gmv','selected_forecast_gmv')

def forecast_covariance(volatility, correlation):
    """Annualized RMS risk proxy: D C D, preserving historical correlations."""
    d=np.asarray(volatility,float); c=np.asarray(correlation,float)
    if d.ndim!=1 or len(d)<2 or c.shape!=(len(d),len(d)):
        raise ValueError('Incompatible forecast dimensions.')
    if not np.isfinite(d).all() or (d<=0).any() or not np.isfinite(c).all():
        raise ValueError('Forecast volatilities must be positive finite numbers.')
    if not np.allclose(c,c.T,atol=1e-10,rtol=0) or not np.allclose(np.diag(c),1,atol=1e-10,rtol=0):
        raise ValueError('Invalid correlation symmetry or diagonal.')
    if np.linalg.eigvalsh(c).min() < -1e-10:
        raise ValueError('Correlation must be positive semidefinite.')
    out=d[:,None]*((c+c.T)/2)*d[None,:]
    return out

def allocations(past, selected, cap=.4):
    """Pure decision function: input history ends at origin; no targets accepted."""
    if not isinstance(past,pd.DataFrame) or past.columns.has_duplicates or len(past.columns)<2:
        raise ValueError('Expected a distinct asset return matrix.')
    if not past.index.is_unique or not past.index.is_monotonic_increasing or len(past)<WINDOW:
        raise ValueError('Insufficient or unordered history.')
    x=past.iloc[-WINDOW:].to_numpy(dtype=float)
    if not np.isfinite(x).all() or (x<=-1).any() or (x.std(axis=0,ddof=1)<=0).any():
        raise ValueError('Incomplete or constant trailing returns.')
    n=x.shape[1]
    if not np.isfinite(cap) or not 0<cap<=1 or n*cap<1-1e-12:
        raise ValueError('Infeasible cap.')
    c=np.corrcoef(x,rowvar=False)
    hist=np.cov(x,rowvar=False,ddof=1)*252
    rv21=np.sqrt(np.mean(x[-21:]**2,axis=0)*252)
    rv63=np.sqrt(np.mean(x**2,axis=0)*252)
    selected=np.asarray(selected,float)
    if selected.shape!=(n,): raise ValueError('Forecast vector must match assets.')
    matrices={
        'equal_weight':forecast_covariance(rv63,c),
        'historical_gmv':hist,
        'persistence21_gmv':forecast_covariance(rv21,c),
        'persistence63_gmv':forecast_covariance(rv63,c),
        'selected_forecast_gmv':forecast_covariance(selected,c)
    }
    results={}
    # No expected return forecasts: use zero means to isolate variance minimization.
    for name,cov in matrices.items():
        problem=PortfolioProblem(np.zeros(n),cov,cap=cap,rf=0)
        alloc=problem.equal_weight() if name=='equal_weight' else problem.minimum_variance()
        results[name]=(alloc.weights,alloc.volatility,alloc.certificate_gap,cov)
    return results

def realized_risk(future,weights):
    """Constant-weight daily returns, annualized RMS over a complete 21-session window."""
    a=np.asarray(future,float);w=np.asarray(weights,float)
    if a.ndim!=2 or a.shape!=(HORIZON,len(w)) or not np.isfinite(a).all() or (a<=-1).any():
        raise ValueError('Incomplete or invalid forward evaluation window.')
    if not np.isfinite(w).all() or (w< -1e-10).any() or abs(w.sum()-1)>2e-8:
        raise ValueError('Invalid weights.')
    return float(np.sqrt(252*np.mean((a@w)**2)))

def experiment(grid, cap=.4):
    """Reproduce ML05's fixed chronological holdout, freeze selection/refit pre-test.
    Only complete retrospective origins are evaluated, as in ML05.
    """
    panel=make_panel(grid)
    _,_,test=chronological_split(panel)
    forecast_summary,predictions=evaluate(panel)
    winner=forecast_summary['selected_on_validation']
    selected=predictions[(predictions['split']=='test')&(predictions.model==winner)]
    symbols=list(grid.columns)
    rows=[]; weights=[]; asset_forecasts=[]
    for origin,group in test.groupby('origin',sort=True):
        i=grid.index.get_loc(origin)
        if not isinstance(i,(int,np.integer)): raise ValueError('Ambiguous origin.')
        if group.target_end.nunique()!=1 or group.target_end.iloc[0]!=grid.index[i+HORIZON]:
            raise ValueError('Target end mismatch.')
        match=selected[selected.origin==origin].set_index('symbol').reindex(symbols)
        if len(match)!=len(symbols) or match.prediction.isna().any():
            raise ValueError('Missing forecast.')
        pred=match.prediction.to_numpy()
        decisions=allocations(grid.iloc[:i+1],pred,cap)
        # Future information is used only now, after all weights are fixed.
        future=grid.iloc[i+1:i+1+HORIZON]
        for j,s in enumerate(symbols):
            asset_forecasts.append({'origin':origin,'symbol':s,'method':winner,
                                    'forecast_volatility':float(pred[j]),
                                    'realized_volatility':float(match.target.iloc[j])})
        for name,(w,vol,gap,cov) in decisions.items():
            actual=realized_risk(future,w)
            rows.append({'origin':origin,'target_end':group.target_end.iloc[0],'strategy':name,
                         'estimated_volatility':vol,'realized_volatility':actual,
                         'certificate_gap':gap,'max_weight':float(w.max()),
                         'effective_holdings':float(1/(w@w))})
            weights.extend({'origin':origin,'strategy':name,'symbol':s,'weight':float(w[j])}
                           for j,s in enumerate(symbols))
    r=pd.DataFrame(rows); w=pd.DataFrame(weights); a=pd.DataFrame(asset_forecasts)
    metrics=[]
    for name,g in r.groupby('strategy',sort=False):
        e=g.estimated_volatility-g.realized_volatility
        metrics.append({'strategy':name,'windows':len(g),
                        'pooled_realized_rms':float(np.sqrt(np.mean(g.realized_volatility**2))),
                        'mean_realized_volatility':float(g.realized_volatility.mean()),
                        'mean_estimated_volatility':float(g.estimated_volatility.mean()),
                        'risk_forecast_mae':float(e.abs().mean()),
                        'risk_forecast_bias':float(e.mean()),
                        'mean_effective_holdings':float(g.effective_holdings.mean())})
    m=pd.DataFrame(metrics)
    pivot=r.pivot(index='origin',columns='strategy',values='realized_volatility')
    summary={'selected_on_validation':winner,'selected_is_ml':winner not in ('persistence21','persistence63'),
             'forecast_metrics':forecast_summary,'correlation_window':WINDOW,'horizon_sessions':HORIZON,
             'cap':float(cap),'origins':len(pivot),'assets':symbols,
             'selected_vs_persistence63_lower_realized_risk_windows':int((pivot.selected_forecast_gmv<pivot.persistence63_gmv-1e-10).sum()),
             'selected_vs_persistence63_tied_windows':int((abs(pivot.selected_forecast_gmv-pivot.persistence63_gmv)<=1e-10).sum()),
             'metrics':metrics,
             'warnings':['Complete-window retrospective holdout inherited from ML05; missing future windows are excluded.',
             'Frozen model choice/refit precedes first test origin; correlation and historical risk re-estimated at each origin.',
             'Forecast covariance uses RMS volatility proxies and historical centered correlations, not forecast correlations.',
             'Evaluation uses idealized constant weights every day, no execution lag, turnover, costs or wealth simulation.',
             'Same previously inspected holdout: exploratory comparison, not an untouched final test or evidence of superiority.',
             'Fixed universe and retrospective adjusted prices not point-in-time verified.']}
    return summary,r,w,a,m
