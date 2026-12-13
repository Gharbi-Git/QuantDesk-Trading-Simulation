"""ML07: compare historical and forecast-risk minimum-variance allocations."""
import argparse
import hashlib
import json
from pathlib import Path
import tempfile
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot,audit_snapshot
from ml.hybrid import experiment

def report(grid,out,provenance,cap=.4,figures=True):
    s,r,w,a,m=experiment(grid,cap)
    out=Path(out);out.mkdir(parents=True,exist_ok=True)
    r.to_csv(out/'window_risk.csv',index=False)
    w.to_csv(out/'weights.csv',index=False)
    a.to_csv(out/'asset_forecasts.csv',index=False)
    m.to_csv(out/'comparison.csv',index=False)
    s['provenance']=provenance
    s['return_grid_sha256']=hashlib.sha256(grid.to_csv(float_format='%.17g').encode()).hexdigest()
    s['figures']=[]
    if figures:
        import matplotlib
        matplotlib.use('Agg')
        import matplotlib.pyplot as plt
        fig,ax=plt.subplots(figsize=(10,5),layout='constrained')
        m.set_index('strategy')[['mean_estimated_volatility','mean_realized_volatility']].mul(100).plot.bar(ax=ax,rot=15)
        ax.set(ylabel='Annualized volatility (%)',title='Held-out risk comparison (mean estimate vs mean realized RMS)')
        fig.savefig(out/'01_risk_comparison.png',dpi=150);plt.close(fig)
        fig,ax=plt.subplots(figsize=(11,5),layout='constrained')
        r.pivot(index='origin',columns='strategy',values='realized_volatility').mul(100).plot(ax=ax)
        ax.set(ylabel='Annualized realized RMS (%)',title='Realized risk by 21-session window')
        fig.savefig(out/'02_window_risk.png',dpi=150);plt.close(fig)
        fig,ax=plt.subplots(figsize=(10,5),layout='constrained')
        w[w.strategy=='selected_forecast_gmv'].pivot(index='origin',columns='symbol',values='weight').mul(100).plot.area(ax=ax,linewidth=0)
        ax.set(ylabel='Capital weight (%)',title='Selected forecast allocation by decision date',ylim=(0,100))
        fig.savefig(out/'03_forecast_allocations.png',dpi=150);plt.close(fig)
        s['figures']=['01_risk_comparison.png','02_window_risk.png','03_forecast_allocations.png']
    (out/'summary.json').write_text(json.dumps(s,indent=2,allow_nan=False),encoding='utf-8')
    print(f'ML07 | selected on validation: {s["selected_on_validation"]} | {s["origins"]} paired held-out windows | cap={cap:.0%}')
    for row in s['metrics']:
        print(f'{row["strategy"]:24} pooled realized risk={row["pooled_realized_rms"]:.2%} | mean estimate={row["mean_estimated_volatility"]:.2%} | risk MAE={row["risk_forecast_mae"]*100:.3f} pp')
    print('Selected forecast vs persistence63: lower-risk windows',s['selected_vs_persistence63_lower_realized_risk_windows'],'/',s['origins'])
    print('RETROSPECTIVE RISK COMPARISON ONLY |',out)
    return s

def run(dataset,root=ROOT,cap=.4,figures=True):
    root=Path(root)
    prices,meta=load_snapshot(dataset,root)
    grid,audit=audit_snapshot(prices,meta)
    if audit['unexpected_observed_dates']: raise ValueError('Unexpected calendar dates.')
    dest=root/'outputs'/'ml07'/dataset;dest.mkdir(parents=True,exist_ok=True)
    out=Path(tempfile.mkdtemp(prefix='hybrid-',dir=dest))
    return report(grid,out,{'dataset':dataset,'snapshot_price_sha256':meta['prices_sha256'],'calendar_audit':audit},cap,figures),out

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',required=True,choices=['kaggle','synthetic'])
    p.add_argument('--cap',type=float,default=.4)
    p.add_argument('--no-figures',action='store_true')
    args=p.parse_args()
    run(args.dataset,cap=args.cap,figures=not args.no_figures)
