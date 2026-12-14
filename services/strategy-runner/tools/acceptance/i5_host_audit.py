"""Read-only native host inventory for the exclusive I5 pilot. No cleanup."""
import argparse
import json
import subprocess
import sys
import time
import p9b_native as q
from i5_native import docker_ids

PROBE = r'''
import json, os, stat
from pathlib import Path
cfg=json.loads(Path('/pilot/worker.json').read_text(encoding='utf-8'))
root=Path(cfg['journalDirectory'])
assert root.is_absolute() and root.is_dir() and not root.is_symlink()
entries=list(root.iterdir())
unknown=[p for p in entries if p.name not in ('worker.lock','claim-inflight') and p.suffix not in ('.done','.pending','.delivery','.delivery-tmp','.launch-intent','.launch-ack')]
unsafe=[p for p in entries if not stat.S_ISREG(p.lstat().st_mode)]
names={p.name for p in entries}
for p in entries:
    if p.suffix not in ('.launch-intent','.launch-ack'): continue
    m=p.lstat(); stem=p.stem
    if (not stat.S_ISREG(m.st_mode) or m.st_size!=0 or m.st_nlink!=1
        or m.st_uid!=root.stat().st_uid or m.st_mode & 0o077):
        if p not in unsafe: unsafe.append(p)
    if (len(stem)!=64 or any(c not in '0123456789abcdef' for c in stem)
        or ((stem+'.pending' in names)==(stem+'.done' in names))
        or (p.suffix=='.launch-ack' and stem+'.launch-intent' not in names)):
        unknown.append(p)
cgroup=Path('/sys/fs/cgroup/quantdesk/m05')
assert cgroup.is_dir()
print(json.dumps({'pending':sum(p.suffix=='.pending' for p in entries),'delivery':sum(p.suffix in ('.delivery','.delivery-tmp') for p in entries),'unknown':len(unknown),'unsafe':len(unsafe),'claimInflight':int((root/'claim-inflight').exists()),'attemptCgroups':sum(p.is_dir() for p in cgroup.iterdir())}))
'''


def probe(container):
    r=subprocess.run(['docker','exec',q.identifier(container),'/usr/bin/python3','-c',PROBE],cwd=q.ROOT,capture_output=True,text=True,timeout=20)
    q.require(r.returncode==0,'native journal/cgroup audit unavailable')
    return q.parse(r.stdout)


def audit(container):
    # A healthy idle worker may momentarily persist an empty-queue claim intent.
    # Require a clean sample, not removal of the journal or suspension of polling.
    until=time.monotonic()+15
    while True:
        a=probe(container)
        a['executionContainers']=len(docker_ids(['ps','-aq','--filter','label=io.quantdesk.execution']))
        a['executionVolumes']=len(docker_ids(['volume','ls','-q','--filter','label=io.quantdesk.execution']))
        if all(v==0 for v in a.values()):return a
        if time.monotonic()>=until:raise q.Failure('native host not clean: '+json.dumps(a,sort_keys=True))
        time.sleep(.3)


def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--container',default='quantdesk-p9b8-worker');cfg=p.parse_args()
    print(json.dumps(audit(cfg.container),sort_keys=True));print('M05_I5_HOST_AUDIT_OK')

if __name__=='__main__':
    try:main()
    except (q.Failure,ValueError,OSError,subprocess.SubprocessError) as exc:
        print(str(exc) if isinstance(exc,q.Failure) else f'host audit stopped: {type(exc).__name__}',file=sys.stderr);sys.exit(1)
