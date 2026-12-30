"""Convert operator-normalized, authorized BVMT daily CSV to existing MarketSnapshot JSON.
No scraping, network calls, invented bars or credential access. Input headers are exact.
"""
import argparse
import csv
import datetime as dt
import json
import math
import re
import os
from pathlib import Path
from tempfile import NamedTemporaryFile

FIELDS = ['date','symbol','name','kind','sector','open','high','low','close','volume']
SOURCE = 'https://bvmt.com.tn/fr/content/historique-des-donn%C3%A9es'

def convert(path, today=None):
    today = today or dt.date.today()
    groups = {}
    def num(raw, optional=False):
        raw = raw.strip()
        if not raw and optional: return None
        if not re.fullmatch(r'[+-]?\d+(?:[.,]\d+)?',raw): raise ValueError('Expected decimal number without thousands separators')
        v = float(raw.replace(',','.'))
        if not math.isfinite(v) or abs(v)>1e20: raise ValueError('Numeric value out of range')
        return v
    with open(path,encoding='utf-8-sig',newline='') as f:
        reader=csv.DictReader(f,delimiter=';')
        if reader.fieldnames!=FIELDS: raise ValueError('Expected semicolon-delimited headers: '+';'.join(FIELDS))
        for i,row in enumerate(reader,2):
            try:
                if None in row or any(v is None for v in row.values()): raise ValueError('Incorrect column count')
                d=dt.date.fromisoformat(row['date'].strip())
                if not dt.date(1900,1,1)<=d<=today: raise ValueError('Invalid observation date')
                symbol,name,kind,sector=(row[k].strip() for k in ('symbol','name','kind','sector'))
                if not symbol or len(symbol)>64 or not name or len(name)>160 or len(sector)>80 or kind not in ('Equity','Index','Bond'): raise ValueError('Invalid instrument metadata')
                close=num(row['close']); o,h,l=(num(row[k],True) for k in ('open','high','low')); v=num(row['volume'],True)
                if close<=0 or (v is not None and v<0): raise ValueError('Nonpositive close or negative volume')
                if not (kind=='Index' and o is h is l is None):
                    if None in (o,h,l) or min(o,h,l)<=0 or h<max(o,close) or l>min(o,close) or h<l: raise ValueError('Invalid OHLC; only indices may omit all three fields')
                key=(symbol,kind)
                if key not in groups: groups[key]=dict(exchange='BVMT',symbol=symbol,name=name,region='Tunisia',kind=kind,currency='TND',sector=sector or None,source='BVMT authorized historical import',sourceUrl=SOURCE,priceBasis='Provider reported',interval='1d',bars={})
                g=groups[key]
                if g['name']!=name or g['sector']!=(sector or None): raise ValueError('Conflicting instrument metadata')
                date=d.isoformat()
                if date in g['bars']: raise ValueError('Duplicate instrument/date')
                g['bars'][date]=dict(date=date,open=o,high=h,low=l,close=close,volume=v)
            except (ValueError,TypeError) as e: raise ValueError(f'CSV row {i}: {e}') from e
    if not groups or len(groups)>500: raise ValueError('Expected 1–500 instruments')
    for g in groups.values():
        bars=g['bars']; g['bars']=[bars[k] for k in sorted(bars)[-500:]]
    return dict(series=list(groups.values()),news=[],options=[],fundamentals=[])

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input',type=Path);parser.add_argument('output',type=Path)
    parser.add_argument('--confirm-authorized',action='store_true',required=True,help='Confirm rights to cache and display the source data')
    args=parser.parse_args()
    if args.input.resolve()==args.output.resolve(): parser.error('Output must not overwrite the input')
    snapshot=convert(args.input)
    payload=json.dumps(snapshot,ensure_ascii=False,allow_nan=False,separators=(',',':')).encode('utf-8')
    if len(payload)>8_000_000: parser.error('Snapshot exceeds existing 8 MB backend limit')
    args.output.parent.mkdir(parents=True,exist_ok=True)
    temp=None
    try:
        with NamedTemporaryFile(dir=args.output.parent,delete=False) as f:
            temp=f.name;f.write(payload)
        os.replace(temp,args.output)
    finally:
        if temp and os.path.exists(temp): os.unlink(temp)
    print(f"BVMT SNAPSHOT READY: {len(snapshot['series'])} instruments; {sum(len(s['bars']) for s in snapshot['series'])} observations")
if __name__=='__main__': main()
