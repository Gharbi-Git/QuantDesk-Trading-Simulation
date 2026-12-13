"""ML02 static research figures. Every plot is explicitly in-sample."""
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.ticker import PercentFormatter
import numpy as np

def plot_results(rows,weights,risk,front,aversion,caps,symbols,out,label):
    out.mkdir(parents=True,exist_ok=True)
    files=[]
    def make(title,xlabel,ylabel):
        fig,ax=plt.subplots(figsize=(10,6),layout='constrained')
        ax.set(title=title,xlabel=xlabel,ylabel=ylabel)
        ax.grid(alpha=.25)
        return fig,ax
    def save(fig,name):
        fig.suptitle('QuantDesk ML02 | '+label,fontsize=10)
        fig.savefig(out/name,dpi=145)
        plt.close(fig);files.append(name)
    fig,ax=make('Constrained efficient frontier','Annualized volatility','Annualized arithmetic mean')
    ax.plot(front.annual_volatility,front.annual_mean,marker='.',label='Efficient frontier')
    for i,r in enumerate(rows):
        ax.scatter(r['annual_volatility'],r['annual_mean'],s=35,label=r['strategy'].replace('_',' '))
    ax.xaxis.set_major_formatter(PercentFormatter(1));ax.yaxis.set_major_formatter(PercentFormatter(1))
    ax.legend(fontsize=8);save(fig,'01_efficient_frontier.png')
    fig,ax=make('Capital allocations','Strategy','Capital weight')
    weights.plot.bar(stacked=True,ax=ax,rot=20)
    ax.yaxis.set_major_formatter(PercentFormatter(1));ax.legend(ncol=4,fontsize=8)
    save(fig,'02_allocations.png')
    fig,ax=make('Allocation along the efficient frontier','Annualized target return','Capital weight')
    ax.stackplot(front.target.to_numpy(),*[front[s].to_numpy() for s in symbols],labels=symbols)
    ax.xaxis.set_major_formatter(PercentFormatter(1));ax.yaxis.set_major_formatter(PercentFormatter(1))
    ax.legend(ncol=4,fontsize=8);save(fig,'03_frontier_allocations.png')
    fig,ax=make('Risk-aversion sensitivity','Risk aversion λ','Annualized metric')
    ax.plot(aversion.risk_aversion,aversion.annual_mean,marker='o',label='Arithmetic mean')
    ax.plot(aversion.risk_aversion,aversion.annual_volatility,marker='o',label='Volatility')
    ax.set_xscale('symlog',linthresh=.25);ax.yaxis.set_major_formatter(PercentFormatter(1));ax.legend()
    save(fig,'04_risk_aversion.png')
    fig,ax=make('Weight cap sensitivity: global minimum variance','Maximum asset weight','Annualized volatility')
    ax.plot(caps.cap,caps.annual_volatility,marker='o')
    ax.xaxis.set_major_formatter(PercentFormatter(1));ax.yaxis.set_major_formatter(PercentFormatter(1))
    save(fig,'05_cap_sensitivity.png')
    fig,ax=make('Signed risk contributions','Asset','Share of total volatility')
    risk.T.plot.bar(ax=ax,rot=0);ax.axhline(0,linewidth=.7)
    ax.yaxis.set_major_formatter(PercentFormatter(1));ax.legend(fontsize=8)
    save(fig,'06_risk_contributions.png')
    return files
