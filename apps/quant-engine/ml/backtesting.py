"""ML08: close-to-close, long-only research ledger; not a live order simulator."""
import numpy as np
import pandas as pd
from scipy.cluster.hierarchy import linkage, leaves_list
from scipy.spatial.distance import squareform
from threadpoolctl import threadpool_limits
from ml.forecasting import make_panel, models, FEATURES, HORIZON
from ml.hybrid import allocations, WINDOW
from ml.unsupervised import correlation_distance, hrp_weights, capped_projection

STRATEGIES = ('equal_weight','historical_gmv','persistence21_gmv',
              'persistence63_gmv','random_forest_gmv','hrp_capped_projection')
DEFAULT_START = {'kaggle':'2015-10-06','synthetic':'2013-01-02'}
MIN_TRAIN_ORIGINS=30

def rebalance(holdings, cash, weights, fee):
    """Solve post-fee value V'=V-fee*sum(abs(V'*w-h)).
    Cash is used only at inception. Fees apply to both buys and sells.
    """
    h=np.asarray(holdings,float); w=np.asarray(weights,float)
    if h.ndim!=1 or w.shape!=h.shape or len(h)<2 or not np.isfinite(h).all() or not np.isfinite(w).all():
        raise ValueError('Invalid holdings or weights.')
    if (h<0).any() or (w<0).any() or abs(w.sum()-1)>2e-8 or not np.isfinite([cash,fee]).all() or cash<0 or not 0<=fee<1:
        raise ValueError('Invalid cash, fees or target.')
    value=float(h.sum()+cash)
    if value<=0: raise ValueError('Portfolio value must be positive.')
    w=w/w.sum()
    lo,hi=0.,1.
    current=h/value
    for _ in range(64):
        m=(lo+hi)/2
        if m+fee*np.abs(m*w-current).sum()>1: hi=m
        else: lo=m
    new=value*((lo+hi)/2)*w
    gross=float(np.abs(new-h).sum())
    cost=fee*gross
    np.testing.assert_allclose(new.sum()+cost,value,rtol=1e-12,atol=1e-9)
    return new, gross, cost

def decisions(past,cap=.4):
    """Only receives history through the signal close; all labels mature before it."""
    if len(past)<WINDOW or not np.isfinite(past.iloc[-WINDOW:].to_numpy()).all():
        raise ValueError('Incomplete trailing history at signal.')
    panel=make_panel(past)
    train=panel[panel.target_end<past.index[-1]]
    if train.origin.nunique()<MIN_TRAIN_ORIGINS:
        raise ValueError('Need at least 30 matured training origins at each decision.')
    # Feature construction for a new origin must NOT require a future target.
    x=past.iloc[-WINDOW:]
    v={f'rv{n}':np.sqrt(252*x.iloc[-n:].pow(2).mean()) for n in (5,21,63)}
    v.update({f'momentum{n}':np.expm1(np.log1p(x.iloc[-n:]).sum()) for n in (5,21,63)})
    v['downside21']=np.sqrt(252*x.iloc[-21:].clip(upper=0).pow(2).mean())
    v['market_rv21']=float(np.sqrt(252*x.iloc[-21:].mean(axis=1).pow(2).mean()))
    features=pd.DataFrame(v,index=x.columns)[FEATURES]
    model=models()['random_forest']
    with threadpool_limits(limits=1):
        model.fit(train[FEATURES],np.log(np.maximum(train.target.to_numpy(),1e-8)))
        forecast=np.exp(model.predict(features))
    a=allocations(past,forecast,cap)
    result={('random_forest_gmv' if k=='selected_forecast_gmv' else k):
            (np.asarray(v[0],float),float(v[1])) for k,v in a.items()}
    cov=np.cov(x.to_numpy(),rowvar=False,ddof=1)*252
    corr=np.corrcoef(x.to_numpy(),rowvar=False)
    order=leaves_list(linkage(squareform(correlation_distance(corr)),method='single'))
    w,_=hrp_weights(cov,order)
    w=capped_projection(w,cap)
    result['hrp_capped_projection']=(w,float(np.sqrt(w@cov@w)))
    for k,(w,vol) in result.items():
        if not np.isfinite(w).all() or w.min()<-1e-10 or w.max()>cap+2e-8 or abs(w.sum()-1)>2e-8:
            raise RuntimeError('Invalid decision weights.')
    info={'training_origins':int(train.origin.nunique()),'training_rows':len(train),
          'last_training_target_end':train.target_end.max(),
          'forecast':forecast,'features':features}
    return result,info

