import datetime as dt
import tempfile
import unittest
from pathlib import Path
from convert_bvmt import convert,FIELDS

class ConvertTests(unittest.TestCase):
    def convert_rows(self,rows):
        with tempfile.TemporaryDirectory() as tmp:
            p=Path(tmp)/'input.csv';p.write_text(';'.join(FIELDS)+'\n'+'\n'.join(rows),encoding='utf-8')
            return convert(p,dt.date(2026,12,11))
    def test_index_close_only_and_sort(self):
        data=self.convert_rows(['2026-12-10;TUNINDEX;Tunindex;Index;;;;;100,5;','2026-12-09;TUNINDEX;Tunindex;Index;;;;;99;'])
        s=data['series'][0];self.assertEqual(s['exchange'],'BVMT');self.assertEqual(s['bars'][1]['close'],100.5);self.assertIsNone(s['bars'][0]['open'])
    def test_equity_ohlc(self):
        s=self.convert_rows(['2026-12-10;TEST;Test;Equity;Banking;10;12;9;11;100'])['series'][0];self.assertEqual(s['bars'][0]['volume'],100)
    def test_missing_equity_ohlc(self):
        with self.assertRaises(ValueError): self.convert_rows(['2026-12-10;TEST;Test;Equity;;;;;100;'])
    def test_duplicate(self):
        row='2026-12-10;TEST;Test;Equity;;10;12;9;11;100'
        with self.assertRaises(ValueError): self.convert_rows([row,row])
    def test_future(self):
        with self.assertRaises(ValueError): self.convert_rows(['2027-01-01;TUNINDEX;Tunindex;Index;;;;;100;'])
    def test_empty(self):
        with self.assertRaises(ValueError): self.convert_rows([])
    def test_invalid_range(self):
        with self.assertRaises(ValueError): self.convert_rows(['2026-12-10;TEST;Test;Equity;;10;9;8;11;100'])
if __name__=='__main__': unittest.main()
