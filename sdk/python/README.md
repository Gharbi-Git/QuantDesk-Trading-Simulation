# QuantDesk Python SDK

The original `quantdesk_sdk` bootstrap version remains available. The new
`quantdesk` module provides the M01 market-data client. Installation outside the
sandbox: `python -m pip install ./sdk/python`; optional pandas:
`python -m pip install "./sdk/python[dataframe]"`.

For a native Research Studio run the wheel must be present in an approved,
immutable Python environment before execution; there is no pip installation
during Run and no network access. Select a verified CSV dataset before pressing
Run.

```python
import quantdesk as qd
records = qd.market.trades(alias="sap", as_records=True)
print(len(records))
print(qd.market.ohlcv(alias="sap", interval="5min"))
```

Omit `as_records=True` for a pandas DataFrame (pandas must already be approved).
Decimal price and quantity are preserved. Offline mode has no remote fallback.
For external trusted applications only, use `qd.Client(base_url, cookie_jar)`
with a securely obtained authenticated QuantDesk CookieJar; HTTPS is required
except explicitly permitted loopback development. The registered GraphQL
operations are defined in market.graphql and market.py. Do not pass provider
credentials into Python scripts.

See docs/m01/M01-P6A-F-SDK-GRAPHQL-NATIVE.md for configuration and acceptance.
