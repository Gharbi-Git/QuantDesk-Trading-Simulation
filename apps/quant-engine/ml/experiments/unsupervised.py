"""Fit ML04 unsupervised methods on a cutoff-safe audited estimation window."""
import argparse
import hashlib
import json
import tempfile
from pathlib import Path
import numpy as np
import pandas as pd
import sklearn
from ml.prepare_data import ROOT
from ml.data_quality import load_snapshot
from ml.recommendation import training_window
from ml.unsupervised import analyze

def export(daily,window,meta,out,k=3,cap=.4,rf=.03,seed=42,method='single',figures=True):
    names=list(daily.columns)
    a=analyze(daily,k,cap,rf,seed,method)
    pc=a['pca'];g=a['clusters'];rows=a['strategies'];out=Path(out)
    out.mkdir(parents=True,exist_ok=True)
    pcs=[f'PC{i+1}' for i in range(len(names))]
    pd.DataFrame({'component':pcs,'eigenvalue':pc['eigenvalues'],'explained_ratio':pc['ratios'],'cumulative_ratio':pc['cumulative']}).to_csv(out/'pca_variance.csv',index=False)
    for key in ('vectors','loadings'):
        pd.DataFrame(pc[key],index=names,columns=pcs).to_csv(out/f'pca_{key}.csv',index_label='symbol')
    pd.DataFrame(pc['scores'],index=daily.index,columns=pcs).to_csv(out/'pca_scores.csv',index_label='date')
    pd.DataFrame({'symbol':names,'kmeans':g['kmeans'],'hierarchical':g['hierarchical']}).to_csv(out/'clusters.csv',index=False)
    pd.DataFrame(g['k_sweep']).to_csv(out/'cluster_diagnostics.csv',index=False)
    pd.DataFrame(g['tree'],columns=['left_id','right_id','distance','count']).to_csv(out/'linkage.csv',index=False)
    for key,matrix in [('correlation_distance',g['distance']),('covariance',a['cov']),('correlation',a['corr'])]:
        pd.DataFrame(matrix,index=names,columns=names).to_csv(out/f'{key}.csv',index_label='symbol')
    pd.DataFrame([{k:v for k,v in r.items() if k not in ('weights','risk_shares','factor_risk_shares')} for r in rows]).to_csv(out/'strategy_comparison.csv',index=False)
    for key,cols in [('weights',names),('risk_shares',names),('factor_risk_shares',pcs)]:
        pd.DataFrame([r[key] if r[key] is not None else [None]*len(cols) for r in rows],index=[r['strategy'] for r in rows],columns=cols).to_csv(out/f'{key}.csv',index_label='strategy')
    trace=[{**x,'left':[names[i] for i in x['left']],'right':[names[i] for i in x['right']]} for x in a['hrp_trace']]
    s={'kind':meta['kind'],'source':meta.get('source'),'snapshot_price_sha256':meta.get('prices_sha256'),
       'estimation_returns_sha256':hashlib.sha256(daily.to_csv(float_format='%.17g').encode()).hexdigest(),
       'window':window,'symbols':names,'parameters':{'k':k,'cap':cap,'risk_free':rf,'seed':seed,'linkage':method,'sklearn_version':sklearn.__version__},
       'pca':{'explained_ratio':pc['ratios'].tolist(),'components_90':pc['components_90'],'sklearn_verified':True},
       'clusters':{'kmeans':dict(zip(names,g['kmeans'].tolist())),'hierarchical':dict(zip(names,g['hierarchical'].tolist())),
                   'leaf_order':[names[i] for i in g['order']], 'k_sweep':g['k_sweep'],'hierarchical_silhouette':g['hierarchical_silhouette']},
       'strategies':rows,'unavailable':a['unavailable'],'hrp_trace':trace,
       'warnings':[*meta.get('warnings',[]),'In-sample estimates only; no predictive or out-of-sample claim.',
                   'PCA axes are statistical directions, not identified causal factors; ties and signs may vary.',
                   'K-means uses full standardized return histories; clusters are descriptive, not economic labels.',
                   'Standard HRP ignores the cap; capped projection changes standard HRP and is not risk-optimal.',
                   'Cluster estimates and PCA use the same selected window; no future price observations enter the fit.',
                   'Retrospective price adjustment and fixed universe are not point-in-time verified. No trades or costs.']}
    if figures:
        from ml.unsupervised_plots import plot_analysis
        s['figures']=plot_analysis(a,names,out/'figures')
    else: s['figures']=[]
    (out/'summary.json').write_text(json.dumps(s,indent=2,allow_nan=False),encoding='utf-8')
    print(f'ML04 | {len(daily)} audited returns | {len(names)} assets | as of {window["as_of_requested"]}')
    print('PCA explained variance: '+', '.join(f'{n}={v:.2%}' for n,v in zip(pcs,pc['ratios'])))
    print(f'Components for 90%: {pc["components_90"]} | NumPy vs sklearn verified')
    for name in ('kmeans','hierarchical'):
        print(name+': '+', '.join(f'{symbol}={label}' for symbol,label in s['clusters'][name].items()))
    for r in rows:
        sharpe='undefined' if r['sharpe'] is None else f'{r["sharpe"]:.4f}'
        print(f'{r["strategy"]:23} mean={r["annual_mean"]:7.2%} vol={r["annual_volatility"]:7.2%} Sharpe={sharpe} cap={"OK" if r["within_cap"] else "EXCEEDED"}')
        print('  '+', '.join(f'{n}={w:.2%}' for n,w in zip(names,r['weights'])))
    for name,reason in a['unavailable'].items():print(f'{name} UNAVAILABLE: {reason}')
    print(f'IN-SAMPLE ONLY | {len(s["figures"])} figures | {out}')
    return s,out

def run(dataset,k=3,cap=.4,rf=.03,seed=42,method='single',as_of=None,lookback=0,symbols=None,root=ROOT,figures=True):
    root=Path(root)
    prices,meta=load_snapshot(dataset,root)
    daily,window=training_window(prices,meta,as_of,lookback,symbols)
    if not 2<=k<daily.shape[1]: raise ValueError('ML04 requires at least 3 assets and 2 <= k < asset count.')
    base=root/'outputs'/'ml04'/dataset;base.mkdir(parents=True,exist_ok=True)
    out=Path(tempfile.mkdtemp(prefix=window['last_observed_close']+'-',dir=base))
    return export(daily,window,meta,out,k,cap,rf,seed,method,figures)

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset',choices=['kaggle','synthetic'],required=True)
    p.add_argument('--clusters',type=int,default=3)
    p.add_argument('--cap',type=float,default=.4)
    p.add_argument('--risk-free',type=float,default=.03)
    p.add_argument('--seed',type=int,default=42)
    p.add_argument('--linkage',choices=['single','average','complete'],default='single')
    p.add_argument('--as-of');p.add_argument('--lookback',type=int,default=0)
    p.add_argument('--symbols');p.add_argument('--no-figures',action='store_true')
    a=p.parse_args()
    run(a.dataset,a.clusters,a.cap,a.risk_free,a.seed,a.linkage,a.as_of,a.lookback,
        None if a.symbols is None else a.symbols.split(','),figures=not a.no_figures)
if __name__=='__main__':main()
