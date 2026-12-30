"""Trusted TEST ONLY wrapper: discard one accepted RUN_ALLOWED response after RUNNING.
Forwards via the unmodified trusted HTTPS bridge. Never logs credentials or payloads.
Mount this at /bridge.py only on the exclusive I5 fault worker.
"""
import io
import json
import os
from pathlib import Path
import runpy
import sys
from types import SimpleNamespace
import uuid

CONTROL = Path('/i5-control')
REAL = '/i5-real-bridge.py'
MAX = 24*1024*1024


def atomic_once(path, value):
    # Single worker, one renewal monitor per attempt. Exclusive creation prevents
    # repeated drops even if the exact request ID is retried.
    try:
        fd = os.open(path, os.O_WRONLY|os.O_CREAT|os.O_EXCL, 0o600)
    except FileExistsError:
        return False
    with os.fdopen(fd,'w',encoding='ascii') as out:
        json.dump(value,out,sort_keys=True)
        out.flush(); os.fsync(out.fileno())
    return True


def decide(control, req, reply):
    arm = control/'arm.json'
    if not arm.is_file(): return False
    target = json.loads(arm.read_text(encoding='ascii'))['executionId']
    if str(uuid.UUID(target)) != target: raise ValueError('invalid arm')
    payload = req.get('payload',{}); key = payload.get('key',payload)
    if not isinstance(key,dict) or key.get('executionId') != target or key.get('fenceGeneration') != 1:
        return False
    if req.get('protocol') != 'qd-local-worker-v1' or reply.get('requestId') != req.get('requestId') or reply.get('key') != key:
        return False
    identity = {'executionId':target,'attemptId':str(uuid.UUID(key['attemptId'])),'fence':1}
    running = control/'running.json'
    if req['operation']=='progress' and payload.get('phase')=='Running' and reply.get('accepted') is True:
        atomic_once(running,identity)
        return False
    if req['operation']!='renew' or reply.get('directive')!='RUN_ALLOWED' or not running.is_file(): return False
    if json.loads(running.read_text(encoding='ascii')) != identity: return False
    evidence = dict(identity,requestId=req['requestId'],directive='RUN_ALLOWED')
    dropped = control/'dropped.json'
    if atomic_once(dropped,evidence): return True
    if json.loads(dropped.read_text(encoding='ascii')) == evidence:
        atomic_once(control/'replayed.json',evidence)
    return False


def main():
    if len(sys.argv)!=2 or not CONTROL.is_dir(): raise ValueError('invalid fault deployment')
    data = sys.stdin.buffer.read(MAX+1)
    if len(data)>MAX: raise ValueError('oversized request')
    req = json.loads(data)
    # Call the original main in-process; keep original TLS, token, timeout and size limits.
    original_in,original_out = sys.stdin,sys.stdout
    output = io.BytesIO()
    try:
        sys.stdin = SimpleNamespace(buffer=io.BytesIO(data))
        sys.stdout = SimpleNamespace(buffer=output)
        runpy.run_path(REAL)['main']()
    finally:
        sys.stdin,sys.stdout = original_in,original_out
    response = output.getvalue()
    if len(response)>MAX: raise ValueError('oversized reply')
    if decide(CONTROL,req,json.loads(response)):
        # API accepted and durably committed the grant, but worker receives failure.
        return 17
    sys.stdout.buffer.write(response)
    return 0


if __name__=='__main__':
    try:
        sys.exit(main())
    except Exception:
        print('I5 trusted fault bridge failed',file=sys.stderr)
        sys.exit(1)
