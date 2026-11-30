"""Final audit regressions; run directly using existing contract-test Python."""
import unittest
from decimal import Decimal
from qec_wire_policy import read_wire, canonical_submission, submission_digest, WireError
from test_qec_compatibility import load_cases
from test_qec_lifecycle import fixture, validated, validators, manifest
from qec_lifecycle import Coordinator, Rejected
from qec_semantics import path, dt, SemanticError

class WirePolicyTests(unittest.TestCase):
    def reject(self, raw, code):
        with self.assertRaisesRegex(WireError, '^'+code+'$'):
            read_wire(raw)

    def test_01_safe_max(self): self.assertEqual(read_wire('9007199254740991'), Decimal('9007199254740991'))
    def test_02_safe_min(self): self.assertEqual(read_wire('-9007199254740991'), Decimal('-9007199254740991'))
    def test_03_unsafe_positive(self): self.reject('9007199254740992','NUMBER_RANGE')
    def test_04_unsafe_negative(self): self.reject('-9007199254740993','NUMBER_RANGE')
    def test_05_exponent_unsafe(self): self.reject('9.007199254740993e15','NUMBER_RANGE')
    def test_06_overprecise(self): self.reject('0.10000000000000001','NUMBER_PRECISION')
    def test_07_underflow(self): self.reject('1e-400','NUMBER_PRECISION')
    def test_08_overflow(self): self.reject('1e400','NUMBER_RANGE')
    def test_09_approximation(self): self.assertEqual(read_wire('1.25e-6'),Decimal('0.00000125'))
    def test_10_subnormal(self): self.assertEqual(read_wire('5e-324'),Decimal('5e-324'))
    def test_11_exact_string(self): self.assertEqual(read_wire('"9007199254740993.00001"'),'9007199254740993.00001')
    def test_12_nan(self): self.reject('NaN','NONFINITE_NUMBER')
    def test_13_infinity(self): self.reject('Infinity','NONFINITE_NUMBER')
    def test_14_duplicate(self): self.reject('{"x":1,"x":2}','DUPLICATE_KEY')
    def test_15_escaped_duplicate(self): self.reject('{"x":1,"\\u0078":2}','DUPLICATE_KEY')
    def test_16_unicode_surrogate(self): self.reject('"\\ud800"','INVALID_UNICODE')
    def test_17_unicode_key(self): self.reject('{"\\udfff":0}','INVALID_UNICODE')
    def test_18_utf8(self): self.reject(b'"\xff"','INVALID_JSON')
    def test_19_token_limit(self): self.reject('0.'+'0'*127+'1','NUMBER_TOKEN_LIMIT')
    def test_20_wire_bytes(self):
        with self.assertRaisesRegex(WireError,'^WIRE_BYTES$'): read_wire('"abc"',4)
    def test_21_canonical_empty(self): self.assertEqual(canonical_submission('{}'),b'{"datasets":[],"parameters":{}}')
    def test_22_canonical_order(self):
        a='{"parameters":{"z":1.0,"a":0.10},"datasets":[]}'
        b='{"datasets":[],"parameters":{"a":1e-1,"z":1}}'
        self.assertEqual(canonical_submission(a),b'{"datasets":[],"parameters":{"a":1e-1,"z":1}}')
        self.assertEqual(submission_digest(a),submission_digest(b))
    def test_23_canonical_zero(self): self.assertEqual(submission_digest('{"parameters":{"x":-0.0}}'),submission_digest('{"parameters":{"x":0}}'))
    def test_24_array_order(self): self.assertNotEqual(submission_digest('{"parameters":{"x":[1,2]}}'),submission_digest('{"parameters":{"x":[2,1]}}'))
    def test_25_bool_number(self): self.assertNotEqual(submission_digest('{"parameters":{"x":true}}'),submission_digest('{"parameters":{"x":1}}'))
    def test_26_string_number(self): self.assertNotEqual(submission_digest('{"parameters":{"x":"1.00"}}'),submission_digest('{"parameters":{"x":1}}'))
    def test_27_explicit_profile(self): self.assertNotEqual(submission_digest('{}'),submission_digest('{"resourceProfileId":"standard"}'))
    def test_28_unicode_values(self): self.assertNotEqual(submission_digest('{"parameters":{"x":"é"}}'),submission_digest('{"parameters":{"x":"e\\u0301"}}'))
    def test_29_unicode_escaping(self): self.assertEqual(submission_digest('{"parameters":{"x":"🐍"}}'),submission_digest('{"parameters":{"x":"\\ud83d\\udc0d"}}'))
    def test_30_replay_empty_defaults(self):
        c=Coordinator(); intent=fixture('submission-minimal'); spec=fixture('specification-script')
        eid=c.submit('player-a','k',intent,spec)
        intent.update(parameters={},datasets=[])
        self.assertEqual(c.submit('player-a','k',validated('submission-minimal',intent),spec),eid)
        self.assertEqual(len(c.executions),1)
    def test_31_replay_explicit_profile_conflict(self):
        c=Coordinator(); intent=fixture('submission-minimal'); spec=fixture('specification-script')
        c.submit('player-a','k',intent,spec); intent['resourceProfileId']='standard'
        with self.assertRaisesRegex(Rejected,'^IDEMPOTENCY_CONFLICT$'):c.submit('player-a','k',intent,spec)
    def test_32_schema_submission_range(self):
        v=fixture('submission-minimal');v['parameters']={'n':9007199254740992}
        self.assertFalse(validators[manifest['submission-minimal.json']].is_valid(v))
    def test_33_schema_user_metric_range(self):
        v=fixture('b-user-results');v['metrics'][0]['value']=9007199254740992
        self.assertFalse(validators[manifest['b-user-results.json']].is_valid(v))
    def test_34_schema_public_metric_range(self):
        v=fixture('b-result-rich');v['structuredResults']['metrics'][0]['value']=9007199254740992
        self.assertFalse(validators[manifest['b-result-rich.json']].is_valid(v))
    def test_35_path_casefold(self): self.assertEqual(path('src/Straße.py'),path('src/STRASSE.PY'))
    def test_36_path_nfc(self):
        with self.assertRaisesRegex(SemanticError,'^PATH_NORMALIZATION$'):path('src/e\u0301.py')
    def test_37_exact_time_order(self): self.assertLess(dt('2026-11-30T17:00:04.123456789123456780Z'),dt('2026-11-30T17:00:04.123456789123456781Z'))
    def test_38_all_compatibility_inputs(self):
        cases,_=load_cases();self.assertEqual(len(cases),69)
        for case in cases:read_wire(case['payload'])
    def test_39_golden_digest(self):
        self.assertEqual(submission_digest('{"parameters":{"a":1}}'), 'sha256:8575941bacb2836db071fc2e48a1afb74cbd63df7d3136434df53bb2ab4bfd50')

if __name__=='__main__':unittest.main()
