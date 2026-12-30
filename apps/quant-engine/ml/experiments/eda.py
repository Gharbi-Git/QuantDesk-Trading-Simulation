"""ML01 report: reuse Q01 allocations, audit daily intervals, compute and plot statistics."""
import argparse
import json
from pathlib import Path
import platform
import numpy as np
import pandas as pd
import scipy
from app.analytics import calculate
from app.main import ResearchRequest
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot, audit_snapshot
from ml.financial_math import moments, asset_statistics, portfolio_statistics, observed_wealth, drawdown
from ml.visualizations import create_figures


def run(dataset, root=ROOT, figures=True):
    root = Path(root)
    prices, meta = load_snapshot(dataset, root)
    daily_grid, audit = audit_snapshot(prices, meta)
    daily = daily_grid.dropna(how='any')
    if len(daily)<30:
        raise ValueError('Fewer than 30 complete one-session return intervals after audit.')
    # Preserve the original Q01 solution; do NOT silently change ML00 estimates.
    request = ResearchRequest(symbols=meta['symbols'],
        prices=[{'date': d.date(), 'values': row.tolist()} for d,row in zip(prices.index, prices.to_numpy())],
        as_of=meta['last'], source=meta['source'], currency=meta['currency'],
        price_basis=meta['price_basis'], max_weight=.40, risk_free_rate=.03, periods_per_year=252)
    baseline = calculate(request)
    mu,cov,corr = moments(daily)
    stats=asset_statistics(prices,daily)
    weights={name: np.array(baseline[name]['weights']) for name in ('equal_weight','minimum_variance')}
    wealth=pd.DataFrame({name:observed_wealth(prices,w) for name,w in weights.items()})
    risk_shares={}; rows=[]; contributions=[]
    for name,w in weights.items():
        m=portfolio_statistics(w,mu,cov)
        risk_shares[name]=m['risk_share']
        rows.append({'strategy':name,'ml00_annual_mean':baseline[name]['expected_return'],
                     'ml00_annual_volatility':baseline[name]['volatility'],
                     'audited_annual_mean':m['annual_arithmetic_mean'], 'audited_annual_volatility':m['annual_volatility'],
                     'illustrative_sharpe_rf_3pct':m['illustrative_sharpe'],
                     'observed_cumulative_return':wealth[name].iloc[-1]-1,
                     'observed_max_drawdown':drawdown(wealth[name]).min()})
        for i,s in enumerate(prices.columns):
            contributions.append({'strategy':name,'symbol':s,'weight':w[i],
                'volatility_contribution':None if m['risk_contribution'] is None else m['risk_contribution'][i],
                'risk_share':None if m['risk_share'] is None else m['risk_share'][i]})
    report=root/'outputs'/'ml01'/dataset
    report.mkdir(parents=True,exist_ok=True)
    stats.to_csv(report/'asset_statistics.csv',index_label='symbol')
    pd.DataFrame(cov,index=prices.columns,columns=prices.columns).to_csv(report/'covariance.csv',index_label='symbol')
    pd.DataFrame(corr,index=prices.columns,columns=prices.columns).to_csv(report/'correlation.csv',index_label='symbol')
    pd.DataFrame(rows).to_csv(report/'portfolio_comparison.csv',index=False)
    pd.DataFrame(contributions).to_csv(report/'risk_contributions.csv',index=False)
    daily_grid.to_csv(report/'session_returns.csv',index_label='date')
    np.log1p(daily_grid).to_csv(report/'session_log_returns.csv',index_label='date')
    wealth.to_csv(report/'observed_portfolio_wealth.csv',index_label='date')
    (report/'calendar_audit.json').write_text(json.dumps(audit,indent=2),encoding='utf-8')
    label=('SYNTHETIC — NOT MARKET DATA' if dataset=='synthetic' else 'Historical research / publisher-declared adjusted closes')
    images=create_figures(prices,daily_grid,stats,cov,corr,weights,risk_shares,wealth,report/'figures',label) if figures else []
    summary={'dataset':dataset,'kind':meta['kind'],'source':meta['source'],'price_basis':meta['price_basis'],
             'price_sha256':meta['prices_sha256'],'first':meta['first'],'last':meta['last'],'assets':meta['symbols'],
             'calendar_audit':audit,'q01_version':baseline['version'],'periods_per_year':252,'risk_free_rate_assumption':.03,
             'weight_cap':.40,'weights':{k:v.tolist() for k,v in weights.items()},'portfolios':rows,
             'figures':images,'runtime':{'python':platform.python_version(),'numpy':np.__version__,'pandas':pd.__version__,'scipy':scipy.__version__},
             'warnings':[*meta['warnings'],'Full-sample Q01 weights are reused, not reoptimized with audited returns.',
              'Daily statistics exclude intervals missing either expected endpoint; rolling windows do not bridge gaps.',
              'Wealth resets weights at observed closes, can span missing sessions, excludes costs and uses hindsight weights; not a backtest.',
              'CAGR uses elapsed calendar years; annual arithmetic mean and covariance use a 252-session scaling assumption.',
              'Jarque-Bera is descriptive; dependence and changing volatility limit its interpretation.',
              'Calendar library is a reference, not independent confirmation of source data; corporate actions not independently audited.']}
    (report/'summary.json').write_text(json.dumps(summary,indent=2,ensure_ascii=True,allow_nan=False),encoding='utf-8')
    print(f"ML01 {dataset}: {len(prices)} prices | {len(daily)} valid one-session returns | {meta['first']} to {meta['last']}")
    print('Expected sessions:',audit['expected_sessions'],'Missing:',audit['missing_sessions'],'Unexpected:',audit['unexpected_observed_dates'])
    print('Excluded return end dates:',audit['excluded_return_end_dates'])
    print('\nAsset statistics (annual arithmetic mean / volatility / calendar CAGR):')
    for s,row in stats.iterrows(): print(f'  {s:8} {row.annual_arithmetic_mean:8.2%} {row.annual_volatility:8.2%} {row.calendar_cagr:8.2%}')
    print('\nOriginal Q01 weights, evaluated on audited one-session returns (not reoptimized):')
    for row in rows: print(f"  {row['strategy']}: mean={row['audited_annual_mean']:.2%}, volatility={row['audited_annual_volatility']:.2%}, observed drawdown={row['observed_max_drawdown']:.2%}")
    print(f'IN-SAMPLE ONLY | {len(images)} figures | {report}')
    return summary


if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',choices=['kaggle','synthetic'],required=True)
    p.add_argument('--no-figures',action='store_true')
    args=p.parse_args()
    run(args.dataset,figures=not args.no_figures)
