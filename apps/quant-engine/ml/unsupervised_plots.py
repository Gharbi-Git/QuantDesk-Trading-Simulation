"""ML04 visualizations; generated from the estimation window, never predictions."""
from pathlib import Path
import numpy as np
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from scipy.cluster.hierarchy import dendrogram

def plot_analysis(result,names,out):
    out=Path(out);out.mkdir(parents=True,exist_ok=True)
    pc=result['pca'];g=result['clusters'];rows=result['strategies'];files=[]
    def save(fig,name):
        fig.suptitle('QuantDesk ML04 | Historical estimation only',fontsize=10)
        fig.tight_layout(rect=[0,0,1,.95]);fig.savefig(out/name,dpi=145,bbox_inches='tight')
        plt.close(fig);files.append(name)
    ix=np.arange(1,len(names)+1)
    fig,ax=plt.subplots(figsize=(8,4));ax.bar(ix,pc['ratios']*100,label='Individual')
    ax.plot(ix,pc['cumulative']*100,'o-',label='Cumulative');ax.axhline(90,linestyle='--',label='90% threshold')
    ax.set(xlabel='Principal component',ylabel='Explained variance (%)',xticks=ix);ax.legend();save(fig,'01_scree.png')
    fig,ax=plt.subplots(figsize=(9,5));im=ax.imshow(pc['loadings'],vmin=-1,vmax=1,cmap='coolwarm')
    ax.set(xticks=ix-1,xticklabels=[f'PC{i}' for i in ix],yticks=ix-1,yticklabels=names,title='Asset–component correlations')
    for i in range(len(names)):
        for j in range(len(names)): ax.text(j,i,f"{pc['loadings'][i,j]:.2f}",ha='center',va='center',fontsize=8)
    fig.colorbar(im,ax=ax);save(fig,'02_pca_loadings.png')
    fig,ax=plt.subplots(figsize=(8,5));load=pc['loadings']
    for i,n in enumerate(names):
        ax.scatter(load[i,0],load[i,1],c=[f'C{(g["kmeans"][i]-1)%10}'])
        ax.annotate(n,(load[i,0],load[i,1]),xytext=(4,4),textcoords='offset points')
    ax.axhline(0,color='gray',lw=.6);ax.axvline(0,color='gray',lw=.6)
    ax.set(xlabel='PC1 loading',ylabel='PC2 loading',title='Asset loadings colored by K-means (fit uses all return dimensions)');save(fig,'03_asset_projection.png')
    fig,ax=plt.subplots(figsize=(9,4));dendrogram(g['tree'],labels=names,ax=ax)
    ax.set(ylabel='Correlation distance',title='Hierarchical clustering');save(fig,'04_dendrogram.png')
    fig,ax=plt.subplots(figsize=(7,6));order=g['order'];labels=[names[i] for i in order]
    im=ax.imshow(result['corr'][np.ix_(order,order)],vmin=-1,vmax=1,cmap='coolwarm')
    ax.set(xticks=range(len(names)),xticklabels=labels,yticks=range(len(names)),yticklabels=labels,title='Correlation matrix in hierarchical order')
    fig.colorbar(im,ax=ax);save(fig,'05_clustered_correlation.png')
    fig,ax=plt.subplots(figsize=(8,4));sweep=g['k_sweep'];valid=[r for r in sweep if r['silhouette'] is not None]
    ax.plot([r['k'] for r in valid],[r['silhouette'] for r in valid],'o-')
    ax.set(xlabel='Number of K-means clusters',ylabel='Silhouette coefficient',title='Descriptive cluster diagnostic (not predictive validation)');save(fig,'06_silhouette.png')
    fig,ax=plt.subplots(figsize=(10,5));bottom=np.zeros(len(rows));xs=np.arange(len(rows))
    for j,n in enumerate(names):
        v=np.array([r['weights'][j] for r in rows])*100;ax.bar(xs,v,bottom=bottom,label=n);bottom+=v
    ax.set(xticks=xs,xticklabels=[r['strategy'].replace('_','\n') for r in rows],ylabel='Capital weight (%)');ax.legend(ncol=4);save(fig,'07_allocations.png')
    fig,ax=plt.subplots(figsize=(9,5))
    for i,r in enumerate(rows):
        x=r['annual_volatility']*100;y=r['annual_mean']*100
        ax.scatter(x,y,label=r['strategy'],marker='x' if not r['within_cap'] else 'o',s=65)
    ax.set(xlabel='Annualized volatility (%)',ylabel='Annualized arithmetic mean (%)',title='Same-window portfolio comparison; x = violates selected cap');ax.legend(fontsize=8);save(fig,'08_risk_return.png')
    fig,ax=plt.subplots(figsize=(10,5));bottom=np.zeros(len(rows))
    for j in range(len(names)):
        v=np.array([0 if r['factor_risk_shares'] is None else r['factor_risk_shares'][j] for r in rows])*100
        ax.bar(xs,v,bottom=bottom,label=f'PC{j+1}');bottom+=v
    ax.set(xticks=xs,xticklabels=[r['strategy'].replace('_','\n') for r in rows],ylabel='Variance contribution (%)',title='Portfolio variance attributed to standardized PCA factors');ax.legend(ncol=4);save(fig,'09_factor_risk.png')
    return files
