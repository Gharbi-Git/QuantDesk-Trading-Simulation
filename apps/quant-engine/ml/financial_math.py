"""Explicit research formulas. Returns and risk are decimals, not percentages."""
import numpy as np
import pandas as pd
from scipy.stats import skew, kurtosis, jarque_bera

PERIODS = 252


def moments(returns, periods=PERIODS):
    x = np.asarray(returns, dtype=float)
    if x.ndim != 2 or x.shape[0] < 2 or x.shape[1] < 2 or not np.isfinite(x).all():
        raise ValueError('Need a complete finite return matrix with >=2 rows and assets.')
    if periods <= 0 or (x <= -1).any():
        raise ValueError('Invalid returns or annualization.')
    mean = x.mean(axis=0)
    centered = x - mean
    cov = centered.T @ centered / (len(x)-1) * periods
    vol = np.sqrt(np.diag(cov))
    denom = np.outer(vol, vol)
    corr = np.divide(cov, denom, out=np.full_like(cov, np.nan), where=denom>0)
    return mean * periods, cov, np.clip(corr, -1, 1)


def drawdown(wealth):
    return wealth / wealth.cummax() - 1


def asset_statistics(prices, daily, periods=PERIODS):
    mu, cov, _ = moments(daily, periods)
    years = (prices.index[-1] - prices.index[0]).days / 365.2425
    if years <= 0:
        raise ValueError('Positive elapsed time required.')
    out = pd.DataFrame({'annual_arithmetic_mean': mu,
                        'annual_volatility': np.sqrt(np.diag(cov)),
                        'cumulative_price_return': prices.iloc[-1]/prices.iloc[0]-1,
                        'calendar_cagr': np.expm1(np.log(prices.iloc[-1]/prices.iloc[0])/years),
                        'observed_max_drawdown': drawdown(prices).min(),
                        'mean_daily_log_return': np.log1p(daily).mean(),
                        'daily_skewness': np.nan, 'daily_excess_kurtosis': np.nan,
                        'jarque_bera_pvalue': np.nan}, index=prices.columns)
    for symbol in daily:
        x = daily[symbol].to_numpy()
        if len(x) >= 8 and np.std(x) > 1e-14:
            out.loc[symbol, 'daily_skewness'] = skew(x, bias=False)
            out.loc[symbol, 'daily_excess_kurtosis'] = kurtosis(x, fisher=True, bias=False)
            out.loc[symbol, 'jarque_bera_pvalue'] = jarque_bera(x).pvalue
    return out


def portfolio_statistics(weights, mu, cov, risk_free=.03):
    w = np.asarray(weights, float)
    mu, cov = np.asarray(mu, float), np.asarray(cov, float)
    if w.shape != mu.shape or cov.shape != (len(w), len(w)) or not np.isfinite(w).all() or (w<0).any() or not np.isclose(w.sum(), 1, atol=1e-8, rtol=0):
        raise ValueError('Long-only fully invested weights required.')
    if not np.isfinite(mu).all() or not np.isfinite(cov).all() or not np.allclose(cov,cov.T) or np.linalg.eigvalsh(cov).min() < -1e-10:
        raise ValueError('Invalid covariance or mean.')
    sigma = float(np.sqrt(max(0., w @ cov @ w)))
    er = float(w @ mu)
    contribution = w * (cov @ w) / sigma if sigma > 1e-12 else None
    return {'annual_arithmetic_mean': er, 'annual_volatility': sigma,
            'illustrative_sharpe': (er-risk_free)/sigma if sigma>1e-12 else None,
            'risk_contribution': contribution,
            'risk_share': contribution/sigma if contribution is not None else None}


def observed_wealth(prices, weights):
    """Rebalance at observed closes only; gaps are multi-session intervals."""
    w = np.asarray(weights,float)
    if w.shape != (prices.shape[1],) or not np.isfinite(w).all() or (w<0).any() or not np.isclose(w.sum(),1,atol=1e-8,rtol=0):
        raise ValueError('Invalid weights.')
    r = prices.pct_change(fill_method=None).iloc[1:].to_numpy() @ w
    if not np.isfinite(r).all() or (r<=-1).any():
        raise ValueError('Invalid portfolio interval return.')
    return pd.Series(np.exp(np.r_[0., np.cumsum(np.log1p(r))]), index=prices.index)
