import ssl
import unittest
import urllib.error
from https_bridge import failure_exit_code


class BridgeDiagnosticTests(unittest.TestCase):
    def test_http_status_categories(self):
        for status, category in {400: 40, 401: 41, 403: 43, 409: 49, 429: 44, 503: 53, 500: 50, 302: 50}.items():
            with self.subTest(status=status):
                self.assertEqual(failure_exit_code(urllib.error.HTTPError('https://example.invalid', status, 'untrusted body', {}, None)), category)

    def test_timeouts(self):
        self.assertEqual(failure_exit_code(TimeoutError('private detail')), 60)
        self.assertEqual(failure_exit_code(urllib.error.URLError(TimeoutError('private detail'))), 60)

    def test_tls_errors(self):
        self.assertEqual(failure_exit_code(ssl.SSLError('private detail')), 61)
        self.assertEqual(failure_exit_code(urllib.error.URLError(ssl.SSLError('private detail'))), 61)

    def test_io_and_invalid_data(self):
        self.assertEqual(failure_exit_code(OSError('private detail')), 62)
        self.assertEqual(failure_exit_code(ValueError('private detail')), 63)
        self.assertEqual(failure_exit_code(KeyError('private detail')), 63)

    def test_unknown_error(self):
        self.assertEqual(failure_exit_code(RuntimeError('private detail')), 1)


if __name__ == '__main__':
    unittest.main()
