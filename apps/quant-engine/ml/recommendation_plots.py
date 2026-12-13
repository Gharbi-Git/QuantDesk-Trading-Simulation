"""ML03 static research visualizations."""
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
import numpy as np

def plot_profiles(rows,symbols,out,kind):
    out.mkdir(parents=True,exist_ok=True)
    label='SYNTHETIC / NOT MARKET DATA' if kind=='synthetic' else 'Historical estimates / educational only'
    names=[r['profile'].replace('_',' ').title() for r in rows]
    images=[]
    def save(fig,name):
        fig.text(.5,.015,label,ha='center',fontsize=9,color='dimgray')
        fig.tight_layout(rect=[0,.04,1,1])
        fig.savefig(out/name,dpi=150,bbox_inches='tight')
        plt.close(fig); images.append(name)
    fig,ax=plt.subplots(figsize=(9,5))
    for n,r in zip(names,rows):
        x,y=r['annual_volatility']*100,r['annual_mean']*100
        ax.scatter(x,y,s=65)
        ax.annotate(n,(x,y),xytext=(6,6),textcoords='offset points',fontsize=9)
    ax.margins(x=.20,y=.15); ax.set(xlabel='Annualized volatility (%)',ylabel='Annual arithmetic mean (%)',title='Model portfolio risk–return comparison')
    ax.grid(alpha=.2); save(fig,'01_profile_risk_return.png')
    fig,ax=plt.subplots(figsize=(10,5))
    bottoms=np.zeros(len(rows))
    for s in symbols:
        weights=np.array([r['weights'][s]*100 for r in rows])
        ax.bar(names,weights,bottom=bottoms,label=s); bottoms+=weights
    ax.set(ylabel='Capital weight (%)',title='Model portfolio allocations',ylim=(0,105))
    ax.tick_params(axis='x',rotation=18); ax.legend(ncol=4,loc='upper center',bbox_to_anchor=(.5,-.19))
    save(fig,'02_profile_allocations.png')
    fig,ax=plt.subplots(figsize=(10,5))
    x=np.arange(len(symbols)); width=.8/len(rows)
    for i,r in enumerate(rows):
        v=[np.nan if a['risk_share'] is None else 100*a['risk_share'] for a in r['positions']]
        ax.bar(x+(i-(len(rows)-1)/2)*width,v,width,label=names[i])
    ax.set_xticks(x,symbols); ax.axhline(0,color='gray',linewidth=.8)
    ax.set(ylabel='Signed share of portfolio volatility (%)',title='Risk contributions by educational objective')
    ax.legend(ncol=3,fontsize=8); save(fig,'03_profile_risk_shares.png')
    fig,ax=plt.subplots(figsize=(9,4.8))
    ax.barh(names,[r['effective_holdings'] for r in rows])
    ax.set(xlabel='1 / sum of squared weights',title='Effective number of holdings (capital concentration)',xlim=(0,len(symbols)+.4))
    save(fig,'04_effective_holdings.png')
    if rows[0]['one_way_turnover'] is not None:
        fig,ax=plt.subplots(figsize=(9,4.8))
        ax.barh(names,[r['one_way_turnover']*100 for r in rows])
        ax.set(xlabel='One-way allocation change (%)',title='Hypothetical turnover from current weights',xlim=(0,100))
        save(fig,'05_hypothetical_turnover.png')
    return images
