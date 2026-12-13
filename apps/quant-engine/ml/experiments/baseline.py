"""Reuse Q01-A (no duplicate optimizer); inspect in-sample baseline only."""
import argparse
import csv
import hashlib
import json
from pathlib import Path

from app.analytics import calculate
from app.main import ResearchRequest
from ml.prepare_data import ROOT


def run(dataset):
    folder = ROOT/'data/processed'/dataset
    manifest = json.loads((folder/'manifest.json').read_text(encoding='utf-8'))
    path = folder/'prices.csv'
    if hashlib.sha256(path.read_bytes()).hexdigest() != manifest['prices_sha256']:
        raise ValueError('Price file differs from its manifest; regenerate the dataset.')
    with path.open(newline='', encoding='utf-8') as f:
        reader = csv.DictReader(f)
        symbols = reader.fieldnames[1:]
        if symbols != manifest['symbols'] or reader.fieldnames[0] != 'date':
            raise ValueError('Price headers differ from manifest.')
        rows = [{'date': r['date'], 'values': [float(r[s]) for s in symbols]} for r in reader]
    if len(rows) != manifest['price_rows'] or rows[-1]['date'] != manifest['last']:
        raise ValueError('Dataset size or end date differs from manifest.')
    request = ResearchRequest(symbols=symbols, prices=rows, as_of=manifest['last'],
                              source=manifest['source'], currency=manifest['currency'],
                              price_basis=manifest['price_basis'], max_weight=.40,
                              risk_free_rate=.03, periods_per_year=252)
    result = calculate(request)
    result['dataset_manifest'] = manifest
    out = ROOT/'outputs'/f'{dataset}_baseline.json'
    out.parent.mkdir(exist_ok=True)
    out.write_text(json.dumps(result, indent=2, ensure_ascii=False, allow_nan=False), encoding='utf-8')
    print(f"{manifest['kind']} | {result['observations']} returns | {manifest['first']} to {manifest['last']}")
    for label in ('equal_weight', 'minimum_variance'):
        p = result[label]
        print(f"{label}: estimated annual volatility={p['volatility']:.2%}, mean return={p['expected_return']:.2%}")
        print('  ' + ', '.join(f'{s}={w:.2%}' for s,w in zip(symbols,p['weights'])))
    print('IN-SAMPLE illustration, not a backtest or investment recommendation.')
    print(out)
    return result


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--dataset', choices=['synthetic','kaggle'], required=True)
    run(p.parse_args().dataset)
