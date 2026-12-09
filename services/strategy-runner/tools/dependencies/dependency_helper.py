"""Trusted offline helper, invoked only in a bounded administrative container.
No Docker socket, no network, no researcher project mount. The only writable
persistent mount during installation is the new, empty environment volume.
"""
import importlib.metadata
import os
from pathlib import Path
import platform
import re
import shutil
import stat
import subprocess
import sys
import zipfile
from urllib.parse import unquote, urlparse

# -I -S is used for the helper, so add the trusted helper directory explicitly.
sys.path.insert(0, '/helper')
from dependency_integrity import (MAX_ENV_BYTES, MAX_ENV_ENTRIES, MAX_MANIFEST_BYTES,
                                  canonical_json, digest_bytes, file_digest, load_json,
                                  scan_tree, verify_tree)
# The pinned core runtime includes pip. Import its bundled packaging parser
# explicitly via its trusted installation directory (not the environment).
sys.path.append('/usr/local/lib/python3.12/site-packages')
from pip._vendor.packaging.requirements import Requirement
from pip._vendor.packaging.specifiers import SpecifierSet
from pip._vendor.packaging.tags import sys_tags
from pip._vendor.packaging.utils import canonicalize_name, parse_wheel_filename
from pip._vendor.packaging.version import Version

POLICY = 'wheel-only-v1'
MAX_LOCK = 256 * 1024
MAX_WHEELS = 64
MAX_CATALOG = 256
MAX_WHEEL_BYTES = 512 * 1024 * 1024
WORK = Path('/scratch')
JOB = Path('/job')
WHEELS = Path('/wheels')
ENV = Path('/environment')
DIGEST = re.compile(r'sha256:[0-9a-f]{64}\Z')
SAFE_FILE = re.compile(r'[A-Za-z0-9._+!\-]{1,240}\.whl\Z')
SAFE_IMPORT = re.compile(r'[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*\Z')


def read_document(path, maximum=MAX_LOCK):
    with path.open('rb') as stream:
        data = stream.read(maximum + 1)
    if len(data) > maximum:
        raise ValueError('oversized input document')
    return load_json(data)


def runtime(image_id):
    if not DIGEST.fullmatch(image_id) or sys.version_info[:2] != (3, 12):
        raise ValueError('unexpected Python runtime')
    arch = {'x86_64': 'amd64', 'aarch64': 'arm64'}.get(platform.machine())
    if arch is None:
        raise ValueError('unsupported architecture')
    return {'policy': POLICY, 'imageId': image_id, 'pythonVersion': platform.python_version(), 'architecture': arch}


def approved_catalog():
    doc = read_document(JOB / 'catalog.json')
    if set(doc) != {'schema', 'wheels'} or doc['schema'] != 1 or not isinstance(doc['wheels'], list) or not 1 <= len(doc['wheels']) <= MAX_CATALOG:
        raise ValueError('invalid approved catalog')
    result = {}
    total = 0
    supported = set(sys_tags())
    for entry in doc['wheels']:
        if set(entry) != {'filename', 'sha256', 'status'} or entry['status'] not in ('approved', 'revoked'):
            raise ValueError('invalid catalog entry')
        filename = entry['filename']
        if not isinstance(filename, str) or not SAFE_FILE.fullmatch(filename) or not DIGEST.fullmatch(entry['sha256']) or filename in result:
            raise ValueError('invalid or duplicate wheel identity')
        name, version, _, tags = parse_wheel_filename(filename)
        result[filename] = {**entry, 'name': name, 'version': str(version), 'compatible': bool(tags & supported)}
        if entry['status'] == 'approved' and tags & supported:
            path = WHEELS / filename
            info = path.lstat()
            if not stat.S_ISREG(info.st_mode) or info.st_size > MAX_WHEEL_BYTES:
                raise ValueError('invalid wheel file')
            total += info.st_size
            if total > MAX_WHEEL_BYTES or file_digest(path, info.st_size) != entry['sha256']:
                raise ValueError('wheel hash or artifact budget mismatch')
    return result


def parse_requirement(text):
    if not isinstance(text, str) or not 1 <= len(text) <= 256 or not text.isascii():
        raise ValueError('invalid requirement length')
    requirement = Requirement(text)
    if requirement.url or requirement.extras or requirement.marker or any(spec.operator == '===' for spec in requirement.specifier):
        raise ValueError('URLs, extras, markers and arbitrary equality are not supported in requests')
    return requirement


def request_requirements():
    doc = read_document(JOB / 'request.json')
    if not isinstance(doc, dict) or set(doc) not in ({'requirements'}, {'requirements', 'smokeImports'}) or not isinstance(doc['requirements'], list) or not 1 <= len(doc['requirements']) <= MAX_WHEELS:
        raise ValueError('invalid dependency request')
    reqs = [parse_requirement(value) for value in doc['requirements']]
    if len({canonicalize_name(req.name) for req in reqs}) != len(reqs):
        raise ValueError('duplicate requested package')
    return sorted(reqs, key=lambda req: canonicalize_name(req.name))