def simulate(grid,start,capital=10000.,fee_bps=10.,cap=.4,rf=.03):
    """Signal at close t, trade at close t+1. Holdings drift until next trade.
    Fixed 21-session signal schedule. No dropping future missing windows.
    """
    if not isinstance(grid,pd.DataFrame) or not isinstance(grid.index,pd.DatetimeIndex) or not grid.index.is_unique or not grid.index.is_monotonic_increasing or grid.columns.has_duplicates or len(grid.columns)<3:
        raise ValueError('Expected ordered distinct return grid with at least three assets.')
    if not np.isfinite([capital,fee_bps,cap,rf]).all() or capital<=0 or not 0<=fee_bps<10000 or not 0<cap<=1 or cap*len(grid.columns)<1-1e-12:
        raise ValueError('Invalid capital, fees, risk-free rate or cap.')
    if rf<=-1: raise ValueError('Risk-free annual rate must exceed -100%.')
    grid=grid.astype(float)
    if np.isinf(grid.to_numpy()).any() or (grid.to_numpy()<=-1).any(): raise ValueError('Invalid returns.')
    i=int(grid.index.searchsorted(pd.Timestamp(start)))
    if i<WINDOW or i+2>=len(grid): raise ValueError('Start lacks history or evaluation sessions.')
    # Fail closed rather than stitching equity curves across gaps.
    if not np.isfinite(grid.iloc[i+1:].to_numpy()).all():
        raise ValueError('Missing evaluation returns: cannot simulate continuous wealth. Repair data or choose a documented contiguous interval.')
    fee=fee_bps/10000
    n=len(grid.columns); signal_indices=list(range(i,len(grid)-2,HORIZON))
    states={k:np.zeros(n) for k in STRATEGIES}
    cash={k:float(capital) for k in STRATEGIES}
    daily=[]; trades=[]; targets=[]; forecasts=[]; metadata=[]
    for j in range(i+1,len(grid)):
        signal=j-1
        planned=signal in signal_indices
        if planned:
            # Signal function receives only data observable before execution.
            choices,info=decisions(grid.iloc[:signal+1],cap)
            metadata.append({'signal':grid.index[signal],'execution':grid.index[j],
                             'training_origins':info['training_origins'],'training_rows':info['training_rows'],
                             'last_training_target_end':info['last_training_target_end']})
            forecasts.extend({'signal':grid.index[signal],'symbol':s,'forecast_volatility':float(info['forecast'][k]),
                              **{f:float(info['features'].iloc[k][f]) for f in FEATURES}}
                             for k,s in enumerate(grid.columns))
        for name in STRATEGIES:
            h=states[name]; previous=float(h.sum()+cash[name])
            # Return ending at execution close belongs to the OLD portfolio.
            # At initial execution all capital is still cash.
            h=h*(1+grid.iloc[j].to_numpy())
            before=float(h.sum()+cash[name]); cost=gross=0.
            if planned:
                target,estimated=choices[name]
                new,gross,cost=rebalance(h,cash[name],target,fee)
                trades.append({'signal':grid.index[signal],'execution':grid.index[j],'strategy':name,
                               'pre_trade_value':before,'post_trade_value':float(new.sum()),
                               'gross_traded':gross,'gross_turnover':gross/before,'fee':cost,
                               'estimated_volatility':estimated})
                targets.extend({'signal':grid.index[signal],'execution':grid.index[j],
                                'strategy':name,'symbol':s,'target_weight':float(target[k]),
                                'pre_trade_value':float(h[k]),'post_trade_value':float(new[k])}
                               for k,s in enumerate(grid.columns))
                h=new;cash[name]=0.
            states[name]=h
            wealth=float(h.sum()+cash[name])
            if wealth<=0 or not np.isfinite(wealth): raise RuntimeError('Invalid ledger wealth.')
            daily.append({'date':grid.index[j],'strategy':name,'wealth':wealth,'fee':cost,
                          'gross_traded':gross,'net_return':wealth/previous-1,
                          'initial_execution':j==i+1,'max_drifted_weight':float(h.max()/wealth)})
    d=pd.DataFrame(daily); tr=pd.DataFrame(trades); w=pd.DataFrame(targets)
    metrics=[]
    for name,g in d.groupby('strategy',sort=False):
        wealth=np.r_[capital,g.wealth.to_numpy()]
        r=g.loc[~g.initial_execution,'net_return'].to_numpy()
        peak=np.maximum.accumulate(wealth)
        vol=float(r.std(ddof=1)*np.sqrt(252)) if len(r)>1 else 0.
        daily_rf=(1+rf)**(1/252)-1
        metrics.append({'strategy':name,'initial_capital':float(capital),'final_wealth':float(wealth[-1]),
                        'net_return':float(wealth[-1]/capital-1),
                        'annualized_return':float((wealth[-1]/capital)**(252/len(r))-1),
                        'annualized_volatility':vol,'annualized_rms':float(np.sqrt(252*np.mean(r*r))),
                        'sharpe':float((r.mean()-daily_rf)*252/vol) if vol>1e-12 else None,
                        'max_drawdown':float(np.min(wealth/peak-1)),
                        'total_fees':float(g.fee.sum()),'total_gross_traded':float(g.gross_traded.sum()),
                        'mean_rebalance_gross_turnover':float(tr[(tr.strategy==name)&(tr.execution!=grid.index[i+1])].gross_turnover.mean()) if len(signal_indices)>1 else None,
                        'rebalances':len(signal_indices),'daily_return_observations':len(r)})
    summary={'requested_start':str(start),'first_signal':str(grid.index[i].date()),
             'first_execution':str(grid.index[i+1].date()),'last_close':str(grid.index[-1].date()),
             'cap':float(cap),'fee_bps_per_side':float(fee_bps),'risk_free_annual':float(rf),
             'initial_capital':float(capital),'horizon_sessions':HORIZON,
             'assets':list(grid.columns),'metrics':metrics,
             'warnings':['Exploratory retrospective walk-forward on previously examined fixed universe and period; not an untouched test.',
                         'Random Forest family/hyperparameters fixed from earlier research, retrained with strictly matured labels before each signal. No tuning on this backtest.',
                         'Close t signal; trade at next close; fractional positions, proportional fees only, no slippage, spread, taxes, interest, liquidity or order matching.',
                         'Adjusted-close returns proxy economic holding returns; not executable raw quotes. No liquidation at final close.',
                         'Cap enforced on rebalance targets, not continuously. Cash held until initial execution.',
                         'Initial fee included in terminal wealth and drawdown; risk/Sharpe exclude initial execution event with zero market exposure.',
                         'Risk-free rate is a research assumption. Annualization uses 252 sessions.',
                         'Missing evaluation returns fail closed; no future-window filtering or gap stitching.']}
    return summary,d,tr,w,pd.DataFrame(forecasts),pd.DataFrame(metadata)
