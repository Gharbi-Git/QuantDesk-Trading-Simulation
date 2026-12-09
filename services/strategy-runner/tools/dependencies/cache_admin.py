"""Phase D trusted local environment administrator (Python 3.10+).
Only approved, offline wheel artifacts are accepted. Run on a trusted host
with Docker access, never from a researcher sandbox or web request handler.
"""
import argparse
import contextlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import uuid

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'src' / 'runtime'))
from dependency_integrity import canonical_json, digest_bytes, load_json

PURPOSE = 'm05-dependency-environment'
DIGEST = re.compile(r'sha256:[0-9a-f]{64}\Z')
MAX_LOCK = 256 * 1024
MAX_RESPONSE = 512 * 1024


def read(path, limit=MAX_LOCK):
    with path.open('rb') as stream:
        data = stream.read(limit + 1)
    if len(data) > limit:
        raise ValueError('oversized trusted input')
    return data


def atomic(path, data):
    # Publication is the final operation, never a marker created before verification.
    temp = path.with_name(path.name + '.' + uuid.uuid4().hex + '.tmp')
    with temp.open('xb') as file:
        file.write(data)
        file.flush()
        os.fsync(file.fileno())
    os.replace(temp, path)


@contextlib.contextmanager
def exclusive(state):
    state.mkdir(parents=True, exist_ok=True)
    lock = state / '.admin-lock'
    # A stale lock intentionally requires manual, trusted recovery. Do not infer
    # abandonment from age. One canonical state directory per engine is required.
    deadline = time.monotonic() + 300
    while True:
        try:
            lock.mkdir()
            break
        except FileExistsError as exc:
            if time.monotonic() >= deadline:
                raise ValueError(f'cache administrator lock exists: {lock}; do not break it without verifying owner absence') from exc
            time.sleep(0.25)
    try:
        atomic(lock / 'owner.json', canonical_json({'pid': os.getpid(), 'created': int(time.time())}))
        yield
    finally:
        # A timeout can leave a Docker helper; resources remain unpublished and
        # are protected by the daemon consumer checks and deterministic names.
        (lock / 'owner.json').unlink(missing_ok=True)
        lock.rmdir()


class Docker:
    def __init__(self, host):
        if host not in ('npipe:////./pipe/dockerDesktopLinuxEngine', 'unix:///var/run/docker.sock'):
            raise ValueError('only the explicitly trusted local engine is supported')
        self.host = host

    def run(self, *args, timeout=30):
        command = ['docker', '--host', self.host, *args]
        # Concurrent bounded drains prevent a helper or client from growing the
        # trusted host's memory or disk. Unknown daemon-side mutations are not retried.
        child = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        buffers = [bytearray(), bytearray()]
        overflow = threading.Event()
        def drain(stream, destination, limit):
            while True:
                chunk = stream.read(16384)
                if not chunk:
                    return
                remaining = limit - len(destination)
                destination.extend(chunk[:max(0, remaining)])
                if len(chunk) > remaining:
                    overflow.set()
                    return
        threads = [threading.Thread(target=drain, args=(child.stdout, buffers[0], MAX_RESPONSE), daemon=True),
                   threading.Thread(target=drain, args=(child.stderr, buffers[1], 16384), daemon=True)]
        for thread in threads:
            thread.start()
        deadline = time.monotonic() + timeout
        try:
            while child.poll() is None:
                if overflow.is_set() or time.monotonic() >= deadline:
                    child.kill()
                    child.wait(timeout=5)
                    raise ValueError(f'Docker client output or deadline exceeded: {args[:2]}; daemon resources require inspection')
                time.sleep(0.02)
            for thread in threads:
                thread.join(timeout=max(0, min(5, deadline - time.monotonic())))
            if any(thread.is_alive() for thread in threads) or overflow.is_set() or child.returncode:
                error = bytes(buffers[1]).decode('utf-8', 'replace')[:1024]
                raise ValueError(f'Docker operation {args[:2]} failed ({child.returncode}): {error}')
            return bytes(buffers[0])
        finally:
            if child.poll() is None:
                child.kill()
                child.wait(timeout=5)
            # Threads own their pipes while draining. Normal exit guarantees EOF.
            for thread, stream in zip(threads, (child.stdout, child.stderr)):
                if not thread.is_alive():
                    stream.close()

    def document(self, *args):
        return load_json(self.run(*args))

    def engine(self):
        result = self.run('info', '--format', '{{.ID}}').decode().strip()
        if not re.fullmatch(r'[A-Za-z0-9._+!\-]{1,128}', result):
            raise ValueError('invalid trusted engine ID')
        return result

    def volume(self, name):
        names = self.run('volume', 'ls', '--filter', f'name={name}', '--format', '{{.Name}}').decode().splitlines()
        if not names:
            return None
        if names != [name]:
            raise ValueError('ambiguous volume name')
        return self.document('volume', 'inspect', '--format', '{{json .}}', name)

    def consumers(self, name):
        return self.run('container', 'ls', '--all', '--no-trunc', '--quiet', '--filter', f'volume={name}').decode().splitlines()