def pip_run(args):
    env = dict(os.environ, PIP_CONFIG_FILE=os.devnull, HOME=str(WORK), TMPDIR=str(WORK),
               PIP_NO_INDEX='1', PIP_DISABLE_PIP_VERSION_CHECK='1')
    # Bound logs by the dedicated scratch tmpfs; never publish raw pip output.
    with (WORK / 'pip.log').open('wb') as output:
        result = subprocess.run([sys.executable, '-I', '-B', '-m', 'pip', '--isolated',
                                 '--disable-pip-version-check', '--no-cache-dir', *args],
                                env=env, stdin=subprocess.DEVNULL, stdout=output,
                                stderr=subprocess.STDOUT, timeout=180, check=False)
    if result.returncode:
        raise ValueError(f'offline pip operation failed (exit {result.returncode}); review catalog compatibility')


def candidate_directory(catalog, selected=None):
    directory = WORK / 'candidates'
    directory.mkdir(mode=0o700)
    for filename, entry in catalog.items():
        if entry['status'] == 'approved' and entry['compatible'] and (selected is None or filename in selected):
            (directory / filename).symlink_to(WHEELS / filename)
    return directory


def locked_entry(entry):
    return {key: entry[key] for key in ('name', 'version', 'filename', 'sha256')}


def validate_wheel_archive(path):
    # Validate the selected archive's structure before pip extracts it.
    # The approved hash is verified separately; these checks are defense in depth.
    names = set()
    total = 0
    with zipfile.ZipFile(path) as archive:
        for info in archive.infolist():
            name = info.filename
            stripped = name.rstrip('/')
            pieces = stripped.split('/')
            mode = info.external_attr >> 16
            if (not stripped or name.startswith('/') or '\\' in name or ':' in name or '\x00' in name
                    or any(part in ('', '.', '..') for part in pieces) or len(name.encode('utf-8')) > 1024
                    or len(pieces) > 32 or name in names or info.flag_bits & 1
                    or stat.S_IFMT(mode) not in (0, stat.S_IFREG, stat.S_IFDIR)):
                raise ValueError('unsafe wheel archive entry')
            names.add(name)
            total += info.file_size
            lower = pieces[-1].lower()
            if lower.endswith(('.pth', '.egg-link', '.pyc', '.pyo')) or lower in ('sitecustomize.py', 'usercustomize.py'):
                raise ValueError('wheel startup hook or bytecode prohibited')
            if total > MAX_ENV_BYTES or len(names) > MAX_ENV_ENTRIES:
                raise ValueError('wheel expansion exceeds policy')
    return total


def resolve(image_id):
    catalog = approved_catalog()
    reqs = request_requirements()
    candidates = candidate_directory(catalog)
    pip_run(['install', '--dry-run', '--ignore-installed', '--report', str(WORK / 'resolution.json'),
             '--no-index', '--only-binary=:all:', '--find-links', str(candidates), *map(str, reqs)])
    report = read_document(WORK / 'resolution.json', 4 * 1024 * 1024)
    chosen = {}
    for item in report['install']:
        url = urlparse(item['download_info']['url'])
        if url.scheme != 'file' or url.netloc or url.query or url.fragment:
            raise ValueError('resolver selected non-local artifact')
        path = Path(unquote(url.path))
        entry = catalog.get(path.name)
        if (entry is None or entry['status'] != 'approved' or not entry['compatible']
                or path.resolve() != (WHEELS / path.name).resolve()
                or canonicalize_name(item['metadata']['name']) != entry['name']
                or str(Version(item['metadata']['version'])) != entry['version']
                or item['download_info']['archive_info'].get('hashes', {}).get('sha256') != entry['sha256'][7:]
                or entry['name'] in chosen):
            raise ValueError('resolver selected an unapproved or substituted distribution')
        chosen[entry['name']] = locked_entry(entry)
    lock = {**runtime(image_id), 'wheels': sorted(chosen.values(), key=lambda value: value['name'])}
    check_lock(lock, image_id, catalog, reqs)
    print(canonical_json(lock).decode('ascii'))


def check_lock(lock, image_id, catalog, reqs):
    identity = runtime(image_id)
    if set(lock) != {*identity, 'wheels'} or any(lock[key] != value for key, value in identity.items()):
        raise ValueError('lock runtime mismatch')
    wheels = lock['wheels']
    if not isinstance(wheels, list) or not 1 <= len(wheels) <= MAX_WHEELS or len(canonical_json(lock)) > MAX_LOCK:
        raise ValueError('invalid lock size')
    names = [wheel['name'] for wheel in wheels]
    if names != sorted(set(names)):
        raise ValueError('noncanonical lock order')
    for wheel in wheels:
        entry = catalog.get(wheel['filename'])
        if not entry or entry['status'] != 'approved' or not entry['compatible'] or wheel != locked_entry(entry):
            raise ValueError('lock contains unapproved artifact')
    versions = {wheel['name']: Version(wheel['version']) for wheel in wheels}
    for req in reqs:
        name = canonicalize_name(req.name)
        if name not in versions or not req.specifier.contains(versions[name], prereleases=True):
            raise ValueError('lock does not satisfy requested dependency')
    return wheels


