import csv
from datetime import date, timedelta
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

from ml.prepare_data import parse_prices, load_kaggle, align, synthetic, write_dataset

START, END = date(2010,1,1), date(2010,3,1)


class DataTests(unittest.TestCase):
    def test_invalid_close(self):
        for v in ['0','-1','NaN','inf']:
            with self.assertRaises(ValueError):
                parse_prices(f'Date,Close\n2010-01-01,{v}\n'.encode(), START, END)

    def test_duplicate_date(self):
        with self.assertRaises(ValueError):
            parse_prices(b'Date,Close\n2010-01-01,10\n2010-01-01,11\n', START, END)

    def test_cutoff(self):
        data = parse_prices(b'Date,Close\n2009-12-31,5\n2010-01-01,10\n2010-03-02,20\n', START, END)
        self.assertEqual(data, {START:10.})

    def test_intersection(self):
        a = {START+timedelta(days=i):10. for i in range(40)}
        b = dict(a); b.pop(START)
        days, audit = align({'A':a,'B':b})
        self.assertEqual(len(days),39)
        self.assertEqual(audit['A']['dropped_by_alignment'],1)
        self.assertEqual(audit['B']['missing_union_dates'],1)

    def test_insufficient(self):
        with self.assertRaises(ValueError):
            align({'A':{START:1},'B':{START:2}})

    def test_zip_lookup_and_missing(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)/'fixture.zip'
            with zipfile.ZipFile(path,'w') as z:
                z.writestr('Data/Stocks/aapl.us.txt','Date,Close\n2010-01-01,10\n')
            series, files = load_kaggle(path,['AAPL'],START,END)
            self.assertEqual(series['AAPL'][START],10.)
            self.assertEqual(len(files['AAPL']['sha256']),64)
            with self.assertRaises(ValueError):
                load_kaggle(path,['MSFT'],START,END)

    def test_synthetic_reproducible_and_manifest(self):
        a = synthetic()
        self.assertEqual(a,synthetic())
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            m = write_dataset(out,a,'synthetic',{})
            self.assertEqual(m['return_rows'],1260)
            self.assertEqual(m['kind'],'synthetic')
            self.assertEqual(json.loads((out/'manifest.json').read_text(encoding='utf-8')),m)
            with (out/'prices.csv').open() as f:
                self.assertEqual(len(list(csv.reader(f))),1262)

    def test_ambiguous_member(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)/'fixture.zip'
            with zipfile.ZipFile(path,'w') as z:
                z.writestr('a/aapl.us.txt','Date,Close\n2010-01-01,10\n')
                z.writestr('b/aapl.us.txt','Date,Close\n2010-01-01,11\n')
            with self.assertRaises(ValueError):
                load_kaggle(path,['AAPL'],START,END)

    def test_identical_members(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)/'fixture.zip'
            raw = 'Date,Close\n2010-01-01,10\n'
            with zipfile.ZipFile(path,'w') as z:
                z.writestr('Data/Stocks/aapl.us.txt',raw)
                z.writestr('Stocks/aapl.us.txt',raw)
            series, files = load_kaggle(path,['AAPL'],START,END)
            self.assertEqual(series['AAPL'][START],10.)
            self.assertEqual(files['AAPL']['member'],'Stocks/aapl.us.txt')
            self.assertEqual(files['AAPL']['identical_copies'],['Data/Stocks/aapl.us.txt'])


if __name__ == '__main__':
    unittest.main()
