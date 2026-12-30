"""ML05: predict future 21-session annualized realized volatility, not prices."""
import numpy as np
import pandas as pd
from sklearn.linear_model import Ridge
from sklearn.ensemble import RandomForestRegressor, HistGradientBoostingRegressor
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler

HORIZON=21
FEATURES=['rv5','rv21','rv63','momentum5','momentum21','momentum63','downside21','market_rv21']
METHODS=['persistence21','persistence63','ridge','random_forest','gradient_boosting']

def make_panel(grid):
    """Input is full expected-session return grid, including missing rows.
    Origin t uses returns through t; target uses t+1 through t+21.
    Origins are spaced 21 sessions apart, avoiding overlapping targets.
    """
    if not isinstance(grid.index,pd.DatetimeIndex) or not grid.index.is_unique or not grid.index.is_monotonic_increasing:
        raise ValueError('Expected unique chronological session grid.')
    if grid.columns.has_duplicates or len(grid.columns)<2:
        raise ValueError('Expected distinct assets.')
    x=grid.astype(float)
    a=x.to_numpy()
    if np.isinf(a).any() or np.any(a<=-1):
        raise ValueError('Invalid simple returns.')
    rv=lambda n: np.sqrt(x.pow(2).rolling(n,min_periods=n).mean()*252)
    log=np.log1p(x)
    market=x.mean(axis=1,skipna=False)
    marketrv=np.sqrt(market.pow(2).rolling(21,min_periods=21).mean()*252)
    feature={f'rv{n}':rv(n) for n in (5,21,63)}
    feature.update({f'momentum{n}':np.expm1(log.rolling(n,min_periods=n).sum()) for n in (5,21,63)})
    feature['downside21']=np.sqrt(x.clip(upper=0).pow(2).rolling(21,min_periods=21).mean()*252)
    target=np.sqrt(x.pow(2).rolling(HORIZON,min_periods=HORIZON).mean().shift(-HORIZON)*252)
    rows=[]
    for i in range(63,len(x)-HORIZON,HORIZON):
        # Reject a whole origin when any asset's required inputs/target is missing.
        values=np.column_stack([feature[k].iloc[i].to_numpy() if k!='market_rv21'
                                else np.repeat(marketrv.iloc[i],len(x.columns)) for k in FEATURES])
        y=target.iloc[i].to_numpy()
        if not np.isfinite(values).all() or not np.isfinite(y).all(): continue
        for j,s in enumerate(x.columns):
            rows.append({'origin':x.index[i],'target_end':x.index[i+HORIZON],
                         'symbol':s,**dict(zip(FEATURES,values[j])), 'target':y[j]})
    if not rows: raise ValueError('No complete forecast windows.')
    return pd.DataFrame(rows)

def chronological_split(panel):
    dates=pd.DatetimeIndex(panel.origin.unique()).sort_values()
    if len(dates)<30: raise ValueError('Need at least 30 complete forecast origins.')
    i,j=int(len(dates)*.6),int(len(dates)*.8)
    v,t=dates[i],dates[j]
    train=panel[(panel.origin<v)&(panel.target_end<v)].copy()
    validation=panel[(panel.origin>=v)&(panel.origin<t)&(panel.target_end<t)].copy()
    test=panel[panel.origin>=t].copy()
    # Deliberately conservative: no label ending on the next split's first origin.
    if min(len(train),len(validation),len(test))==0: raise ValueError('Empty chronological split.')
    return train,validation,test

def models():
    return {
      'ridge':make_pipeline(StandardScaler(),Ridge(alpha=10.0)),
      'random_forest':RandomForestRegressor(n_estimators=150,max_depth=5,min_samples_leaf=8,random_state=42,n_jobs=1),
      'gradient_boosting':HistGradientBoostingRegressor(max_iter=100,max_leaf_nodes=7,min_samples_leaf=12,l2_regularization=1.,random_state=42,early_stopping=False)
    }

def fit_predict(train,evaluation):
    x=train[FEATURES]; y=np.log(np.maximum(train.target.to_numpy(),1e-8))
    preds={'persistence21':evaluation.rv21.to_numpy(),'persistence63':evaluation.rv63.to_numpy()}
    for name,model in models().items():
        model.fit(x,y)
        preds[name]=np.exp(model.predict(evaluation[FEATURES]))
    if any(not np.isfinite(p).all() or (p<0).any() for p in preds.values()):
        raise ValueError('Invalid forecast.')
    return preds

def score(y,p):
    e=np.asarray(p)-np.asarray(y)
    return {'mae':float(np.mean(np.abs(e))), 'rmse':float(np.sqrt(np.mean(e**2))),
            'bias':float(np.mean(e))}

def evaluate(panel):
    train,val,test=chronological_split(panel)
    vp=fit_predict(train,val)
    validation_scores={k:score(val.target,p) for k,p in vp.items()}
    winner=min(METHODS,key=lambda k:validation_scores[k]['mae'])
    # Lock model selection before seeing test results. Refit using matured labels only.
    final_train=panel[(panel.origin<test.origin.min())&(panel.target_end<test.origin.min())].copy()
    tp=fit_predict(final_train,test)
    test_scores={k:score(test.target,p) for k,p in tp.items()}
    out=[]
    for split,frame,preds in [('validation',val,vp),('test',test,tp)]:
        for k,p in preds.items():
            part=frame[['origin','target_end','symbol','target']].copy()
            part['prediction']=p;part['model']=k;part['split']=split
            out.append(part)
    def details(f):
        return {'rows':len(f),'origins':int(f.origin.nunique()),
                'first_origin':str(f.origin.min().date()),'last_origin':str(f.origin.max().date()),
                'last_target_end':str(f.target_end.max().date())}
    return {'selected_on_validation':winner,'validation':validation_scores,'test':test_scores,
            'splits':{k:details(f) for k,f in [('train',train),('validation',val),('final_train',final_train),('test',test)]},
            'test_selected_beats_persistence21':test_scores[winner]['mae']<test_scores['persistence21']['mae']},pd.concat(out,ignore_index=True)
