"""Trusted one-request private coordinator bridge; never in researcher sandbox.
The Phase 9 backend must implement and authenticate the adapter contract.
No redirects or proxy configuration. No request or response logging.
"""
import json
import socket
import urllib.error
import ssl
import sys
import urllib.request
import urllib.parse
from pathlib import Path

MAX_BYTES = 24 * 1024 * 1024

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None

def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("duplicate response property")
        result[key] = value
    return result

def main():
    if len(sys.argv) != 2:
        raise ValueError("expected administrator config path")
    cfg = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
    if set(cfg) - {"endpoint", "tokenFile", "caFile"} or not {"endpoint", "tokenFile"} <= set(cfg):
        raise ValueError("invalid configuration")
    url = urllib.parse.urlsplit(cfg["endpoint"])
    if url.scheme != "https" or not url.hostname or url.username or url.password or url.fragment or url.query:
        raise ValueError("HTTPS endpoint required")
    token_path = Path(cfg["tokenFile"])
    if not token_path.is_absolute() or token_path.is_symlink() or token_path.stat().st_mode & 0o077:
        raise ValueError("private credential file required")
    with token_path.open("rb") as stream:
        token = stream.read(8193).decode("ascii").strip()
    if not token or len(token) > 8192 or any(not 33 <= ord(c) <= 126 for c in token):
        raise ValueError("invalid token")
    data = sys.stdin.buffer.read(MAX_BYTES + 1)
    if len(data) > MAX_BYTES:
        raise ValueError("oversized request")
    context = ssl.create_default_context(cafile=cfg.get("caFile"))
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect(), urllib.request.HTTPSHandler(context=context))
    request = urllib.request.Request(cfg["endpoint"], data=data, headers={"Authorization": "Bearer " + token, "Content-Type": "application/json", "Accept": "application/json"}, method="POST")
    with opener.open(request, timeout=4) as response:
        if response.status != 200 or response.headers.get_content_type() != "application/json":
            raise ValueError("invalid coordinator response")
        result = response.read(MAX_BYTES + 1)
    if len(result) > MAX_BYTES:
        raise ValueError("oversized response")
    json.loads(result, object_pairs_hook=unique_object)
    sys.stdout.buffer.write(result)

def failure_exit_code(error):
    """Return only a fixed diagnostic category, never an error message or URL."""
    if isinstance(error, urllib.error.HTTPError):
        return {400: 40, 401: 41, 403: 43, 409: 49, 429: 44, 503: 53}.get(error.code, 50)
    if isinstance(error, urllib.error.URLError):
        error = error.reason
    if isinstance(error, (TimeoutError, socket.timeout)):
        return 60
    if isinstance(error, ssl.SSLError):
        return 61
    if isinstance(error, OSError):
        return 62
    if isinstance(error, (ValueError, TypeError, KeyError)):
        return 63
    return 1

if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        # Only a fixed exit code crosses the trusted bridge boundary.
        sys.exit(failure_exit_code(error))