def labels(lock_digest, image_id, engine):
    return {'io.quantdesk.purpose': PURPOSE, 'io.quantdesk.engine': engine,
            'io.quantdesk.environment.digest': lock_digest, 'io.quantdesk.runtime.image': image_id}


def assert_volume(document, name, expected):
    if (not document or document.get('Name') != name or document.get('Driver') != 'local'
            or document.get('Scope') != 'local' or document.get('Labels') != expected
            or document.get('Options') not in (None, {})):
        raise ValueError('environment volume identity or driver mismatch')


def bind(path, target):
    value = str(path.resolve(strict=True))
    if any(c in value for c in (',', '\n', '\r', '"')):
        raise ValueError('unsupported trusted bind path')
    return f'type=bind,source={value},target={target},readonly'


def helper(docker, image, job, wheelhouse, operation, volume=None, manifest=None):
    # Explicitly bounded temporary preparation resources. Never mount the
    # Docker socket or a researcher project into the helper.
    name = 'quantdesk-m05-dependency-helper-' + uuid.uuid4().hex
    args = ['run', '--rm', '--pull=never', '--name', name, '--network=none', '--read-only',
            '--cap-drop=ALL', '--security-opt=no-new-privileges=true', '--user=0:0',
            '--ipc=private', '--cgroupns=private', '--restart=no', '--log-driver=none',
            '--cpus=2', '--memory=3g', '--memory-swap=3g', '--pids-limit=64',
            '--tmpfs', '/scratch:rw,nosuid,nodev,noexec,size=1536m,nr_inodes=100000,mode=0700',
            '--mount', bind(job / 'helper', '/helper'), '--mount', bind(job, '/job'),
            '--mount', bind(wheelhouse, '/wheels')]
    if volume:
        args += ['--mount', f'type=volume,source={volume},target=/environment,volume-nocopy' + (',readonly' if operation == 'verify' else '')]
    args += ['--entrypoint', '/usr/local/bin/python3', image, '-I', '-S', '-B', '-u',
             '/helper/dependency_helper.py', operation, image]
    if manifest:
        args += [manifest]
    print(f'HELPER={name} OPERATION={operation}', file=sys.stderr, flush=True)
    return docker.run(*args, timeout=240).strip()


def smoke_imports(docker, image, volume, request):
    imports = request.get('smokeImports', [])
    if (not isinstance(imports, list) or len(imports) > 32 or len(set(imports)) != len(imports)
            or any(not isinstance(name, str) or not re.fullmatch(r'[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*', name) or len(name) > 128 for name in imports)):
        raise ValueError('invalid trusted smoke-import configuration')
    if not imports:
        # Generic locks may omit package-specific import probes. Do not claim a
        # numerical environment has passed until the native acceptance executes it.
        return
    name = 'quantdesk-m05-dependency-smoke-' + uuid.uuid4().hex
    print(f'HELPER={name} OPERATION=smoke', file=sys.stderr, flush=True)
    code = Path(__file__).with_name('smoke_probe.py').read_text(encoding='utf-8')
    output = docker.run('run', '--rm', '--pull=never', '--name', name, '--network=none', '--read-only',
                        '--cap-drop=ALL', '--security-opt=no-new-privileges=true', '--user=65532:65532',
                        '--ipc=private', '--cgroupns=private', '--restart=no', '--log-driver=none',
                        '--cpus=1', '--memory=1g', '--memory-swap=1g', '--pids-limit=32',
                        '--tmpfs', '/scratch:rw,nosuid,nodev,noexec,size=32m,nr_inodes=512,uid=65532,gid=65532,mode=0700',
                        '--mount', f'type=volume,source={volume},target=/environment,readonly,volume-nocopy',
                        '--entrypoint', '/usr/local/bin/python3', image, '-I', '-S', '-B', '-u', '-c', code, *imports, timeout=60).strip()
    if output != b'M05_D_SMOKE_IMPORTS_OK':
        raise ValueError('smoke import verification failed')


