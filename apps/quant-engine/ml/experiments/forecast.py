"""Run the ML05 historical volatility forecast experiment."""
import argparse
import hashlib
import json
from pathlib import Path
import tempfile
import pandas as pd
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot,audit_snapshot
from ml.forecasting import make_panel,evaluate,HORIZON,FEATURES

def report(grid,out,provenance,figures=True):
    panel=make_panel(grid)
    summary,predictions=evaluate(panel)
    out=Path(out);out.mkdir(parents=True,exist_ok=True)
    summary.update({'horizon_sessions':HORIZON,'features':FEATURES,'provenance':provenance,
                    'return_grid_sha256':hashlib.sha256(grid.to_csv(float_format='%.17g').encode()).hexdigest(),
                    'warnings':['Historical forecast experiment, not live forecasts or investment advice.',
                                'Model selected using validation MAE only; test results descriptive, not for model tuning.',
                                'Fixed asset universe and publisher-adjusted prices are not point-in-time verified.',
                                'Pooled asset rows share dates and are not independent; no statistical significance claim.',
                                'Single chronological holdout, no trading backtest or costs.']})
    panel.to_csv(out/'feature_panel.csv',index=False)
    predictions.to_csv(out/'predictions.csv',index=False)
    pd.DataFrame([{'split':s,'model':m,**v} for s in ('validation','test') for m,v in summary[s].items()]).to_csv(out/'metrics.csv',index=False)
    summary['figures']=[]
    if figures:
        import matplotlib
        matplotlib.use('Agg')
        import matplotlib.pyplot as plt
        fig,ax=plt.subplots(figsize=(10,5),layout='constrained')
        metrics=pd.DataFrame({s:{m:v['mae']*100 for m,v in summary[s].items()} for s in ('validation','test')})
        metrics.plot.bar(ax=ax,rot=15)
        ax.set(ylabel='MAE (percentage points)',title='Forecast errors: lower is better')
        fig.savefig(out/'01_model_errors.png',dpi=150);plt.close(fig)
        fig,ax=plt.subplots(figsize=(10,4),layout='constrained')
        p=predictions[(predictions.split=='test')&(predictions.model==summary['selected_on_validation'])].groupby('origin')[['target','prediction']].mean()*100
        p.plot(ax=ax,marker='o');ax.set(ylabel='Annualized realized volatility (%)',title='Held-out test: cross-asset average realized vs forecast')
        fig.savefig(out/'02_test_forecasts.png',dpi=150);plt.close(fig)
        summary['figures']=['01_model_errors.png','02_test_forecasts.png']
    (out/'summary.json').write_text(json.dumps(summary,indent=2,allow_nan=False),encoding='utf-8')
    print(f'ML05 | {HORIZON}-session volatility forecast | {panel.origin.nunique()} complete origins | {len(panel)} asset-origin rows')
    for s in ('train','validation','test'):
        d=summary['splits'][s];print(f'{s}: {d["origins"]} origins | {d["first_origin"]} to {d["last_origin"]}')
    for m,v in summary['validation'].items():
        print(f'{m:20} validation MAE={v["mae"]*100:.3f} pp | test MAE={summary["test"][m]["mae"]*100:.3f} pp')
    print('Selected on validation:',summary['selected_on_validation'])
    print('HISTORICAL HOLDOUT ONLY |',out)
    return summary

def run(dataset,root=ROOT,figures=True):
    root=Path(root)
    prices,meta=load_snapshot(dataset,root)
    grid,audit=audit_snapshot(prices,meta)
    if audit['unexpected_observed_dates']: raise ValueError('Unexpected calendar dates.')
    base=root/'outputs'/'ml05'/dataset;base.mkdir(parents=True,exist_ok=True)
    out=Path(tempfile.mkdtemp(prefix='forecast-',dir=base))
    return report(grid,out,{'dataset':dataset,'snapshot_price_sha256':meta['prices_sha256'],'calendar_audit':audit},figures),out

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',choices=['kaggle','synthetic'],required=True)
    p.add_argument('--no-figures',action='store_true')
    args=p.parse_args();run(args.dataset,figures=not args.no_figures)
