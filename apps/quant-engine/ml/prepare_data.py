"""Build a daily, USD, wide price matrix from an offline research source."""
import argparse
import csv
from datetime import date, timedelta
import hashlib
import io
import json
import math
from pathlib import Path, PurePosixPath
import zipfile

import numpy as np

ROOT = Path(__file__).resolve().parent
SYMBOLS = ('AAPL', 'MSFT', 'JPM', 'SPY', 'QQQ', 'GLD', 'TLT', 'XLE')
SOURCE = 'https://www.kaggle.com/borismarjanovic/price-volume-data-for-all-us-stocks-etfs/'


def parse_prices(raw, start, end):
    """Reject malformed observations instead of fabricating replacements."""
    reader = csv.DictReader(io.StringIO(raw.decode('utf-8-sig')))
    if reader.fieldnames is None or not {'Date', 'Close'} <= set(reader.fieldnames):
        raise ValueError('Expected Date and Close columns.')
    prices = {}
    for row in reader:
        day = date.fromisoformat(row['Date'].strip())
        if not start <= day <= end:
            continue
        price = float(row['Close'])
        if day in prices or not math.isfinite(price) or price <= 0:
            raise ValueError(f'Duplicate date or invalid close: {day}')
        prices[day] = price
    if not prices:
        raise ValueError('No prices in the requested date interval.')
    return prices


def load_kaggle(archive, symbols, start, end):
    """Read selected members without extracting the whole Kaggle archive."""
    series, sources = {}, {}
    with zipfile.ZipFile(archive) as z:
        for symbol in symbols:
            names = {f'{symbol.lower()}.us.txt', f'{symbol.lower()}.csv',
                     f'{symbol.lower()}.us.csv'}
            matches = [x for x in z.infolist() if not x.is_dir()
                       and PurePosixPath(x.filename.replace('\\', '/')).name.lower() in names]
            if not matches:
                raise ValueError(f'{symbol}: no matching source file. Inspect ZIP layout.')
            # Choose a stable path only after checking that all copies are identical.
            matches.sort(key=lambda x: (len(PurePosixPath(x.filename.replace('\\', '/')).parts),
                                        x.filename.casefold(), x.filename))
            if any(m.file_size > 30_000_000 for m in matches):
                raise ValueError(f'{symbol}: member exceeds 30 MB safety limit.')
            member = matches[0]
            raw = z.read(member)
            digest = hashlib.sha256(raw).hexdigest()
            for duplicate in matches[1:]:
                if z.read(duplicate) != raw:
                    paths = ', '.join(repr(m.filename) for m in matches)
                    raise ValueError(f'{symbol}: conflicting source files: {paths}. Inspect ZIP layout.')
            series[symbol] = parse_prices(raw, start, end)
            sources[symbol] = {'member': member.filename, 'sha256': digest,
                               'identical_copies': [m.filename for m in matches[1:]]}
    return series, sources


def synthetic():
    """Correlated artificial paths, with fake symbols; never market evidence."""
    rng = np.random.default_rng(42)
    days = []
    day = date(2010, 1, 4)
    while len(days) < 1261:
        if day.weekday() < 5:
            days.append(day)
        day += timedelta(days=1)
    factor = rng.normal(0.0002, 0.009, (1260, 1))
    idiosyncratic = rng.normal(0, 0.006, (1260, 4))
    log_returns = factor * np.array([1., .9, .15, -.2]) + idiosyncratic
    p = 100 * np.exp(np.vstack([np.zeros(4), np.cumsum(log_returns, axis=0)]))
    return {f'DEMO_{i+1}': dict(zip(days, p[:, i].tolist())) for i in range(4)}


def align(series):
    """Use only common observation dates; report every alignment loss."""
    common = sorted(set.intersection(*(set(s) for s in series.values())))
    if not 31 <= len(common) <= 5000:
        raise ValueError(f'Q01 requires 31–5000 aligned prices; found {len(common)}.')
    union = set.union(*(set(s) for s in series.values()))
    audit = {symbol: {'source_rows': len(s), 'first': min(s).isoformat(),
                      'last': max(s).isoformat(), 'dropped_by_alignment': len(s)-len(common),
                      'missing_union_dates': len(union-set(s))} for symbol, s in series.items()}
    return common, audit


def write_dataset(out, series, kind, sources):
    days, audit = align(series)
    out.mkdir(parents=True, exist_ok=True)
    path = out / 'prices.csv'
    with path.open('w', newline='', encoding='utf-8') as f:
        w = csv.writer(f)
        w.writerow(['date', *series])
        w.writerows([day.isoformat(), *(series[s][day] for s in series)] for day in days)
    meta = {'kind': kind, 'source': SOURCE if kind == 'historical_research' else 'SYNTHETIC — NOT MARKET DATA',
            'currency': 'USD', 'price_basis': 'adjusted' if kind == 'historical_research' else 'unknown',
            'price_basis_note': 'Publisher-declared dividend/split adjustment; not independently verified.' if sources else 'Artificial prices.',
            'first': days[0].isoformat(), 'last': days[-1].isoformat(), 'price_rows': len(days),
            'return_rows': len(days)-1, 'symbols': list(series), 'alignment': audit,
            'source_members': sources, 'prices_sha256': hashlib.sha256(path.read_bytes()).hexdigest(),
            'warnings': ['Intersection alignment; no forward-fill. Gaps can span multiple trading sessions; inspect alignment counts and calendar before ML.',
                         'Fixed research universe; survivorship and selection bias not eliminated.',
                         'No point-in-time corporate action or trading calendar verification.'] if sources else
                        ['Synthetic weekdays, not exchange sessions. Never use results as real market evidence.']}
    (out/'manifest.json').write_text(json.dumps(meta, indent=2, ensure_ascii=False), encoding='utf-8')
    return meta


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--archive', type=Path)
    parser.add_argument('--synthetic', action='store_true')
    parser.add_argument('--start', type=date.fromisoformat, default=date(2007, 1, 1))
    parser.add_argument('--end', type=date.fromisoformat, default=date(2017, 11, 10))
    args = parser.parse_args()
    if bool(args.archive) == args.synthetic or args.start > args.end:
        parser.error('Choose exactly one of --archive or --synthetic; start must precede end.')
    if args.synthetic:
        meta = write_dataset(ROOT/'data/processed/synthetic', synthetic(), 'synthetic', {})
    else:
        series, sources = load_kaggle(args.archive, SYMBOLS, args.start, args.end)
        meta = write_dataset(ROOT/'data/processed/kaggle', series, 'historical_research', sources)
    print(json.dumps(meta, indent=2, ensure_ascii=True))


if __name__ == '__main__':
    main()
