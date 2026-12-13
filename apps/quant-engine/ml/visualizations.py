"""Offline ML01 figures; every line is derived from the selected snapshot."""
from pathlib import Path
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
import matplotlib.dates as mdates
import numpy as np
import pandas as pd
from ml.financial_math import drawdown


def create_figures(prices, daily_grid, stats, cov, corr, weights, risk_shares, wealth, folder, label):
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    daily = daily_grid.dropna(how='any')
    names = list(prices.columns)
    files = []
    def save(fig, name):
        fig.suptitle(label + ' | educational, in-sample', fontsize=9, color='dimgray')
        fig.tight_layout(rect=(0,0,1,.96))
        path = folder / (name+'.png')
        fig.savefig(path, dpi=150, bbox_inches='tight')
        plt.close(fig)
        files.append(path.name)
    def time_axis(ax):
        locator = mdates.AutoDateLocator(minticks=4, maxticks=9)
        ax.xaxis.set_major_locator(locator)
        ax.xaxis.set_major_formatter(mdates.ConciseDateFormatter(locator))
        ax.grid(alpha=.2)
    def lines(frame, title, ylabel, name):
        fig, ax = plt.subplots(figsize=(12,5.5))
        ax.plot(frame.index, frame.to_numpy(), lw=1.15)
        ax.legend(frame.columns, ncol=min(4,len(frame.columns)), fontsize=8)
        ax.set(title=title, ylabel=ylabel)
        time_axis(ax)
        save(fig,name)
    lines(prices, 'Source closing-price levels (see dataset basis)', 'USD price level', '01_source_prices')
    lines(prices/prices.iloc[0]*100, 'Normalized price growth (start = 100)', 'Index', '02_normalized_performance')
    fig, axes = plt.subplots((len(names)+1)//2, 2, figsize=(12,3*((len(names)+1)//2)), squeeze=False)
    for ax, name in zip(axes.flat,names):
        x = daily[name]*100
        ax.hist(x,bins=55,density=True,alpha=.75)
        sd = x.std(ddof=1)
        if sd>0:
            z = np.linspace(x.min(),x.max(),400)
            ax.plot(z, np.exp(-.5*((z-x.mean())/sd)**2)/(sd*np.sqrt(2*np.pi)),lw=1.5,label='Fitted normal reference')
            ax.legend(fontsize=7)
        ax.set(title=name, xlabel='One-session simple return (%)', ylabel='Density')
    for ax in list(axes.flat)[len(names):]: ax.set_visible(False)
    save(fig,'03_return_distributions')
    for matrix, title, name, unit, bounds in [(corr,'Correlation of valid daily returns','04_correlation','',(-1,1)),(cov,'Annualized sample covariance','05_covariance',' (decimal²)',None)]:
        fig,ax=plt.subplots(figsize=(9,7.5))
        v = max(float(np.nanmax(np.abs(matrix))) if np.isfinite(matrix).any() else 0.,1e-12)
        low,high = bounds if bounds else (-v,v)
        img=ax.imshow(matrix,cmap='RdBu_r',vmin=low,vmax=high)
        ax.set(xticks=range(len(names)),yticks=range(len(names)),xticklabels=names,yticklabels=names,title=title)
        for i in range(len(names)):
            for j in range(len(names)):
                a=matrix[i,j]
                ax.text(j,i,('N/A' if not np.isfinite(a) else f'{a:.2f}' if bounds else f'{a:.4f}'),ha='center',va='center',fontsize=8,color='white' if abs(a)>high*.62 else 'black')
        fig.colorbar(img,ax=ax,label=title+unit,shrink=.8)
        save(fig,name)
    lines(daily_grid.rolling(63,min_periods=63).std(ddof=1)*np.sqrt(252)*100,'63-session rolling volatility (complete windows only)','Annualized volatility (%)','06_rolling_volatility')
    pair = ('SPY','TLT') if {'SPY','TLT'}<=set(names) else tuple(names[:2])
    rolling = daily_grid[pair[0]].rolling(63,min_periods=63).corr(daily_grid[pair[1]])
    lines(rolling.to_frame(' / '.join(pair)), '63-session rolling correlation (complete windows only)', 'Correlation', '07_rolling_correlation')
    lines(drawdown(prices)*100,'Drawdowns at observed closes','Drawdown (%)','08_asset_drawdown')
    fig,ax=plt.subplots(figsize=(9,6))
    ax.scatter(stats.annual_volatility*100,stats.annual_arithmetic_mean*100)
    for name,row in stats.iterrows(): ax.annotate(name,(row.annual_volatility*100,row.annual_arithmetic_mean*100),xytext=(5,4),textcoords='offset points',fontsize=9)
    ax.set(title='Asset risk–return map',xlabel='Annualized volatility (%)',ylabel='Annualized arithmetic mean (%)'); ax.grid(alpha=.2)
    save(fig,'09_risk_return')
    fig,axes=plt.subplots(1,2,figsize=(13,5),sharey=True)
    for ax, (name,w) in zip(axes,weights.items()):
        x=np.arange(len(names)); ax.bar(x-.19,np.asarray(w)*100,.38,label='Capital weight')
        share=risk_shares[name]
        if share is not None: ax.bar(x+.19,share*100,.38,label='Share of volatility')
        else: ax.text(.5,.94,'Zero volatility: risk share undefined',transform=ax.transAxes,ha='center',fontsize=8)
        ax.axhline(0,color='gray',lw=.8); ax.set(xticks=x,xticklabels=names,title=name.replace('_',' ').title(),ylabel='Percent'); ax.tick_params(axis='x',rotation=45); ax.legend(fontsize=8)
    save(fig,'10_capital_vs_risk')
    lines(wealth*100,'Constant weights reset at observed closes (no costs; not a backtest)','Wealth index (start = 100)','11_portfolio_wealth')
    lines(drawdown(wealth)*100,'Portfolio drawdowns at observed closes (in-sample)','Drawdown (%)','12_portfolio_drawdown')
    return files