def validate_lock(raw, image, python, architecture):
    value = load_json(raw)
    if (len(raw) > MAX_LOCK or canonical_json(value) != raw or set(value) != {'policy', 'imageId', 'pythonVersion', 'architecture', 'wheels'}
            or value['policy'] != 'wheel-only-v1' or value['imageId'] != image
            or value['pythonVersion'] != python or value['architecture'] != architecture
            or not isinstance(value['wheels'], list) or not 1 <= len(value['wheels']) <= 64):
        raise ValueError('resolved lock or runtime mismatch')
    return value


def prepare(args, docker, state):
    engine = docker.engine()
    runtime = docker.document('image', 'inspect', '--format', '{{json .}}', args.image)
    image = runtime['Id']
    if not DIGEST.fullmatch(image) or runtime['Os'] != 'linux' or runtime['Architecture'] not in ('amd64', 'arm64'):
        raise ValueError('unsupported trusted runtime image')
    if runtime['Config']['Labels'].get('io.quantdesk.environment.id') != 'python-core' or runtime['Config']['Labels'].get('io.quantdesk.environment.version') != '0.1.0':
        raise ValueError('not the approved core runtime image')
    python = next(v.split('=', 1)[1] for v in runtime['Config']['Env'] if v.startswith('PYTHON_VERSION='))
    if not re.fullmatch(r'3\.12\.(0|[1-9][0-9]*)', python):
        raise ValueError('unsupported runtime Python version')
    architecture = runtime['Architecture']
    wheelhouse = args.wheelhouse.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix='qd-dependency-', dir=state) as temporary:
        job = Path(temporary)
        (job / 'helper').mkdir()
        shutil.copyfile(Path(__file__).with_name('dependency_helper.py'), job / 'helper' / 'dependency_helper.py')
        shutil.copyfile(Path(__file__).resolve().parents[2] / 'src/runtime/dependency_integrity.py', job / 'helper' / 'dependency_integrity.py')
        (job / 'catalog.json').write_bytes(read(args.catalog))
        request_bytes = read(args.request)
        request = load_json(request_bytes)
        (job / 'request.json').write_bytes(request_bytes)
        raw = read(args.lock) if args.lock else helper(docker, image, job, wheelhouse, 'resolve')
        validate_lock(raw, image, python, architecture)
        lock_digest = digest_bytes(raw)
        name = 'quantdesk-m05-env-' + lock_digest[7:]
        expected = labels(lock_digest, image, engine)
        directory = state / lock_digest[7:]
        directory.mkdir(exist_ok=True)
        print(f'ENVIRONMENT={lock_digest} VOLUME={name}', file=sys.stderr, flush=True)
        (job / 'lock.json').write_bytes(raw)
        receipt_path = directory / 'receipt.json'
        lock_path = directory / 'lock.json'
        existing = docker.volume(name)
        if receipt_path.exists():
            receipt = load_json(read(receipt_path, 4096))
            if set(receipt) != {'engineId', 'lockDigest', 'manifestDigest', 'volume'} or receipt['engineId'] != engine or receipt['lockDigest'] != lock_digest or receipt['volume'] != name or not DIGEST.fullmatch(receipt['manifestDigest']) or read(lock_path) != raw:
                raise ValueError('cached receipt conflicts with trusted lock')
            assert_volume(existing, name, expected)
            marker = helper(docker, image, job, wheelhouse, 'verify', name, receipt['manifestDigest'])
            if marker != b'M05_D_VERIFIED_ENVIRONMENT':
                raise ValueError('cache verification failed')
            smoke_imports(docker, image, name, request)
            status = 'HIT'
        else:
            if existing is not None:
                raise ValueError('unpublished environment volume retained; explicit reconciliation required')
            all_volumes = docker.run('volume', 'ls', '--filter', f'label=io.quantdesk.purpose={PURPOSE}', '--format', '{{.Name}}').decode().splitlines()
            # Conservative bound: each ready or incomplete slot reserves the full
            # per-environment budget (512 MiB + manifest/filesystem overhead).
            if len(all_volumes) >= args.cache_slots:
                raise ValueError('cache slot quota exhausted; evict an inactive verified environment')
            atomic(lock_path, raw)
            options = ['volume', 'create', '--driver', 'local']
            for key, value in expected.items():
                options += ['--label', f'{key}={value}']
            if docker.run(*options, name).decode().strip() != name:
                raise ValueError('uncertain environment volume creation')
            assert_volume(docker.volume(name), name, expected)
            manifest = helper(docker, image, job, wheelhouse, 'prepare', name).decode('ascii')
            if not DIGEST.fullmatch(manifest):
                raise ValueError('invalid preparation receipt')
            marker = helper(docker, image, job, wheelhouse, 'verify', name, manifest)
            if marker != b'M05_D_VERIFIED_ENVIRONMENT':
                raise ValueError('independent verification failed')
            smoke_imports(docker, image, name, request)
            assert_volume(docker.volume(name), name, expected)
            if docker.consumers(name):
                raise ValueError('unexpected consumer before publication')
            receipt = {'engineId': engine, 'lockDigest': lock_digest, 'manifestDigest': manifest, 'volume': name}
            atomic(receipt_path, canonical_json(receipt))
            status = 'PREPARED'
        atomic(directory / 'last-used.json', canonical_json({'unixSeconds': int(time.time())}))
        return {'status': status, 'lockPath': str(lock_path), 'receiptPath': str(receipt_path), 'volume': name, 'digest': lock_digest}


