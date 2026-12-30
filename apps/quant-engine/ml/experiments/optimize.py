"""ML02: re-estimate classical allocations using ML01 audited one-session returns."""
import argparse
import json
import platform
from pathlib import Path
import numpy as np
import pandas as pd
import scipy
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot, audit_snapshot
from ml.financial_math import moments, portfolio_statistics
from ml.optimization import PortfolioProblem

def run(dataset, cap=.4, rf=.03, points=41, risk_aversion=3., root=ROOT, figures=True):
    root=Path(root)
    prices, meta=load_snapshot(dataset,root)
    grid,audit=audit_snapshot(prices,meta)
    if audit['unexpected_observed_dates']:
        raise ValueError('Unexpected observed dates; resolve calendar audit before optimization.')
    daily=grid.dropna(how='any')
    if len(daily)<30: raise ValueError('At least 30 complete daily intervals required.')
    mu,cov,_=moments(daily)
    symbols=list(prices.columns)
    problem=PortfolioProblem(mu,cov,cap,rf)
    gmv=problem.minimum_variance()
    maxret=problem.maximum_return()
    target=(gmv.mean+maxret.mean)/2
    allocations={'equal_weight':problem.equal_weight(),'minimum_variance':gmv,
                 'maximum_return':maxret,'target_return':problem.target_return(target),
                 'mean_variance':problem.mean_variance(risk_aversion)}
    unavailable={}
    try:
        allocations['maximum_sharpe']=problem.maximum_sharpe()
    except ValueError as exc:
        unavailable['maximum_sharpe']=str(exc)
    frontier=problem.frontier(points)
    # Include tangency separately; sampled frontier is not an exact max-Sharpe search.
    risk_curve=[(v,problem.mean_variance(v)) for v in (0.,.25,.5,1.,2.,3.,5.,10.,20.,50.,100.)]
    caps=sorted(set([1/len(symbols),max(1/len(symbols),.25),max(1/len(symbols),.4),.6,.8,1.,cap]))
    cap_curve=[]
    for c in caps:
        q=PortfolioProblem(mu,cov,c,rf)
        cap_curve.append((c,q.minimum_variance()))
    def metrics(key,a):
        return {'strategy':key,'annual_mean':a.mean,'annual_volatility':a.volatility,'sharpe':a.sharpe,
                'certificate_gap':a.certificate_gap,'active_lower':','.join(symbols[i] for i in a.active_lower),
                'active_upper':','.join(symbols[i] for i in a.active_upper),'weight_sum':float(a.weights.sum()),
                'nonzero_holdings':int(np.count_nonzero(a.weights>1e-7))}
    rows=[metrics(k,a) for k,a in allocations.items()]
    weights=pd.DataFrame({k:a.weights for k,a in allocations.items()},index=symbols).T
    risk=pd.DataFrame({k:portfolio_statistics(a.weights,mu,cov,rf)['risk_share'] if a.volatility>1e-12 else np.full(len(symbols),np.nan)
                       for k,a in allocations.items()},index=symbols).T
    front=pd.DataFrame([{'target':t,**metrics('frontier',a),**dict(zip(symbols,a.weights))} for t,a in frontier])
    aversion=pd.DataFrame([{'risk_aversion':v,**metrics('mean_variance',a),**dict(zip(symbols,a.weights))} for v,a in risk_curve])
    caps_df=pd.DataFrame([{'cap':c,**metrics('minimum_variance',a),**dict(zip(symbols,a.weights))} for c,a in cap_curve])
    out=root/'outputs'/'ml02'/dataset
    out.mkdir(parents=True,exist_ok=True)
    pd.DataFrame(rows).to_csv(out/'strategy_comparison.csv',index=False)
    weights.to_csv(out/'weights.csv',index_label='strategy')
    risk.to_csv(out/'risk_shares.csv',index_label='strategy')
    front.to_csv(out/'efficient_frontier.csv',index=False)
    aversion.to_csv(out/'risk_aversion.csv',index=False)
    caps_df.to_csv(out/'cap_sensitivity.csv',index=False)
    pd.DataFrame(cov,index=symbols,columns=symbols).to_csv(out/'covariance.csv',index_label='symbol')
    pd.Series(mu,index=symbols,name='annual_mean').to_csv(out/'expected_returns.csv',index_label='symbol')
    label='SYNTHETIC / NOT MARKET DATA' if dataset=='synthetic' else 'Historical research / IN-SAMPLE ONLY'
    if figures:
        from ml.optimization_plots import plot_results
        images=plot_results(rows,weights,risk,front,aversion,caps_df,symbols,out/'figures',label)
    else: images=[]
    summary={'dataset':dataset,'kind':meta['kind'],'source':meta['source'],'price_sha256':meta['prices_sha256'],
             'first':meta['first'],'last':meta['last'],'symbols':symbols,'calendar_audit':audit,
             'annualization':252,'weight_cap':cap,'risk_free_assumption':rf,'risk_aversion':risk_aversion,
             'target_return_assumption':target,'strategies':rows,'weights':{k:dict(zip(symbols,a.weights.tolist())) for k,a in allocations.items()},
             'unavailable':unavailable,'frontier_points':len(frontier),'figures':images,
             'runtime':{'python':platform.python_version(),'numpy':np.__version__,'scipy':scipy.__version__,'pandas':pd.__version__},
             'warnings':[*meta['warnings'],'Reoptimized from audited full-sample daily moments. No prospective backtest.',
                         'Constant annual risk-free assumption, not historical realized cash returns.',
                         'Positive-excess Sharpe solver explicitly excludes all-nonpositive excess cases and undefined zero-volatility cases.',
                         'No transaction costs, turnover limits, forecasts or claim of generalization.',
                         'Convex certificates are numerical first-order checks, not symbolic proof or market validity.']}
    (out/'summary.json').write_text(json.dumps(summary,indent=2,allow_nan=False),encoding='utf-8')
    print(f'ML02 {dataset}: {len(daily)} audited daily returns | cap={cap:.0%} | assumed rf={rf:.2%}')
    for k,a in allocations.items():
        print(f'{k:18} mean={a.mean:8.2%} vol={a.volatility:7.2%} Sharpe={a.sharpe:.4f}' if a.sharpe is not None
              else f'{k:18} mean={a.mean:8.2%} vol={a.volatility:7.2%} Sharpe=undefined')
        print('  '+', '.join(f'{s}={w:.2%}' for s,w in zip(symbols,a.weights)))
    for k,v in unavailable.items(): print(f'{k}: unavailable ({v})')
    print(f'IN-SAMPLE ONLY | {len(frontier)} frontier points | {len(images)} figures | {out}')
    return summary

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dataset',choices=['kaggle','synthetic'],required=True)
    parser.add_argument('--cap',type=float,default=.4)
    parser.add_argument('--risk-free',type=float,default=.03)
    parser.add_argument('--points',type=int,default=41)
    parser.add_argument('--risk-aversion',type=float,default=3.)
    parser.add_argument('--no-figures',action='store_true')
    args=parser.parse_args()
    run(args.dataset,args.cap,args.risk_free,args.points,args.risk_aversion,figures=not args.no_figures)
