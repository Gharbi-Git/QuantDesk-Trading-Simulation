"""ML01: verify the ML00 snapshot and identify valid one-session intervals."""
import hashlib
import json
from pathlib import Path
import numpy as np
import pandas as pd
import exchange_calendars as xc
from ml.prepare_data import ROOT


def load_snapshot(dataset, root=ROOT):
    if dataset not in ('kaggle', 'synthetic'):
        raise ValueError('Unknown dataset.')
    folder = Path(root) / 'data' / 'processed' / dataset
    meta = json.loads((folder / 'manifest.json').read_text(encoding='utf-8'))
    path = folder / 'prices.csv'
    if hashlib.sha256(path.read_bytes()).hexdigest() != meta['prices_sha256']:
        raise ValueError('Snapshot hash mismatch; regenerate ML00 data.')
    p = pd.read_csv(path, dtype={'date': str})
    if list(p.columns) != ['date', *meta['symbols']] or len(set(meta['symbols'])) != len(meta['symbols']):
        raise ValueError('Manifest/header mismatch.')
    if not p['date'].str.fullmatch(r'\d{4}-\d{2}-\d{2}').all():
        raise ValueError('Dates must be ISO day labels.')
    p = p.set_index('date').astype(float)
    p.index = pd.DatetimeIndex(pd.to_datetime(p.index, format='%Y-%m-%d'), name='date')
    if len(p) < 31 or len(p) != meta['price_rows'] or len(p)-1 != meta['return_rows']:
        raise ValueError('Manifest row count mismatch or insufficient prices.')
    if not p.index.is_unique or not p.index.is_monotonic_increasing:
        raise ValueError('Dates must increase strictly.')
    if (p.index[0].strftime('%Y-%m-%d'), p.index[-1].strftime('%Y-%m-%d')) != (meta['first'], meta['last']):
        raise ValueError('Manifest coverage mismatch.')
    if not np.isfinite(p.to_numpy()).all() or (p <= 0).any().any():
        raise ValueError('Invalid price in snapshot.')
    if meta['kind'] != ('historical_research' if dataset == 'kaggle' else 'synthetic'):
        raise ValueError('Dataset kind mismatch.')
    return p, meta


def calendar_sessions(prices, kind):
    start, end = prices.index[0], prices.index[-1]
    if kind == 'synthetic':
        return pd.bdate_range(start, end), 'Synthetic weekdays (not an exchange calendar)'
    if kind != 'historical_research':
        raise ValueError('Unknown dataset kind.')
    cal = xc.get_calendar('XNYS', start=start-pd.Timedelta(days=10), end=end+pd.Timedelta(days=10))
    sessions = cal.sessions_in_range(start, end)
    if sessions.tz is not None:
        sessions = sessions.tz_localize(None)
    return sessions, 'XNYS reference calendar (library, not independently verified)'


def session_returns(prices, sessions):
    """No forward fill. Both endpoints must exist on adjacent expected sessions."""
    if not sessions.is_monotonic_increasing or not sessions.is_unique or len(sessions) < 2:
        raise ValueError('Invalid reference sessions.')
    observed = prices.index
    missing = sessions.difference(observed)
    unexpected = observed.difference(sessions)
    on_calendar = prices.reindex(sessions)
    returns = on_calendar.pct_change(fill_method=None)
    valid = returns.dropna(how='any')
    if not np.isfinite(valid.to_numpy()).all():
        raise ValueError('Non-finite return.')
    if (valid <= -1).any().any():
        raise ValueError('Invalid simple return.')
    fmt = lambda ix: [d.strftime('%Y-%m-%d') for d in ix]
    excluded = sessions[1:].difference(valid.index)
    # Observed adjacent closes that are separated by >1 expected session.
    positions = sessions.get_indexer(observed)
    gaps = [{'from': str(a.date()), 'to': str(b.date()), 'sessions_spanned': int(j-i)}
            for a,b,i,j in zip(observed[:-1], observed[1:], positions[:-1], positions[1:])
            if i >= 0 and j >= 0 and j-i > 1]
    audit = {'expected_sessions': len(sessions), 'observed_rows': len(prices),
             'missing_sessions': fmt(missing), 'unexpected_observed_dates': fmt(unexpected),
             'valid_daily_returns': len(valid), 'excluded_return_end_dates': fmt(excluded),
             'multi_session_observed_intervals': gaps,
             'policy': 'Reindex to expected sessions; exclude intervals with either endpoint missing. No forward fill.'}
    return returns, audit


def audit_snapshot(prices, meta):
    sessions, label = calendar_sessions(prices, meta['kind'])
    r, audit = session_returns(prices, sessions)
    audit['calendar'] = label
    audit['exchange_calendars_version'] = xc.__version__
    return r, audit
