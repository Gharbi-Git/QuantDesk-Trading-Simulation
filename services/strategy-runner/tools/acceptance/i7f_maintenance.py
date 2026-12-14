"""Trusted worker maintenance adapter. Never invoked by a researcher.
The adapter keeps the existing W8 administrator and its receipt rules; it only
supplies the image's Docker CLI path and one explicitly armed failure boundary.
"""
import json
import os
from pathlib import Path
import sys

TOOLS = Path('/repo/services/strategy-runner/tools/worker')
CONTROL = Path('/i7f-control')

def interrupt_before_prepare(admin, control, state, digest, operation, volume, docker):
    arm = control / 'arm.json'
    if operation != 'prepare' or not arm.exists():
        return False
    record = json.loads(arm.read_text(encoding='ascii'))
    if record != {'digest': digest, 'boundary': 'unpublished-before-helper'}:
        raise ValueError('unexpected interruption arm')
    if (control / 'interrupted.json').exists():
        raise ValueError('interruption evidence already exists')
    if volume != 'quantdesk-m05-env-' + digest[7:] or not docker.volume(volume) or docker.consumers(volume):
        raise ValueError('unpublished volume boundary not verified')
    if (state / digest[7:] / 'receipt.json').exists() or admin.digest_bytes(admin.read(state / digest[7:] / 'lock.json')) != digest:
        raise ValueError('interruption boundary has unexpected receipt/lock')
    # Atomic rename: exactly one injection, retained evidence, no false receipt.
    arm.rename(control / 'interrupted.json')
    return True


def main():
    os.environ['PATH'] = '/usr/local/bin:/usr/bin:/bin'
    sys.path.insert(0, str(TOOLS))
    import cache_maintenance as maintenance
    admin = maintenance.admin
    if len(sys.argv) != 6 or sys.argv[4] != '--only' or sys.argv[3] != sys.argv[5]:
        raise ValueError('single selected registered digest required')
    cfg = admin.load_json(admin.read(Path(sys.argv[1])))
    state, entries, evictions = maintenance.plan(cfg, {sys.argv[3]}, sys.argv[5])
    selected = sys.argv[5]
    original = admin.helper
    def helper(docker, image, job, wheelhouse, operation, volume=None, manifest=None):
        if interrupt_before_prepare(admin, CONTROL, state, selected, operation, volume, docker):
            raise ValueError('I7F injected interruption at unpublished volume boundary')
        return original(docker, image, job, wheelhouse, operation, volume, manifest)
    admin.helper = helper
    maintenance.maintain(admin.Docker('unix:///var/run/docker.sock'), state, entries, evictions, sys.argv[2])
    print('M05_W_STARTUP_CACHE_MAINTENANCE_OK')

if __name__ == '__main__':
    try:
        main()
    except Exception as exc:
        print('I7F_MAINTENANCE_FAILED: ' + type(exc).__name__, file=sys.stderr)
        sys.exit(1)
