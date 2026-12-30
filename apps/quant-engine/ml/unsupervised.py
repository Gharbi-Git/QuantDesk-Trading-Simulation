"""ML04: correlation PCA, asset clustering and HRP. Decimal returns, no forecasts."""
import numpy as np
from scipy.cluster.hierarchy import linkage, leaves_list, cut_tree
from scipy.spatial.distance import squareform
from sklearn.cluster import KMeans
from sklearn.decomposition import PCA
from sklearn.metrics import silhouette_score
from threadpoolctl import threadpool_limits
from ml.financial_math import moments, portfolio_statistics
from ml.optimization import PortfolioProblem

def standardized(returns):
    x=np.asarray(returns,float)
    mu,cov,corr=moments(x)
    if len(x)<x.shape[1] or np.any(np.diag(cov)<=1e-20):
        raise ValueError('PCA requires nonconstant assets and at least as many observations as assets.')
    z=(x-x.mean(axis=0))/x.std(axis=0,ddof=1)
    return z,mu,cov,corr

def correlation_pca(z):
    """Sample correlation eigenvectors; signs fixed for display, tied axes not unique."""
    z=np.asarray(z,float)
    if z.ndim!=2 or z.shape[0]<z.shape[1] or z.shape[1]<2 or not np.isfinite(z).all():
        raise ValueError('Invalid standardized sample.')
    if not np.allclose(z.mean(axis=0),0,atol=1e-9) or not np.allclose(z.std(axis=0,ddof=1),1):
        raise ValueError('Expected centered, unit sample-variance columns.')
    c=z.T@z/(len(z)-1)
    values,vec=np.linalg.eigh(c)
    values=np.maximum(values[::-1],0)
    vec=vec[:,::-1].copy()
    for j in range(len(values)):
        if vec[np.argmax(abs(vec[:,j])),j]<0: vec[:,j]*=-1
    with threadpool_limits(limits=1):
        ref=PCA(svd_solver='full').fit(z)
    # Compare spectra and full reconstructed correlation, invariant to signs/tied rotations.
    np.testing.assert_allclose(values,ref.explained_variance_,atol=1e-9,rtol=1e-8)
    np.testing.assert_allclose((ref.components_.T*ref.explained_variance_)@ref.components_,c,atol=1e-9)
    np.testing.assert_allclose((vec*values)@vec.T,c,atol=1e-9)
    ratios=values/values.sum()
    return {'eigenvalues':values,'vectors':vec,'scores':z@vec,
            'loadings':vec*np.sqrt(values),'ratios':ratios,
            'cumulative':np.cumsum(ratios),'components_90':min(len(values),int(np.searchsorted(np.cumsum(ratios),.9)+1)),
            'sklearn_verified':True}

def correlation_distance(corr):
    c=np.asarray(corr,float)
    if c.ndim!=2 or c.shape[0]!=c.shape[1] or len(c)<2 or not np.isfinite(c).all() or not np.allclose(c,c.T,atol=1e-10) or not np.allclose(np.diag(c),1) or np.max(abs(c))>1+1e-10 or np.linalg.eigvalsh(c).min()<-1e-9:
        raise ValueError('Invalid correlation matrix.')
    d=np.sqrt(np.clip((1-c)/2,0,1))
    d=(d+d.T)/2
    np.fill_diagonal(d,0)
    return d

def canonical_labels(labels):
    labels=np.asarray(labels)
    order=sorted(np.unique(labels),key=lambda k: np.flatnonzero(labels==k)[0])
    return np.array([order.index(k)+1 for k in labels],int)

def cluster_assets(z,corr,k=3,seed=42,method='single'):
    """Assets are samples, standardized return histories are features.
    Euclidean distance between rows equals financial correlation distance.
    """
    n=z.shape[1]
    if not isinstance(k,int) or not 2<=k<n or method not in ('single','average','complete'):
        raise ValueError('Require 2 <= clusters < asset count; valid linkage method.')
    d=correlation_distance(corr)
    features=z.T/(2*np.sqrt(len(z)-1))
    tree=linkage(squareform(d),method=method,optimal_ordering=False)
    hierarchy=canonical_labels(cut_tree(tree,n_clusters=k).ravel())
    candidates=[]
    labels=None
    with threadpool_limits(limits=1):
        for count in range(2,n):
            model=KMeans(n_clusters=count,n_init=20,random_state=seed).fit(features)
            groups=canonical_labels(model.labels_)
            actual=len(np.unique(groups))
            score=float(silhouette_score(features,groups)) if 1<actual<n else None
            candidates.append({'k':count,'actual_clusters':actual,'inertia':float(model.inertia_),'silhouette':score})
            if count==k:
                if actual!=k: raise ValueError('Requested K-means groups collapse; too few distinct return histories.')
                labels=groups
    return {'distance':d,'tree':tree,'order':leaves_list(tree),'hierarchical':hierarchy,
            'kmeans':labels,'k_sweep':candidates,'features':features,
            'hierarchical_silhouette':float(silhouette_score(d,hierarchy,metric='precomputed'))}

