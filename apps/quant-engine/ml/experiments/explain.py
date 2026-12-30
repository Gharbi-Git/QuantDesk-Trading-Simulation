"""ML06 historical volatility explanations. Uses ML05 selection without test tuning."""
import argparse
import hashlib
import json
from pathlib import Path
import tempfile
import numpy as np
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot,audit_snapshot
from ml.forecasting import make_panel,FEATURES
from ml.explainability import explain_panel

def report(grid,out,provenance,background_dates=8,explain_dates=5,figures=True,verify=True):
    summary,local,importance,bg=explain_panel(make_panel(grid),background_dates,explain_dates,verify)
    out=Path(out);out.mkdir(parents=True,exist_ok=True)
    summary['provenance']=provenance
    summary['return_grid_sha256']=hashlib.sha256(grid.to_csv(float_format='%.17g').encode()).hexdigest()
    local.to_csv(out/'local_explanations.csv',index=False)
    importance.to_csv(out/'global_importance.csv',index=False)
    bg[['origin','target_end','symbol',*FEATURES]].to_csv(out/'background.csv',index=False)
    # First chronological explained origin and alphabetically first asset: not cherry-picked.
    example=local.iloc[0]
    ordered=sorted(FEATURES,key=lambda f:abs(example['shap_'+f]),reverse=True)
    summary['example']={'symbol':str(example.symbol),'origin':str(example.origin.date()),
                        'target_end':str(example.target_end.date()),'base_volatility':float(example.base_volatility),
                        'forecast':float(example.prediction),'observed':float(example.target),
                        'contributions':[{'feature':f,'value':float(example[f]),'shap_pp':float(100*example['shap_'+f])} for f in ordered]}
    summary['figures']=[]
    if figures:
        import matplotlib
        matplotlib.use('Agg')
        import matplotlib.pyplot as plt
        fig,ax=plt.subplots(figsize=(9,5),layout='constrained')
        im=importance.sort_values('mean_abs_shap')
        ax.barh(im.feature,100*im.mean_abs_shap)
        ax.set(xlabel='Mean absolute SHAP (volatility percentage points)',title='Global importance on explained held-out sample')
        fig.savefig(out/'01_global_importance.png',dpi=150);plt.close(fig)
        fig,ax=plt.subplots(figsize=(9,5),layout='constrained')
        for i,f in enumerate(importance.feature):
            v=local[f].to_numpy(); lo,hi=v.min(),v.max()
            color=(v-lo)/(hi-lo) if hi>lo else np.zeros_like(v)+.5
            ax.scatter(100*local['shap_'+f],np.full(len(local),i)+np.linspace(-.14,.14,len(local)),c=color,cmap='coolwarm',vmin=0,vmax=1,s=18)
        ax.set_yticks(range(len(FEATURES)),importance.feature);ax.invert_yaxis()
        ax.axvline(0,color='gray',lw=1)
        ax.set(xlabel='SHAP (volatility percentage points)',title='Signed attributions (blue=low feature value, red=high)')
        fig.savefig(out/'02_signed_attributions.png',dpi=150);plt.close(fig)
        fig,ax=plt.subplots(figsize=(10,5),layout='constrained')
        running=100*example.base_volatility
        for i,f in enumerate(ordered):
            delta=100*example['shap_'+f]
            ax.bar(i,abs(delta),bottom=min(running,running+delta),color='tab:red' if delta>0 else 'tab:blue')
            ax.text(i,max(running,running+delta)+.15,f'{delta:+.2f}',ha='center',fontsize=8)
            running+=delta
        ax.axhline(100*example.base_volatility,ls=':',label='Background mean')
        ax.axhline(100*example.prediction,ls='--',label='Forecast')
        ax.set_xticks(range(len(ordered)),ordered,rotation=30,ha='right')
        ax.set(ylabel='Annualized volatility (%)',title=f'Local waterfall: {example.symbol} | {example.origin.date()}')
        ax.legend()
        fig.savefig(out/'03_local_waterfall.png',dpi=150);plt.close(fig)
        f=importance.iloc[0].feature
        fig,ax=plt.subplots(figsize=(8,5),layout='constrained')
        ax.scatter(100*local[f],100*local['shap_'+f]);ax.axhline(0,color='gray')
        ax.set(xlabel=f'{f} (%)',ylabel='SHAP (percentage points)',title='Dependence of highest mean absolute attribution')
        fig.savefig(out/'04_dependence.png',dpi=150);plt.close(fig)
        summary['figures']=['01_global_importance.png','02_signed_attributions.png','03_local_waterfall.png','04_dependence.png']
    (out/'summary.json').write_text(json.dumps(summary,indent=2,allow_nan=False),encoding='utf-8')
    print(f"ML06 | selected on validation: {summary['selected_on_validation']} | {summary['explained_rows']} explained held-out rows | {summary['background_rows']} training background rows")
    print(f"SHAP independent cross-check: {summary['shap_library_verified']} | max additivity residual={summary['max_additivity_error']:.3g}")
    for r in importance.itertuples(): print(f"{r.feature:16} mean |SHAP|={r.mean_abs_shap*100:.3f} pp")
    print(f"Example {example.symbol} {example.origin.date()}: background={example.base_volatility*100:.2f}% forecast={example.prediction*100:.2f}% observed={example.target*100:.2f}%")
    print('HISTORICAL EXPLANATIONS ONLY |',out)
    return summary

def run(dataset,root=ROOT,background_dates=8,explain_dates=5,figures=True):
    root=Path(root);prices,meta=load_snapshot(dataset,root);grid,audit=audit_snapshot(prices,meta)
    if audit['unexpected_observed_dates']: raise ValueError('Unexpected calendar dates.')
    base=root/'outputs'/'ml06'/dataset;base.mkdir(parents=True,exist_ok=True)
    out=Path(tempfile.mkdtemp(prefix='explain-',dir=base))
    return report(grid,out,{'dataset':dataset,'snapshot_price_sha256':meta['prices_sha256'],'calendar_audit':audit},background_dates,explain_dates,figures),out

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',choices=['kaggle','synthetic'],required=True)
    p.add_argument('--background-dates',type=int,default=8)
    p.add_argument('--explain-dates',type=int,default=5)
    p.add_argument('--no-figures',action='store_true')
    a=p.parse_args();run(a.dataset,background_dates=a.background_dates,explain_dates=a.explain_dates,figures=not a.no_figures)
