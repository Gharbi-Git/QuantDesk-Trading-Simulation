"""ML06: exact empirical interventional Shapley attribution of ML05 forecasts.
Explain exp(model.predict(X)), not log volatility. No test labels enter fitting
or the reference background. Fixed background is sampled by complete origins.
"""
from math import factorial
import numpy as np
import pandas as pd
from ml.forecasting import FEATURES, METHODS, chronological_split, fit_predict, models, score

def sample_origins(frame, count):
    if not isinstance(count,int) or count<1: raise ValueError("Positive date count required.")
    dates=pd.DatetimeIndex(frame.origin.unique()).sort_values()
    if not len(dates): raise ValueError("Empty reference frame.")
    chosen=dates[np.linspace(0,len(dates)-1,min(count,len(dates)),dtype=int)]
    return frame[frame.origin.isin(chosen)].sort_values(['origin','symbol']).reset_index(drop=True)

def selected_predictor(panel):
    train,val,test=chronological_split(panel)
    forecasts=fit_predict(train,val)
    scores={k:score(val.target,p) for k,p in forecasts.items()}
    winner=min(METHODS,key=lambda k:scores[k]['mae'])
    final=panel[(panel.origin<test.origin.min())&(panel.target_end<test.origin.min())].copy()
    if winner in ('persistence21','persistence63'):
        col='rv21' if winner=='persistence21' else 'rv63'
        def predict(a): return np.asarray(a,dtype=float)[:,FEATURES.index(col)]
    else:
        model=models()[winner]
        model.fit(final[FEATURES],np.log(np.maximum(final.target.to_numpy(),1e-8)))
        def predict(a):
            return np.exp(model.predict(pd.DataFrame(np.asarray(a,dtype=float),columns=FEATURES)))
    return winner,predict,final,test,scores

def exact_values(predict, background, observations):
    """v(S)=mean_b f(x_S,b_not_S), exact finite-background Shapley game."""
    b=np.asarray(background,dtype=float); x=np.asarray(observations,dtype=float)
    if b.ndim!=2 or x.ndim!=2 or b.shape[1]!=x.shape[1] or not len(b) or not len(x):
        raise ValueError("Invalid feature matrix.")
    m=b.shape[1]
    if not 1<=m<=10 or not np.isfinite(b).all() or not np.isfinite(x).all():
        raise ValueError("Exact enumeration supports 1–10 finite features.")
    masks=((np.arange(1<<m)[:,None]>>np.arange(m))&1).astype(bool)
    size=masks.sum(axis=1)
    weights=np.array([factorial(k)*factorial(m-k-1)/factorial(m) for k in range(m)])
    base=float(np.mean(predict(b)))
    output=np.asarray(predict(x),dtype=float).reshape(-1)
    phi=np.empty_like(x)
    for i,row in enumerate(x):
        mixed=np.where(masks[:,None,:],row[None,None,:],b[None,:,:])
        v=np.asarray(predict(mixed.reshape(-1,m)),dtype=float).reshape(len(masks),len(b)).mean(axis=1)
        for j in range(m):
            absent=np.flatnonzero(~masks[:,j])
            phi[i,j]=np.dot(weights[size[absent]],v[absent|(1<<j)]-v[absent])
    if not np.isfinite(phi).all() or not np.isfinite(output).all() or not np.isfinite(base):
        raise ValueError("Nonfinite model explanation.")
    np.testing.assert_allclose(base+phi.sum(axis=1),output,rtol=1e-8,atol=1e-10)
    return base,phi,output

def verify_shap(predict,background,observation,base,phi):
    """Independent cross-check using the public SHAP ExactExplainer."""
    import shap
    bg=np.asarray(background,dtype=float)
    masker=shap.maskers.Independent(bg,max_samples=len(bg))
    explainer=shap.Explainer(predict,masker,algorithm='exact')
    e=explainer(np.asarray(observation,dtype=float).reshape(1,-1),max_evals=2**bg.shape[1])
    np.testing.assert_allclose(np.asarray(e.base_values).reshape(-1),[base],atol=1e-8,rtol=1e-7)
    np.testing.assert_allclose(np.asarray(e.values)[0],phi,atol=1e-8,rtol=1e-7)
    return shap.__version__

def explain_panel(panel, background_dates=8, explain_dates=5, verify=True):
    winner,predict,final,test,scores=selected_predictor(panel)
    bg=sample_origins(final,background_dates)
    rows=sample_origins(test,explain_dates)
    b=bg[FEATURES].to_numpy(); x=rows[FEATURES].to_numpy()
    base,phi,pred=exact_values(predict,b,x)
    if (pred<0).any() or base<0: raise ValueError("Invalid volatility output.")
    version=verify_shap(predict,b,x[0],base,phi[0]) if verify else None
    local=rows[['origin','target_end','symbol',*FEATURES,'target']].copy()
    local['base_volatility']=base;local['prediction']=pred
    for j,f in enumerate(FEATURES): local['shap_'+f]=phi[:,j]
    local['reconstruction_error']=base+phi.sum(axis=1)-pred
    importance=pd.DataFrame({'feature':FEATURES,'mean_abs_shap':np.abs(phi).mean(axis=0),
                             'mean_signed_shap':phi.mean(axis=0)}).sort_values('mean_abs_shap',ascending=False)
    summary={'selected_on_validation':winner,'validation':scores,'output_space':'annualized volatility (decimal; multiply by 100 for percentage points)',
             'background_policy':'Complete evenly spaced origins from matured pre-test training rows only',
             'background_dates':int(bg.origin.nunique()),'background_rows':len(bg),
             'background_last_target_end':str(bg.target_end.max().date()),
             'first_test_origin':str(test.origin.min().date()),'explained_dates':int(rows.origin.nunique()),
             'explained_rows':len(rows),'all_test_rows':len(test),'baseline_prediction':base,
             'max_additivity_error':float(np.max(np.abs(local.reconstruction_error))),
             'shap_library_verified':verify,'shap_version':version,
             'warnings':['Exact only for the finite empirical background and specified interventional game.',
                         'Correlated features may yield unrealistic masked combinations; no causal interpretation.',
                         'Explained sample is selected by dates, not errors or predictions; not all test rows.',
                         'Held-out historical explanations, not live forecasts or portfolio advice.']}
    return summary,local,importance,bg
