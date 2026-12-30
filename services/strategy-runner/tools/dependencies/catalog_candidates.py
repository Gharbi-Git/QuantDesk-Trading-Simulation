"""Inventory a manually acquired wheelhouse. All entries start revoked.
An administrator must review upstream provenance, hashes, versions, licenses,
compatibility and security advisories before changing status to approved.
"""
import argparse
import hashlib
import json
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('wheelhouse', type=Path)
parser.add_argument('output', type=Path)
args = parser.parse_args()
entries = []
for path in sorted(args.wheelhouse.glob('*.whl')):
    if path.is_symlink() or not path.is_file() or path.stat().st_size > 512 * 1024 * 1024:
        raise SystemExit(f'Invalid wheel: {path}')
    with path.open('rb') as stream:
        digest = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(chunk)
        sha = digest.hexdigest()
    entries.append({'filename': path.name, 'sha256': 'sha256:' + sha, 'status': 'revoked'})
if not entries or len(entries) > 256:
    raise SystemExit('Wheelhouse size is invalid')
with args.output.open('x', encoding='utf-8') as output:
    json.dump({'schema': 1, 'wheels': entries}, output, indent=2)
