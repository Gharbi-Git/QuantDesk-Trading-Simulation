import csv
import io
import json
import tempfile
import unittest
from pathlib import Path
from zipfile import ZipFile
from verified_dataset import FIELDS, load_bundle, sha


class VerifiedDatasetTests(unittest.TestCase):
    def fixture(self, path: Path, bad_csv=False):
        event = dict(eventTimeUtc="2026-12-28T09:00:00.1234567+00:00",
                     observedAtUtc="2026-12-29T12:00:00+00:00",
                     provider="sparcero", tradeId="x", operatingVenue="XETR",
                     executionVenue="XETA", isin="DE0007164600", currency="EUR",
                     price=42, quantity=2)
        events = (json.dumps(event)+"\n").encode()
        buf=io.StringIO(newline="")
        writer=csv.writer(buf,lineterminator="\n"); writer.writerow(FIELDS)
        writer.writerow([event["eventTimeUtc"],"2026-12-29T12:00:00.0000000+00:00","sparcero","x",
                        "XETR","XETA","DE0007164600","EUR",42,3 if bad_csv else 2])
        raw_csv=buf.getvalue().encode()
        desc=dict(datasetId="md-xetr-de0007164600",datasetVersion="a"*64,manifest=dict(
            schemaVersion=1,venue="XETR",isin="DE0007164600",tradeCount=1,
            csvSha256=sha(raw_csv),eventsSha256=sha(events),csvBytes=len(raw_csv),eventsBytes=len(events)))
        with ZipFile(path,"w") as z:
            z.writestr("descriptor.json",json.dumps(desc));z.writestr("trades.csv",raw_csv);z.writestr("events.jsonl",events)
        return desc["datasetVersion"],sha(raw_csv),sha(path.read_bytes())

    def test_load_and_hash_rejection(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/"fixture.zip";v,c,b=self.fixture(p)
            desc,rows=load_bundle(p,v,c,b)
            self.assertEqual(rows[0]["quantity"],2)
            self.assertEqual(desc["datasetVersion"],v)
            with self.assertRaises(ValueError):load_bundle(p,v,c,"0"*64)
            with self.assertRaises(ValueError):load_bundle(p,"0"*64,c,b)

    def test_csv_divergence_even_with_matching_hashes(self):
        with tempfile.TemporaryDirectory() as d:
            p=Path(d)/"fixture.zip";v,c,b=self.fixture(p,bad_csv=True)
            with self.assertRaisesRegex(ValueError,"numeric mismatch"):load_bundle(p,v,c,b)

if __name__=="__main__":unittest.main()
