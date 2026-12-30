"""Trusted startup-only maintenance over Phase D. Linux host, no researchers.
The caller holds the worker host lock and has verified idle attempt inventory.
Do not run directly alongside a worker or any acceptance suite.
"""
import argparse
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'dependencies'))
import cache_admin as admin


def trusted_path(value):
    if not isinstance(value, str) or not Path(value).is_absolute():
        raise ValueError('absolute trusted path required')
    return Path(value)


def verify_idle(docker):
    for args in [
        ('container', 'ls', '--all', '--quiet', '--no-trunc', '--filter', 'label=io.quantdesk.execution'),
        ('volume', 'ls', '--quiet', '--filter', 'label=io.quantdesk.execution'),
        ('container', 'ls', '--all', '--quiet', '--no-trunc', '--filter', 'name=quantdesk-m05-dependency-helper-'),
        ('container', 'ls', '--all', '--quiet', '--no-trunc', '--filter', 'name=quantdesk-m05-dependency-smoke-'),
    ]:
        if docker.run(*args).strip():
            raise ValueError('unreconciled resources; maintenance denied')
    if any(p.is_dir() for p in Path('/sys/fs/cgroup/quantdesk/m05').iterdir()):
        raise ValueError('unreconciled cgroup; maintenance denied')


def plan(cfg, registered, selected=None):
    if set(cfg) != {'stateDir', 'cacheSlots', 'prepare', 'evict'}:
        raise ValueError('invalid maintenance configuration')
    state = trusted_path(cfg['stateDir'])
    slots = cfg['cacheSlots']
    if type(slots) is not int or not 1 <= slots <= 32:
        raise ValueError('invalid cache capacity')
    entries, evictions = cfg['prepare'], cfg['evict']
    if not isinstance(entries, list) or not isinstance(evictions, list) or len(entries) > (64 if selected is not None else slots) or len(evictions) > 32:
        raise ValueError('maintenance plan exceeds bound')
    if any(not isinstance(d, str) or not admin.DIGEST.fullmatch(d) or (d in registered and selected is None) for d in evictions) or len(set(evictions)) != len(evictions):
        raise ValueError('cannot evict registered or ambiguous environment')
    seen = set()
    result = []
    for entry in entries:
        if set(entry) != {'digest', 'imageId', 'wheelhouse', 'catalog', 'request', 'lock', 'recoverUnpublished'}:
            raise ValueError('invalid prepare entry')
        digest = entry['digest']
        if digest not in registered or not admin.DIGEST.fullmatch(digest) or digest in seen or not admin.DIGEST.fullmatch(entry['imageId']) or type(entry['recoverUnpublished']) is not bool:
            raise ValueError('unregistered or ambiguous preparation')
        seen.add(digest)
        lock = trusted_path(entry['lock'])
        raw = admin.read(lock)
        if admin.digest_bytes(raw) != digest or admin.load_json(raw)['imageId'] != entry['imageId']:
            raise ValueError('approved lock identity mismatch')
        args = argparse.Namespace(image=entry['imageId'], wheelhouse=trusted_path(entry['wheelhouse']), catalog=trusted_path(entry['catalog']), request=trusted_path(entry['request']), lock=lock, cache_slots=slots)
        result.append((digest, entry['recoverUnpublished'], args))
    if selected is not None:
        if selected not in seen:
            raise ValueError('requested environment missing from trusted plan')
        # An explicit idle eviction may target a different registered environment.
        # Only permit this if it is also reproducible from the approved plan.
        if any(d in registered and d not in seen for d in evictions):
            raise ValueError('registered eviction cannot be reconstructed')
        result = [entry for entry in result if entry[0] == selected]
        evictions = [d for d in evictions if d != selected]
    return state, result, evictions


def maintain(docker, state, entries, evictions, engine):
    with admin.exclusive(state):
        if docker.engine() != engine:
            raise ValueError('trusted engine mismatch')
        verify_idle(docker)
        for digest in evictions:
            # A never-prepared candidate has no retained lock or Docker volume.
            # Existing or uncertain objects must use the exact D eviction path.
            if not (state / digest[7:] / 'lock.json').exists() and docker.volume('quantdesk-m05-env-' + digest[7:]) is None:
                if docker.consumers('quantdesk-m05-env-' + digest[7:]):
                    raise ValueError('unexpected cache consumer')
                continue
            admin.evict(argparse.Namespace(digest=digest), docker, state)
        for digest, recover, args in entries:
            volume = 'quantdesk-m05-env-' + digest[7:]
            directory = state / digest[7:]
            if docker.volume(volume) is not None and not (directory / 'receipt.json').exists():
                if not recover:
                    raise ValueError('unpublished cache requires explicit maintenance authorization')
                # The existing administrator verifies retained lock, exact labels,
                # no consumers, and independent absence; never force-removes.
                admin.evict(argparse.Namespace(digest=digest), docker, state)
            result = admin.prepare(args, docker, state)
            if result['digest'] != digest:
                raise ValueError('prepared digest substitution')
        verify_idle(docker)


def main():
    if len(sys.argv) < 3 or len(sys.argv) > 69:
        raise ValueError('expected trusted plan, engine and registered digests')
    cfg = admin.load_json(admin.read(trusted_path(sys.argv[1])))
    args = sys.argv[3:]
    selected = None
    if '--only' in args:
        if len(args) < 2 or args[-2] != '--only' or args.count('--only') != 1:
            raise ValueError('invalid maintenance selection')
        selected = args[-1]
        args = args[:-2]
    state, entries, evictions = plan(cfg, set(args), selected)
    maintain(admin.Docker('unix:///var/run/docker.sock'), state, entries, evictions, sys.argv[2])
    print('M05_W_STARTUP_CACHE_MAINTENANCE_OK')


if __name__ == '__main__':
    try:
        main()
    except Exception as exc:
        print('CACHE_MAINTENANCE_FAILED: ' + str(exc)[:1024], file=sys.stderr)
        sys.exit(1)
