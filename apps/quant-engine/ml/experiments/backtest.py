"""ML08: exploratory continuous portfolio wealth simulation."""
import argparse
import hashlib
import json
from pathlib import Path
import tempfile
import numpy as np
import pandas as pd
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot,audit_snapshot
from ml.backtesting import simulate,DEFAULT_START

def report(grid,out,provenance,start,capital=10000.,fee_bps=10.,cap=.4,rf=.03,figures=True):
    s,d,t,w,f,m=simulate(grid,start,capital,fee_bps,cap,rf)
    out=Path(out);out.mkdir(parents=True,exist_ok=True)
    for name,frame in [('daily_wealth',d),('trades',t),('target_weights',w),('asset_forecasts',f),('decision_audit',m),('comparison',pd.DataFrame(s['metrics']))]:
        frame.to_csv(out/(name+'.csv'),index=False)
    s['provenance']=provenance
    s['return_grid_sha256']=hashlib.sha256(grid.to_csv(float_format='%.17g').encode()).hexdigest()
    s['figures']=[]
    if figures:
        import matplotlib
        matplotlib.use('Agg')
        import matplotlib.pyplot as plt
        wealth=d.pivot(index='date',columns='strategy',values='wealth')
        drawdown=wealth/wealth.cummax().clip(lower=capital)-1
        def plot(name,frame,title,ylabel,kind='line'):
            fig,ax=plt.subplots(figsize=(12,5),layout='constrained')
            frame.plot(ax=ax,kind=kind,rot=15 if kind=='bar' else 0)
            ax.set(title=title,ylabel=ylabel)
            fig.savefig(out/name,dpi=150);plt.close(fig);s['figures'].append(name)
        plot('01_net_wealth.png',wealth,'Net portfolio wealth after modeled trading fees','Virtual USD')
        plot('02_drawdown.png',drawdown*100,'Drawdown from running peak (including initial capital)','Drawdown (%)')
        plot('03_cumulative_fees.png',d.pivot(index='date',columns='strategy',values='fee').cumsum(),'Cumulative trading fees','Virtual USD')
        plot('04_gross_turnover.png',t.pivot(index='execution',columns='strategy',values='gross_turnover')*100,'Gross traded notional / pre-trade value','Gross turnover (%)')
        plot('05_risk_return.png',pd.DataFrame(s['metrics']).set_index('strategy')[['annualized_return','annualized_volatility']]*100,'Net annualized return and realized volatility','Percent','bar')
    (out/'summary.json').write_text(json.dumps(s,indent=2,allow_nan=False),encoding='utf-8')
    print(f"ML08 | signal {s['first_signal']} | execution {s['first_execution']} | last {s['last_close']} | fee {fee_bps:g} bps per side")
    for r in s['metrics']:
        sharpe='NA' if r['sharpe'] is None else f"{r['sharpe']:.3f}"
        print(f"{r['strategy']:24} net={r['net_return']:7.2%} vol={r['annualized_volatility']:6.2%} Sharpe={sharpe} DD={r['max_drawdown']:7.2%} fees={r['total_fees']:.2f} final={r['final_wealth']:.2f}")
    print('EXPLORATORY WALK-FORWARD ONLY |',out)
    return s

def run(dataset,root=ROOT,start=None,capital=10000.,fee_bps=10.,cap=.4,rf=.03,figures=True):
    root=Path(root);prices,meta=load_snapshot(dataset,root)
    grid,audit=audit_snapshot(prices,meta)
    if audit['unexpected_observed_dates']: raise ValueError('Unexpected calendar dates.')
    base=root/'outputs'/'ml08'/dataset;base.mkdir(parents=True,exist_ok=True)
    out=Path(tempfile.mkdtemp(prefix='backtest-',dir=base))
    return report(grid,out,{'dataset':dataset,'snapshot_price_sha256':meta['prices_sha256'],'calendar_audit':audit},
                  start or DEFAULT_START[dataset],capital,fee_bps,cap,rf,figures),out

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',required=True,choices=['kaggle','synthetic'])
    p.add_argument('--start',help='First signal on or after ISO date')
    p.add_argument('--capital',type=float,default=10000.)
    p.add_argument('--fee-bps',type=float,default=10.)
    p.add_argument('--cap',type=float,default=.4)
    p.add_argument('--risk-free',type=float,default=.03)
    p.add_argument('--no-figures',action='store_true')
    a=p.parse_args();run(a.dataset,start=a.start,capital=a.capital,fee_bps=a.fee_bps,cap=a.cap,rf=a.risk_free,figures=not a.no_figures)
