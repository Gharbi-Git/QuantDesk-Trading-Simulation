"""TEST ONLY: discard authenticated renewal replies for exactly one armed attempt per case.
Exit 60 simulates the instrumented bridge socket-timeout category, not a real network delay.
Never mount into a research sandbox or use outside the disposable pilot.
"""
import io
import json
import os
from pathlib import Path
import runpy
import sys
from types import SimpleNamespace
import uuid

CONTROL = Path('/r6-control')
REAL = '/r6-real-bridge.py'
MAX = 24 * 1024 * 1024
MODES = {'transient': 1, 'persistent': 2}


def write_once(path, data):
    with path.open('x', encoding='ascii') as f:
        json.dump(data, f, sort_keys=True)
        f.flush()
        os.fsync(f.fileno())


def read(path):
    return json.loads(path.read_text(encoding='ascii'))


def decide(root, req, reply):
    if req.get('protocol') != 'qd-local-worker-v1':
        return False
    payload = req.get('payload', {})
    key = payload.get('key', payload)
    if not isinstance(key, dict) or key.get('fenceGeneration') != 1 or key.get('workerId') != 'quantdesk-worker-01':
        return False
    if reply.get('requestId') != req.get('requestId') or reply.get('key') != key:
        return False
    for mode, limit in MODES.items():
        directory = root / mode
        arm = directory / 'arm.json'
        if not arm.is_file():
            continue
        target = read(arm)['executionId']
        if str(uuid.UUID(target)) != target:
            raise ValueError('invalid target')
        if key.get('executionId') != target:
            continue
        identity = {'executionId': target, 'attemptId': str(uuid.UUID(key['attemptId'])), 'fence': 1}
        running = directory / 'running.json'
        if req['operation'] == 'progress' and payload.get('phase') == 'Running' and reply.get('accepted') is True:
            if running.exists():
                if read(running) != identity:
                    raise ValueError('running identity changed')
            else:
                write_once(running, identity)
            return False
        if req['operation'] != 'renew' or reply.get('directive') != 'RUN_ALLOWED' or not running.is_file():
            return False
        if read(running) != identity:
            raise ValueError('attempt identity changed')
        record = dict(identity, requestId=req['requestId'], directive='RUN_ALLOWED')
        first = directory / 'drop-1.json'
        if not first.exists():
            write_once(first, record)
            return True
        if read(first) != record:
            return False
        if limit == 2 and not (directory / 'drop-2.json').exists():
            write_once(directory / 'drop-2.json', record)
            return True
        replay = directory / 'replay.json'
        if not replay.exists():
            write_once(replay, record)
        return False
    return False


def main():
    if len(sys.argv) != 2 or not CONTROL.is_dir():
        raise ValueError('invalid fault deployment')
    module = runpy.run_path(REAL)
    data = sys.stdin.buffer.read(MAX + 1)
    if len(data) > MAX:
        raise ValueError('oversized request')
    output = io.BytesIO()
    original_in, original_out = sys.stdin, sys.stdout
    try:
        sys.stdin = SimpleNamespace(buffer=io.BytesIO(data))
        sys.stdout = SimpleNamespace(buffer=output)
        try:
            module['main']()
        except Exception as error:
            return module['failure_exit_code'](error)
    finally:
        sys.stdin, sys.stdout = original_in, original_out
    response = output.getvalue()
    if len(response) > MAX:
        raise ValueError('oversized reply')
    if decide(CONTROL, json.loads(data), json.loads(response)):
        return 60
    sys.stdout.buffer.write(response)
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except Exception:
        # No request, token, URL or arbitrary exception content in logs.
        sys.exit(1)