def evict(args, docker, state):
    if not DIGEST.fullmatch(args.digest):
        raise ValueError('exact environment digest required')
    directory = state / args.digest[7:]
    lock = read(directory / 'lock.json')
    if digest_bytes(lock) != args.digest:
        raise ValueError('lock identity mismatch')
    image = load_json(lock)['imageId']
    name = 'quantdesk-m05-env-' + args.digest[7:]
    existing = docker.volume(name)
    if existing is not None:
        assert_volume(existing, name, labels(args.digest, image, docker.engine()))
    if docker.consumers(name):
        raise ValueError('environment has Docker consumers; eviction denied')
    # Explicit admin operation only, with admissions suspended. Docker refuses
    # ordinary volume rm if another container acquired a consumer reference.
    if existing is not None and docker.run('volume', 'rm', name).decode().strip() != name:
        raise ValueError('volume removal response mismatch')
    if docker.volume(name) is not None or docker.consumers(name):
        raise ValueError('volume removal not independently verified')
    (directory / 'receipt.json').unlink(missing_ok=True)
    (directory / 'last-used.json').unlink(missing_ok=True)
    # Retain lock as reconstructible authoritative input; no recursive deletion.
    return {'status': 'EVICTED', 'digest': args.digest}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--docker-host', required=True)
    parser.add_argument('--state-dir', type=Path, required=True)
    operations = parser.add_subparsers(dest='operation', required=True)
    p = operations.add_parser('prepare')
    p.add_argument('--image', default='quantdesk-python-core:0.1.0')
    p.add_argument('--wheelhouse', type=Path, required=True)
    p.add_argument('--catalog', type=Path, required=True)
    p.add_argument('--request', type=Path, required=True)
    p.add_argument('--lock', type=Path)
    p.add_argument('--cache-slots', type=int, default=8, choices=range(1, 33))
    e = operations.add_parser('evict')
    e.add_argument('--digest', required=True)
    e.add_argument('--admissions-suspended', action='store_true', required=True)
    args = parser.parse_args()
    state = args.state_dir.resolve()
    docker = Docker(args.docker_host)
    with exclusive(state):
        result = prepare(args, docker, state) if args.operation == 'prepare' else evict(args, docker, state)
    print(canonical_json(result).decode('ascii'))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, StopIteration, subprocess.TimeoutExpired) as exc:
        print(f'DEPENDENCY_ADMIN_FAILURE: {str(exc)[:2048]}', file=sys.stderr)
        sys.exit(1)