def hrp_weights(cov,order):
    """Standard HRP: quasi-diagonal leaf order then recursive midpoint bisection.
    Cluster variance uses inverse-variance weights within each cluster.
    """
    c=np.asarray(cov,float); order=list(order); n=len(c)
    if c.shape!=(n,n) or n<2 or sorted(order)!=list(range(n)) or not np.isfinite(c).all() or not np.allclose(c,c.T) or np.linalg.eigvalsh(c).min()<-1e-10 or np.any(np.diag(c)<=1e-20):
        raise ValueError('Invalid covariance or leaf order.')
    w=np.ones(n); trace=[]
    def variance(indices):
        block=c[np.ix_(indices,indices)]
        iv=1/np.diag(block); iv/=iv.sum()
        return max(0.,float(iv@block@iv))
    def split(indices):
        if len(indices)==1: return
        m=len(indices)//2
        a,b=indices[:m],indices[m:]
        va,vb=variance(a),variance(b)
        alpha=vb/(va+vb) if va+vb>1e-20 else .5
        w[a]*=alpha;w[b]*=1-alpha
        trace.append({'left':list(map(int,a)),'right':list(map(int,b)),
                      'left_variance':va,'right_variance':vb,'left_fraction':float(alpha)})
        split(a);split(b)
    split(order)
    if not np.isclose(w.sum(),1,atol=1e-10) or (w<0).any(): raise RuntimeError('HRP weights invalid.')
    return w,trace

def capped_projection(weights,cap):
    """Euclidean projection onto capped simplex; not standard HRP."""
    w=np.asarray(weights,float)
    if w.ndim!=1 or len(w)<2 or not np.isfinite(w).all() or (w<0).any() or not np.isclose(w.sum(),1) or not np.isfinite(cap) or not 0<cap<=1 or len(w)*cap<1-1e-12:
        raise ValueError('Invalid weights or infeasible cap.')
    if w.max()<=cap: return w.copy()
    if abs(len(w)*cap-1)<1e-12: return np.full(len(w),1/len(w))
    lo,hi=w.min()-cap,w.max()
    for _ in range(100):
        mid=(lo+hi)/2
        if np.clip(w-mid,0,cap).sum()>1: lo=mid
        else: hi=mid
    result=np.clip(w-(lo+hi)/2,0,cap)
    if not np.isclose(result.sum(),1,atol=1e-12,rtol=0): raise RuntimeError('Projection failed.')
    return result

def factor_risk(weights,cov,pca):
    # Return risk in standardized eigenbasis: exposure is D*w, D = annual vol.
    exposure=pca['vectors'].T@(np.sqrt(np.diag(cov))*weights)
    contributions=pca['eigenvalues']*exposure**2
    variance=float(weights@cov@weights)
    np.testing.assert_allclose(contributions.sum(),variance,atol=1e-10,rtol=1e-8)
    return contributions/variance if variance>1e-15 else None

def analyze(returns,k=3,cap=.4,rf=.03,seed=42,method='single'):
    z,mu,cov,corr=standardized(returns)
    problem=PortfolioProblem(mu,cov,cap,rf)
    pc=correlation_pca(z)
    groups=cluster_assets(z,corr,k,seed,method)
    raw,trace=hrp_weights(cov,groups['order'])
    candidates={'equal_weight':problem.equal_weight().weights,
                'minimum_variance':problem.minimum_variance().weights,
                'balanced':problem.mean_variance(10).weights,
                'hrp_standard':raw,'hrp_capped_projection':capped_projection(raw,cap)}
    unavailable={}
    try: candidates['maximum_sharpe']=problem.maximum_sharpe().weights
    except ValueError as e: unavailable['maximum_sharpe']=str(e)
    rows=[]
    for name,w in candidates.items():
        s=portfolio_statistics(w,mu,cov,rf)
        factors=factor_risk(w,cov,pc)
        rows.append({'strategy':name,'annual_mean':s['annual_arithmetic_mean'],
                     'annual_volatility':s['annual_volatility'],'sharpe':s['illustrative_sharpe'],
                     'effective_holdings':float(1/(w@w)),'within_cap':bool(w.max()<=cap+1e-8),
                     'weights':w.tolist(),'risk_shares':None if s['risk_share'] is None else s['risk_share'].tolist(),
                     'factor_risk_shares':None if factors is None else factors.tolist()})
    return {'pca':pc,'clusters':groups,'hrp_trace':trace,'strategies':rows,
            'unavailable':unavailable,'mu':mu,'cov':cov,'corr':corr}