def validate_distributions(site, lock, reqs):
    expected = {wheel['name']: wheel['version'] for wheel in lock['wheels']}
    actual = {}
    edges = {}
    for distribution in importlib.metadata.distributions(path=[str(site)]):
        name = canonicalize_name(distribution.metadata['Name'])
        if name in actual or name not in expected:
            raise ValueError('duplicate or unexpected installed distribution')
        actual[name] = str(Version(distribution.version))
        python = distribution.metadata.get('Requires-Python')
        if python and not SpecifierSet(python).contains(platform.python_version()):
            raise ValueError('installed distribution requires different Python')
        edges[name] = []
        for text in distribution.requires or ():
            req = Requirement(text)
            if req.marker is not None and not req.marker.evaluate({'extra': ''}):
                continue
            if req.url or req.extras:
                raise ValueError('active transitive URL or extra unsupported')
            dep = canonicalize_name(req.name)
            if dep not in expected or not req.specifier.contains(Version(expected[dep]), prereleases=True):
                raise ValueError('incomplete dependency closure')
            edges[name].append(dep)
    if actual != expected:
        raise ValueError('installed distribution set differs from lock')
    visited = set()
    pending = [canonicalize_name(req.name) for req in reqs]
    while pending:
        name = pending.pop()
        if name not in visited:
            visited.add(name)
            pending.extend(edges[name])
    if visited != set(expected):
        raise ValueError('lock contains distributions outside the requested closure')


def read_lock():
    path = JOB / 'lock.json'
    lock = read_document(path)
    raw = canonical_json(lock)
    if path.read_bytes() != raw:
        raise ValueError('lock is not canonical')
    return lock, digest_bytes(raw)


def prepare(image_id):
    if any(ENV.iterdir()):
        raise ValueError('environment volume is not empty; reconciliation required')
    catalog = approved_catalog()
    reqs = request_requirements()
    lock, lock_digest = read_lock()
    wheels = check_lock(lock, image_id, catalog, reqs)
    if sum(validate_wheel_archive(WHEELS / wheel['filename']) for wheel in wheels) > MAX_ENV_BYTES:
        raise ValueError('aggregate wheel expansion exceeds policy')
    candidates = candidate_directory(catalog, {wheel['filename'] for wheel in wheels})
    requirements = WORK / 'requirements.lock'
    requirements.write_text(''.join(f"{wheel['name']}=={wheel['version']} --hash={wheel['sha256']}\n" for wheel in wheels), encoding='ascii')
    # Install on bounded tmpfs, not directly into persistent storage.
    stage = WORK / 'tree'
    stage.mkdir(mode=0o700)
    site = stage / 'site-packages'
    pip_run(['install', '--no-index', '--only-binary=:all:', '--find-links', str(candidates),
             '--require-hashes', '--no-deps', '--no-compile', '--target', str(site), '-r', str(requirements)])
    validate_distributions(site, lock, reqs)
    entries = scan_tree(str(stage), sealed=False)
    manifest = canonical_json({'lockDigest': lock_digest, 'entries': entries})
    if len(manifest) > MAX_MANIFEST_BYTES:
        raise ValueError('manifest too large')
    # No publication until a separate read-only verifier succeeds. A failed
    # copy leaves an explicitly retained unpublished volume.
    shutil.copytree(site, ENV / 'site-packages')
    for directory, dirs, files in os.walk(ENV, topdown=False, followlinks=False):
        for filename in files:
            os.chmod(Path(directory) / filename, 0o444)
        for name in dirs:
            os.chmod(Path(directory) / name, 0o555)
    (ENV / 'manifest.json').write_bytes(manifest)
    os.chmod(ENV / 'manifest.json', 0o444)
    os.chmod(ENV, 0o555)
    manifest_digest = digest_bytes(manifest)
    verify_tree(str(ENV), lock_digest, manifest_digest, require_readonly=False)
    print(manifest_digest)


def verify(image_id, manifest_digest):
    catalog = approved_catalog()
    reqs = request_requirements()
    lock, lock_digest = read_lock()
    check_lock(lock, image_id, catalog, reqs)
    verify_tree(str(ENV), lock_digest, manifest_digest)
    validate_distributions(ENV / 'site-packages', lock, reqs)
    print('M05_D_VERIFIED_ENVIRONMENT')


def main():
    if len(sys.argv) < 3:
        raise ValueError('missing helper operation')
    op, image_id = sys.argv[1:3]
    if op == 'resolve' and len(sys.argv) == 3:
        resolve(image_id)
    elif op == 'prepare' and len(sys.argv) == 3:
        prepare(image_id)
    elif op == 'verify' and len(sys.argv) == 4 and DIGEST.fullmatch(sys.argv[3]):
        verify(image_id, sys.argv[3])
    else:
        raise ValueError('invalid helper operation')


if __name__ == '__main__':
    try:
        main()
    except (ValueError, OSError, KeyError, TypeError, subprocess.TimeoutExpired, zipfile.BadZipFile) as exc:
        print(f'DEPENDENCY_HELPER_FAILURE: {str(exc)[:512]}', file=sys.stderr)
        sys.exit(1)
