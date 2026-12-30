import hashlib
import json
import tempfile
import unittest
from decimal import Decimal
from pathlib import Path

from quantdesk import OfflineMarket, MarketError
from quantdesk.market import ConnectedMarket, Client, HEADER, OPERATIONS

CSV = (",".join(HEADER)+"\n"
       "2026-12-28T09:00:00.0000001Z,2026-12-28T09:00:01Z,sparcero,t1,XETR,XETR,DE0007164600,EUR,123.123456789,3\n"
       "2026-12-28T09:00:12.0000001Z,2026-12-28T09:00:13Z,sparcero,t2,XETR,XETR,DE0007164600,EUR,124.2,2\n").encode()
SHA=hashlib.sha256(CSV).hexdigest()
VERSION="a"*64
ID="md-xetr-de0007164600"
SCOPE={"venue":"XETR","isin":"DE0007164600","from":"2026-12-28","to":"2026-12-28","completeness":"ProviderSnapshots","tradeCount":2}
BINDING={"datasetId":ID,"version":VERSION,"alias":"sap","format":"csv","contentRef":ID,"contentDigest":"sha256:"+SHA,
         "sizeBytes":len(CSV),"schemaRef":"quantdesk-market-csv-v1","provenanceRef":VERSION}

class OfflineTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root=Path(self.temp.name)
        self.market=OfflineMarket(self.root)
        self.manifest={"schemaVersion":1,"datasets":[{"binding":dict(BINDING),"scope":dict(SCOPE)}]}
        self.write_manifest()
        (self.root/"sap.csv").write_bytes(CSV)
    def write_manifest(self):
        (self.root/"manifest.json").write_text(json.dumps(self.manifest),encoding="utf-8")
    def test_alias_and_exact_scope(self):
        rows=self.market.trades(alias="sap",as_records=True)
        self.assertEqual(rows[0]["price"],Decimal("123.123456789"))
        self.assertEqual(rows,self.market.trades(venue="XETR",isin="DE0007164600",start="2026-12-28",end="2026-12-28",as_records=True))
        self.assertTrue(rows[0]["event_time_utc"].endswith("0000001Z"))
    def test_bars(self):
        bar,=self.market.ohlcv(alias="sap",interval="1min")
        self.assertEqual(bar["volume"],Decimal(5))
        self.assertEqual(bar["open"],Decimal("123.123456789"))
        self.assertEqual(bar["close"],Decimal("124.2"))
    def test_tampered_csv(self):
        (self.root/"sap.csv").write_bytes(CSV.replace(b"124.2",b"124.3"))
        with self.assertRaisesRegex(MarketError,"SHA256"):self.market.trades(alias="sap",as_records=True)
    def test_traversal(self):
        with self.assertRaisesRegex(MarketError,"ALIAS"):self.market.trades(alias="../sap",as_records=True)
    def test_offline_scope(self):
        with self.assertRaisesRegex(MarketError,"NOT_BOUND"):self.market.trades(alias="sap",start="2026-12-27",as_records=True)
    def test_missing_mount(self):
        (self.root/"manifest.json").unlink()
        with self.assertRaisesRegex(MarketError,"NO_BOUND_DATASETS"):self.market.trades(alias="sap",as_records=True)
    def test_duplicate_alias(self):
        self.manifest["datasets"].append(self.manifest["datasets"][0]);self.write_manifest()
        with self.assertRaises(MarketError):self.market.datasets()
    def test_native_bound(self):
        self.manifest["datasets"][0]["binding"]["sizeBytes"]=2*1024*1024+1;self.write_manifest()
        with self.assertRaisesRegex(MarketError,"LIMIT"):self.market.datasets()

class FakeTransport:
    def __init__(self):self.calls=[]
    def graphql(self,op,input):
        self.calls.append((op,input))
        return {"datasetId":ID,"datasetVersion":VERSION,"manifest":{**SCOPE,"csvBytes":len(CSV),"csvSha256":SHA}}
    def _request(self,path,csv_response=False):
        self.calls.append(path)
        return CSV,SHA

class ConnectedTests(unittest.TestCase):
    def test_prepare_and_verify_download(self):
        c=FakeTransport();m=ConnectedMarket(c)
        rows=m.trades(venue="XETR",symbol="SAP",start="2026-12-28",end="2026-12-28",as_records=True)
        self.assertEqual(len(rows),2)
        self.assertTrue(c.calls[0][1]["acquireMissing"])
        self.assertEqual(c.calls[0][0],"PrepareMarketDataset")
        self.assertEqual(c.calls[1],("MarketDataset",{"datasetId":ID,"version":VERSION}))
    def test_ambiguous_input_rejected_before_call(self):
        c=FakeTransport()
        with self.assertRaises(MarketError):ConnectedMarket(c).prepare(venue="XETR",isin="DE0007164600",symbol="SAP",start="2026-12-28",end="2026-12-28")
        self.assertFalse(c.calls)
    def test_private_operation_restriction(self):
        import http.cookiejar
        c=Client("https://example.invalid",http.cookiejar.CookieJar())
        with self.assertRaisesRegex(MarketError,"NOT_REGISTERED"):c.graphql("Introspection",{})
        self.assertEqual(len(OPERATIONS),4)
    def test_insecure_remote_rejected(self):
        import http.cookiejar
        with self.assertRaises(MarketError):Client("http://example.invalid",http.cookiejar.CookieJar(),allow_loopback_http=True)

if __name__=="__main__":unittest.main()
