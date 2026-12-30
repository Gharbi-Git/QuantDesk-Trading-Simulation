"""I7 offline cache lifecycle gate. Exclusive LOCAL pilot only; API and worker stopped.
Uses existing trusted cache administrator, never deletes source/journal or approves wheels.
"""
import argparse
import json
import os
from pathlib import Path
import socket
import sys
import subprocess
import p9b_native as q
import i67_native as native
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'dependencies'))
import cache_admin as admin

HOST='npipe:////./pipe/dockerDesktopLinuxEngine'

def verify_offline(db, docker):
    a=db.query("SELECT json_build_object('db',current_database(),'active',(SELECT count(*) FROM research_execution_attempts WHERE released_at_utc IS NULL),'pending',(SELECT count(*) FROM research_executions WHERE state NOT IN ('SUCCEEDED','FAILED','CANCELLED','TIMED_OUT')))")
    q.require(a=={'db':'quantdesk_m03_test','active':0,'pending':0},'database not idle')
    native.sole_owner(stopped=True)
    for address,family in [('127.0.0.1',socket.AF_INET),('::1',socket.AF_INET6)]:
        for port in (5144,7257):
            with socket.socket(family,socket.SOCK_STREAM) as s:
                s.settimeout(.5)
                q.require(s.connect_ex((address,port))!=0,'pilot API still listening; stop it before cache mutation')
    for args in [('ps','-aq','--filter','label=io.quantdesk.execution'),('volume','ls','-q','--filter','label=io.quantdesk.execution'),('ps','-aq','--filter','name=quantdesk-m05-dependency-helper-'),('ps','-aq','--filter','name=quantdesk-m05-dependency-smoke-')]:
        q.require(not docker.run(*args).strip(),'unresolved attempt/helper resources')

def check_inputs(cfg,docker):
    directory=cfg.state_dir/cfg.environment[7:]; lock=directory/'lock.json'; receipt=directory/'receipt.json'
    raw=admin.read(lock); q.require(admin.digest_bytes(raw)==cfg.environment,'approved lock digest mismatch')
    image=admin.load_json(raw)['imageId']; q.require(image==cfg.image,'approved image substitution')
    name='quantdesk-m05-env-'+cfg.environment[7:]
    for path in (cfg.wheelhouse,cfg.catalog,cfg.request): q.require(path.exists(),'approved preparation input missing')
    q.require(cfg.wheelhouse.is_dir() and cfg.catalog.is_file() and cfg.request.is_file(),'invalid approved preparation input')
    q.require(not docker.consumers(name),'environment still has Docker consumers')
    return lock,receipt,name

def cycle(cfg,db,docker):
    verify_offline(db,docker)
    with admin.exclusive(cfg.state_dir):
        verify_offline(db,docker)
        lock,receipt,name=check_inputs(cfg,docker)
        args=argparse.Namespace(image=cfg.image,wheelhouse=cfg.wheelhouse,catalog=cfg.catalog,request=cfg.request,lock=lock,cache_slots=cfg.cache_slots)
        # Verify the existing approved wheels and warm environment before removing it.
        first=admin.prepare(args,docker,cfg.state_dir)
        q.require(first['status']=='HIT' and first['digest']==cfg.environment,'warm baseline not independently verified')
        verify_offline(db,docker)
        removed=admin.evict(argparse.Namespace(digest=cfg.environment),docker,cfg.state_dir)
        q.require(removed['status']=='EVICTED' and lock.is_file() and not receipt.exists() and docker.volume(name) is None,'eviction did not preserve lock / verify absence')
        print('M05_I7_EVICTION_VERIFIED',flush=True)
        if cfg.leave_cold:
            return {'marker':'M05_I7_COLD_CACHE_READY_FOR_ON_DEMAND','digest':cfg.environment}
        verify_offline(db,docker)
        cold=admin.prepare(args,docker,cfg.state_dir)
        q.require(cold['status']=='PREPARED' and cold['digest']==cfg.environment and receipt.is_file(),'cold reconstruction failed')
        warm=admin.prepare(args,docker,cfg.state_dir)
        q.require(warm['status']=='HIT' and warm['digest']==cfg.environment,'reconstructed cache not reusable')
        verify_offline(db,docker)
        return {'marker':'M05_I7_OFFLINE_CACHE_CYCLE_OK','digest':cfg.environment,'initial':first['status'],'eviction':removed['status'],'cold':cold['status'],'warm':warm['status']}

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--state-dir',required=True,type=Path); p.add_argument('--environment',required=True,type=q.digest); p.add_argument('--image',required=True,type=q.digest)
    p.add_argument('--wheelhouse',required=True,type=Path); p.add_argument('--catalog',required=True,type=Path); p.add_argument('--request',required=True,type=Path)
    p.add_argument('--cache-slots',type=int,default=8,choices=range(1,33)); p.add_argument('--report',required=True,type=Path)
    p.add_argument('--confirm-exclusive-offline-pilot',action='store_true',required=True)
    p.add_argument('--leave-cold',action='store_true',help='only with a separately validated on-demand worker plan and writable canonical cache')
    cfg=p.parse_args(); q.require(cfg.report.is_absolute() and not cfg.report.exists() and not cfg.report.resolve().is_relative_to(q.ROOT),'new external report required')
    q.require(cfg.state_dir.resolve()==(Path(os.environ['LOCALAPPDATA'])/'QuantDesk'/'dependency-cache').resolve(),'wrong canonical pilot cache directory')
    # Do not leave the current pilot cold unless a trusted on-demand plan is already configured.
    if cfg.leave_cold:
        config=q.parse(Path(r'C:\QuantDesk\p9b8\worker.json').read_bytes())
        q.require(config.get('dependencyMaintenance',{}).get('onDemand') is True,'on-demand maintenance not configured; offline cycle only')
        mounts=q.parse(native.docker('inspect',native.WORKER_CONTAINER,'--format','{{json .Mounts}}'))
        q.require(any(m.get('Type')=='bind' and m.get('RW') and Path(m.get('Source','')).name=='dependency-cache' for m in mounts),'writable canonical cache mount not verified; offline cycle only')
    record=cycle(cfg,q.Database(),admin.Docker(HOST))
    with cfg.report.open('x',encoding='utf-8') as out: out.write(json.dumps(record)+'\n')
    print(json.dumps(record),flush=True); print(record['marker'],flush=True)

if __name__=='__main__':
    try: main()
    except (q.Failure,ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError) as exc:
        print(str(exc) if isinstance(exc,q.Failure) else 'I7 stopped: '+type(exc).__name__+'; preserve cache evidence',file=sys.stderr); sys.exit(1)
