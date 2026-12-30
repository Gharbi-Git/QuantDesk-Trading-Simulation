import sys
from pathlib import Path
from datetime import date
from decimal import Decimal
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from normalize_eurex_contracts import normalize, valid_isin

class ContractConverterTests(unittest.TestCase):
    def setUp(self):
        # SYNTHETIC field names; NOT representations of the Eurex GraphQL schema.
        self.record = {"contract_isin":"DE0007164600","contract_id":"123","description":"Fixture",
            "product":"TEST","maturity":"2027-03-19","k":Decimal("42.123456789"),"side":"C"}
        self.mapping = {"arrayPath":"data.fixture","fields":{
            "venue":{"constant":"XEUR"}, "isin":{"path":"contract_isin"},
            "listingId":{"path":"contract_id"}, "name":{"path":"description"},
            "kind":{"constant":"Option"}, "currency":{"constant":"EUR"},
            "status":{"constant":"Unknown"},"productCode":{"path":"product"},
            "expiry":{"path":"maturity"},"strike":{"path":"k"},
            "optionRight":{"path":"side","values":{"C":"Call","P":"Put"}}}}
    def run_fixture(self, rows):
        return normalize({"data":{"fixture":rows}}, self.mapping, date.today().isoformat(), "synthetic fixture")
    def test_precise_strike_and_real_source_id(self):
        self.assertTrue(valid_isin("DE0007164600"))
        self.assertFalse(valid_isin("DE0007164601"))
        row=self.run_fixture([self.record])["instruments"][0]
        self.assertEqual("42.123456789",row["strike"])
        self.assertEqual("123",row["listingId"])
        self.assertEqual("Call",row["optionRight"])
    def test_no_substitute_or_guessed_isin(self):
        self.mapping["fields"]["isin"]={"constant":"DE0007164600"}
        with self.assertRaises(ValueError):
            self.run_fixture([self.record])
    def test_missing_and_duplicate_data(self):
        with self.assertRaises(ValueError):
            self.run_fixture([self.record,self.record])
        with self.assertRaises(ValueError):
            self.run_fixture([dict(self.record,side="X")])
    def test_graphql_errors_rejected(self):
        with self.assertRaises(ValueError):
            normalize({"errors":[{"message":"fixture"}]},self.mapping,date.today().isoformat(),"fixture")

if __name__=="__main__":
    unittest.main()
