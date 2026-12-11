"""Verify the shared C# compatibility fixture against the existing QEC oracle.
All facts in this file are synthetic test data, not runtime evidence.
"""
import json
import unittest
from test_qec_terminal import ROOT, VALIDATOR
from qec_terminal import batch
from qec_semantics import terminal_report


class SharedTerminalFixtures(unittest.TestCase):
    def test_shared_csharp_reference_batches(self):
        path = ROOT / 'contracts/fixtures/worker-private/v1/terminal-mapping.json'
        cases = json.loads(path.read_text(encoding='utf-8'))
        self.assertEqual(len(cases), 10)
        for case in cases:
            with self.subTest(case=case['name']):
                actual = batch(case['evidence'], case['facts'])
                self.assertEqual(actual, case['expected'])
                for report in actual:
                    VALIDATOR.validate(report)
                terminal_report(actual[-1])


if __name__ == '__main__':
    unittest.main()
