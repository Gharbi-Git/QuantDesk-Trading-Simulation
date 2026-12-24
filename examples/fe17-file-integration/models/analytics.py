import pandas as pd


def analyse(data: pd.DataFrame) -> pd.DataFrame:
    result = data.copy()
    result["daily_return"] = result["price"].pct_change().fillna(0)
    result["moving_average"] = result["price"].rolling(3, min_periods=1).mean()
    result["cumulative_return"] = result["price"] / result["price"].iloc[0] - 1
    return result
