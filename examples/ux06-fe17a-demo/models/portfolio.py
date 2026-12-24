import numpy as np
import pandas as pd


def portfolio() -> pd.DataFrame:
    """Illustrative, deterministic synthetic series. Not market data."""
    rng = np.random.default_rng(23)
    days = 100
    strategy = rng.normal(0.0008, 0.008, days)
    benchmark = rng.normal(0.0004, 0.005, days)
    return pd.DataFrame({
        "day": np.arange(days + 1),
        "strategy": np.r_[100.0, 100.0 * np.cumprod(1 + strategy)],
        "benchmark": np.r_[100.0, 100.0 * np.cumprod(1 + benchmark)],
    })


def maximum_drawdown(equity: pd.Series) -> float:
    return float((equity / equity.cummax() - 1).min())
