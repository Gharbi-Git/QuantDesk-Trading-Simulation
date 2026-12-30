"""Generate ML03 educational model portfolios; no trades or suitability claims."""
import argparse
import hashlib
import json
from pathlib import Path
import tempfile
import pandas as pd
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot
from ml.financial_math import moments
from ml.recommendation import (PROFILES, Preference, Unavailable, training_window,
                               model_portfolio, baseline, current_analysis, validate_current)

def run(dataset, profile='all', cap=.4, rf=.03, risk_aversion=10., max_volatility=.2,
        target_return=None, capital=10000., as_of=None, lookback=0, symbols=None,
        current=None, root=ROOT, figures=True):
    root=Path(root)
    if profile!='all' and profile not in PROFILES: raise ValueError('Unknown profile.')
    prices,meta=load_snapshot(dataset,root)
    daily,window=training_window(prices,meta,as_of,lookback,symbols)
    symbols=list(daily.columns)
    validate_current(symbols,current)
    mu,cov,_=moments(daily)
    selected=list(PROFILES) if profile=='all' else [profile]
    # Validate all preference parameters even if only baseline would use some.
    prefs=[Preference(name,cap,rf,risk_aversion,max_volatility,target_return,capital) for name in selected]
    rows=[baseline(mu,cov,symbols,cap,rf,capital,current)]
    for pref in prefs:
        try: rows.append(model_portfolio(mu,cov,symbols,pref,current))
        except Unavailable as exc:
            rows.append({'profile':pref.profile,'objective':PROFILES[pref.profile],
                         'status':'unavailable','reason':str(exc)})
    config={'profile':profile,'cap':cap,'risk_free':rf,'risk_aversion':risk_aversion,
            'growth_max_volatility':max_volatility,'target_return':target_return,
            'virtual_capital':capital,'as_of':window['as_of_requested'],'lookback':lookback,
            'symbols':symbols,'current_weights':current,'figures':figures}
    used_hash=hashlib.sha256(daily.to_csv(float_format='%.17g').encode()).hexdigest()
    base=root/'outputs'/'ml03'/dataset
    base.mkdir(parents=True,exist_ok=True)
    # Unique run directory so alternative preferences never overwrite prior research.
    out=Path(tempfile.mkdtemp(prefix=window['last_observed_close']+'-',dir=base))
    available=[r for r in rows if r['status']=='available']
    keys=['profile','objective','status','annual_mean','annual_volatility','sharpe','effective_holdings',
          'nonzero_holdings','one_way_turnover','return_floor_used','volatility_ceiling_used',
          'risk_aversion_used','return_bracket_width','reason']
    pd.DataFrame([{k:r.get(k) for k in keys} for r in rows]).to_csv(out/'profile_comparison.csv',index=False)
    pd.DataFrame([{'profile':r['profile'],**x} for r in available for x in r['positions']]).to_csv(out/'positions.csv',index=False)
    pd.DataFrame(cov,index=symbols,columns=symbols).to_csv(out/'covariance.csv',index_label='symbol')
    pd.Series(mu,index=symbols,name='annual_mean').to_csv(out/'expected_returns.csv',index_label='symbol')
    summary={'dataset':dataset,'kind':meta['kind'],'source':meta['source'],
             'snapshot_price_sha256':meta['prices_sha256'],'estimation_returns_sha256':used_hash,
             'window':window,'parameters':config,'profiles':rows,
             'current_portfolio':current_analysis(mu,cov,symbols,current,cap,rf),
             'warnings':[*meta['warnings'],
                         'Educational scenarios, not investment advice or a suitability assessment.',
                         'Profile labels are explicit research presets, not validated personal risk categories.',
                         'Historical moment estimates, not forecasts, guarantees, or out-of-sample evidence.',
                         'Growth volatility ceiling applies only to estimated volatility, not realized losses.',
                         'Cutoff restricts price observations; retrospective adjusted prices and fixed universe are not point-in-time verified.',
                         'The source snapshot is already intersected across all eight original assets, even for a selected subset.',
                         'No trades, transaction costs, liquidity, cash, taxes, or integer shares.']}
    if figures:
        from ml.recommendation_plots import plot_profiles
        summary['figures']=plot_profiles(available,symbols,out/'figures',meta['kind'])
    else: summary['figures']=[]
    (out/'summary.json').write_text(json.dumps(summary,indent=2,allow_nan=False),encoding='utf-8')
    print(f'ML03 {dataset} | as of {window["as_of_requested"]} | {len(daily)} audited returns | cap={cap:.0%}')
    for r in rows:
        if r['status']=='unavailable':
            print(f'{r["profile"]:15} UNAVAILABLE: {r["reason"]}'); continue
        s='undefined' if r['sharpe'] is None else f'{r["sharpe"]:.4f}'
        print(f'{r["profile"]:15} mean={r["annual_mean"]:7.2%} vol={r["annual_volatility"]:7.2%} Sharpe={s}')
        print('  '+', '.join(f'{k}={v:.2%}' for k,v in r['weights'].items()))
    print(f'EDUCATIONAL / HISTORICAL ESTIMATES ONLY | {len(summary["figures"])} figures | {out}')
    return summary,out

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',choices=['kaggle','synthetic'],required=True)
    p.add_argument('--profile',choices=['all',*PROFILES],default='all')
    p.add_argument('--cap',type=float,default=.4)
    p.add_argument('--risk-free',type=float,default=.03)
    p.add_argument('--risk-aversion',type=float,default=10.)
    p.add_argument('--max-volatility',type=float,default=.2,help='Growth profile only.')
    p.add_argument('--target-return',type=float,help='Target profile only; default feasible midpoint.')
    p.add_argument('--capital',type=float,default=10000.)
    p.add_argument('--as-of',help='ISO date, not later than final snapshot date.')
    p.add_argument('--lookback',type=int,default=0,help='Expected return sessions; 0 uses all history through cutoff.')
    p.add_argument('--symbols',help='Comma-separated available symbols.')
    p.add_argument('--current-weights',type=Path,help='JSON object of fully invested decimal weights.')
    p.add_argument('--no-figures',action='store_true')
    a=p.parse_args()
    current=None if a.current_weights is None else json.loads(a.current_weights.read_text(encoding='utf-8-sig'))
    run(a.dataset,a.profile,a.cap,a.risk_free,a.risk_aversion,a.max_volatility,a.target_return,a.capital,
        a.as_of,a.lookback,None if a.symbols is None else a.symbols.split(','),current,figures=not a.no_figures)

if __name__=='__main__': main()
