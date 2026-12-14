"""TEST ONLY: lose one committed output/terminal acknowledgement per armed execution."""
import hashlib
import io
import json
import os
from pathlib import Path
import runpy
import sys
from types import SimpleNamespace
import uuid
CONTROL=Path('/i5-control')
REAL='/i5-real-bridge.py'
MAX=24*1024*1024

def once(path,value):
    try: fd=os.open(path,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600)
    except FileExistsError: return False
    with os.fdopen(fd,'w',encoding='ascii') as out:
        json.dump(value,out,sort_keys=True); out.flush(); os.fsync(out.fileno())
    return True

def decide(control,req,reply,data):
    arm=control/'arm.json'
    if not arm.is_file(): return False
    a=json.loads(arm.read_text(encoding='ascii')); e=str(uuid.UUID(a['executionId'])); op=a['operation']
    if op not in ('outputReport','result') or req.get('operation')!=op or req.get('protocol')!='qd-local-worker-v1': return False
    key=req.get('payload',{}).get('key')
    if key is None: key=req.get('payload',{}).get('record',{}).get('key')
    if not isinstance(key,dict) or key.get('executionId')!=e or key.get('fenceGeneration')!=1: return False
    if reply.get('accepted') is not True or reply.get('key')!=key or reply.get('requestId')!=req.get('requestId'): return False
    if op=='outputReport' and reply.get('reportId')!=req['payload']['report'].get('reportId'): return False
    evidence={'executionId':e,'attemptId':str(uuid.UUID(key['attemptId'])),'operation':op,'requestId':req['requestId'],'requestSha256':hashlib.sha256(data).hexdigest()}
    dropped=control/(e+'-dropped.json')
    if once(dropped,evidence): return True
    if json.loads(dropped.read_text(encoding='ascii'))==evidence: once(control/(e+'-replayed.json'),evidence)
    return False

def main():
    if len(sys.argv)!=2 or not CONTROL.is_dir(): raise ValueError('invalid fault deployment')
    data=sys.stdin.buffer.read(MAX+1)
    if len(data)>MAX: raise ValueError('oversized request')
    req=json.loads(data); old_in,old_out=sys.stdin,sys.stdout; output=io.BytesIO()
    try:
        sys.stdin=SimpleNamespace(buffer=io.BytesIO(data)); sys.stdout=SimpleNamespace(buffer=output)
        runpy.run_path(REAL)['main']()
    finally: sys.stdin,sys.stdout=old_in,old_out
    response=output.getvalue()
    if len(response)>MAX: raise ValueError('oversized reply')
    if decide(CONTROL,req,json.loads(response),data): return 17
    sys.stdout.buffer.write(response); return 0

if __name__=='__main__':
    try: sys.exit(main())
    except Exception: print('I6 delivery fault bridge failed',file=sys.stderr); sys.exit(1)
