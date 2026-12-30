"""Exclusive local pilot deployment. Preserves original worker, journal and approved lock.
API and worker must be stopped. No automatic stale-lock breaking or helper removal.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import uuid
import p9b_native as q
import i67_native as n
import i7_cache_cycle as cycle
import i5_host_audit as host
import cache_admin as admin

WORKER = n.WORKER_CONTAINER
BACKUP = WORKER + '-i7f-eager'
PILOT = Path(r'C:\QuantDesk\p9b8')
PHASE = Path(r'C:\QuantDesk\phase-d')
DIGEST = 'sha256:e6ed1cf7e7bc508601ebb347d4e3fb3744ad5a3c9f6b5189466baabb8248f3b5'
IMAGE = 'sha256:4156bae3ab9f4eac7fa200890b367dcbb1c43416b98aaa9aefcaf4bcd59fec89'
STATE = lambda: Path(os.environ['LOCALAPPDATA']) / 'QuantDesk' / 'dependency-cache'

def inspect(name):
    return q.parse(n.docker('inspect',name))[0]

def mount(mounts, dest, rw=None):
    matches=[m for m in mounts if m['Destination']==dest]
    q.require(len(matches)==1 and matches[0]['Type']=='bind' and (rw is None or matches[0]['RW'] is rw),'unexpected mount '+dest)
    return matches[0]['Source']

def daemon_path(value):
    p=PurePosixPath(value)
    q.require(p.is_absolute() and '..' not in p.parts and re.fullmatch(r'/run/desktop/mnt/host/[a-z]/[^,\r\n]+',value),'unverified Docker Desktop host path')
    return p

def write_json(path, data):
    with path.open('x',encoding='ascii') as f:
        json.dump(data,f,ensure_ascii=True,indent=2); f.write('\n')

def plan(cfg, cache, phase):
    q.require(cfg['settings']['workerId']=='quantdesk-worker-01' and cfg['settings']['budget']['slots']==1 and cfg['settings']['environmentCoordinationDigest']==DIGEST and cfg['settings']['observedRunAcceptance'] is True,'not original single-slot observed pilot')
    q.require(cfg['bridgeArguments']==['/bridge.py','/pilot/coordinator.json'] and cfg['bridgeExecutable']=='/usr/bin/python3','unexpected bridge')
    q.require(len(cfg['environments'])==1,'one approved environment required')
    env=cfg['environments'][0]
    q.require(env['digest']==DIGEST and env['imageId']==IMAGE and env['pythonVersion']=='3.12.16' and env['lockPath']=='/environment/lock.json' and env['receiptPath']=='/environment/receipt.json','unexpected approved environment configuration')
    cfg=json.loads(json.dumps(cfg)); env=cfg['environments'][0]
    env['lockPath']=str(cache/DIGEST[7:]/'lock.json'); env['receiptPath']=str(cache/DIGEST[7:]/'receipt.json')
    cfg['dependencyMaintenance']={'python':'/usr/bin/python3','script':'/i7f/i7f_maintenance.py','configuration':'/i7f/maintenance.json','onDemand':True}
    maintenance={'stateDir':str(cache),'cacheSlots':8,'prepare':[{'digest':DIGEST,'imageId':IMAGE,'wheelhouse':str(phase/'wheelhouse'),'catalog':str(phase/'catalog.json'),'request':str(phase/'request.json'),'lock':env['lockPath'],'recoverUnpublished':True}],'evict':[]}
    return cfg,maintenance

def bind(source,target,ro=True):
    q.require(not any(c in str(source)+str(target) for c in ',\r\n"'),'unsupported bind path')
    return ['--mount',f'type=bind,source={source},target={target}'+(',readonly' if ro else '')]

def probe(image, cache, phase):
    # Check the exact daemon-visible paths before changing an environment.
    local=STATE(); sentinel=local/('.i7f-probe-'+uuid.uuid4().hex); secret=uuid.uuid4().hex
    sentinel.write_text(secret,encoding='ascii')
    try:
        code="import pathlib,sys,hashlib; p=pathlib.Path(sys.argv[1]); assert p.read_text()==sys.argv[2]; p.write_text(sys.argv[2]+'-ok'); assert pathlib.Path(sys.argv[3]).is_dir(); print(hashlib.sha256(pathlib.Path(sys.argv[4]).read_bytes()).hexdigest())"
        result=n.docker('run','--rm','--pull=never','--network','none','--user','0:0','--cap-drop','ALL','--security-opt','no-new-privileges=true','--read-only',*bind(cache,cache,False),*bind(phase,phase),'--entrypoint','/usr/bin/python3',image,'-c',code,str(cache/sentinel.name),secret,str(phase/'wheelhouse'),str(phase/'catalog.json'))
        q.require(result==hashlib.sha256((PHASE/'catalog.json').read_bytes()).hexdigest() and sentinel.read_text(encoding='ascii')==secret+'-ok','daemon-visible cache/approved input bind probe failed')
        q.require(n.docker('run','--rm','--pull=never','--network','none','--user','0:0','--cap-drop','ALL','--read-only',*bind(cache/sentinel.name,'/probe'),'--entrypoint','/bin/cat',image,'/probe')==secret+'-ok','sibling helper bind probe failed')
        n.docker('run','--rm','--pull=never','--network','none','--read-only','--entrypoint','/bin/sh',image,'-c','test -f /repo/services/strategy-runner/tools/worker/cache_maintenance.py && test -x /usr/local/bin/docker && test -x /usr/bin/python3')
    finally:
        sentinel.unlink(missing_ok=True)

def offline_journal(info):
    mounts=info['Mounts']; image=q.digest(info['Image'])
    j=[m for m in mounts if m['Destination']=='/state' and m.get('Name')==n.STATE_VOLUME and m.get('RW')]
    q.require(len(j)==1,'original journal not mounted')
    pilot=mount(mounts,'/pilot',False)
    result=q.parse(n.docker('run','--rm','--pull=never','--network','none','--user','0:0','--pid=host','--cgroupns=host','--cap-drop','ALL','--cap-add','DAC_OVERRIDE','--security-opt','no-new-privileges=true','--read-only','--mount','type=volume,source='+n.STATE_VOLUME+',target=/state,readonly',*bind(pilot,'/pilot'),*bind('/sys/fs/cgroup','/sys/fs/cgroup'),'--entrypoint','/usr/bin/python3',image,'-c',host.PROBE))
    q.require(all(v==0 for v in result.values()),'offline native journal or cgroup is not clean')

def cache_cfg():
    return argparse.Namespace(state_dir=STATE(),environment=DIGEST,image=IMAGE,wheelhouse=PHASE/'wheelhouse',catalog=PHASE/'catalog.json',request=PHASE/'request.json',cache_slots=8,leave_cold=True)

def check_report(path):
    q.require(path.is_absolute() and not path.exists() and not path.resolve().is_relative_to(q.ROOT),'new external report required')

def record(path,data):
    with path.open('x',encoding='utf-8') as out: out.write(json.dumps(data)+'\n')
    print(json.dumps(data),flush=True)

def deploy(args,db,docker):
    cycle.verify_offline(db,docker)
    info=inspect(WORKER); offline_journal(info); mounts=info['Mounts']; image=q.digest(info['Image'])
    q.require(BACKUP not in n.docker('ps','-a','--format','{{.Names}}').splitlines(),'eager backup already exists; use rearm or restore')
    old=daemon_path(mount(mounts,'/environment',False)); cache=old.parent
    q.require(old.name==DIGEST[7:] and cache.name=='dependency-cache','unexpected original cache mount')
    pilot=daemon_path(mount(mounts,'/pilot',False)); phase=pilot.parent/'phase-d'
    bridge=mount(mounts,'/bridge.py',False); q.require(bridge.endswith('/https_bridge.py'),'fault bridge mounted')
    cfg,maintenance=plan(q.parse((PILOT/'worker.json').read_bytes()),cache,phase)
    q.require(cfg['engineId']==docker.engine(),'engine identity mismatch')
    q.require(args.control.is_absolute() and not args.control.exists() and args.control.parent.resolve()==PILOT.resolve(),'new control directory directly under pilot required')
    cycle.check_inputs(cache_cfg(),docker); probe(image,cache,phase)
    args.control.mkdir(); (args.control/'control').mkdir()
    write_json(args.control/'worker.json',cfg); write_json(args.control/'maintenance.json',maintenance)
    (args.control/'i7f_maintenance.py').write_bytes(Path(__file__).with_name('i7f_maintenance.py').read_bytes())
    # Cold operation uses previously proven Phase D administrator, not new deletion logic.
    cold=cycle.cycle(cache_cfg(),db,docker)
    q.require(cold['marker']=='M05_I7_COLD_CACHE_READY_FOR_ON_DEMAND','cold cycle incomplete')
    n.docker('rename',WORKER,BACKUP)
    n.docker('create','--pull=never','--name',WORKER,'--restart=no','--stop-timeout','200','--user','0:0','--pid=host','--cgroupns=host','--cap-drop','ALL','--cap-add','SYS_PTRACE','--cap-add','DAC_OVERRIDE','--security-opt','no-new-privileges=true',*bind('/var/run/docker.sock','/var/run/docker.sock',False),*bind('/sys/fs/cgroup','/sys/fs/cgroup',False),'--mount','type=volume,source='+n.STATE_VOLUME+',target=/state',*bind(PILOT,'/pilot'),*bind(q.ROOT/'services/strategy-runner/tools/worker/https_bridge.py','/bridge.py'),*bind(cache,cache,False),*bind(phase,phase),*bind(args.control,'/i7f'),*bind(args.control/'control','/i7f-control',False),'--entrypoint','/opt/quantdesk/bin/quantdesk-strategy-runner',image,'--config','/i7f/worker.json')
    record(args.report,{'marker':'M05_I7F_COLD_DEPLOYMENT_READY','digest':DIGEST,'workerImage':image,'backup':BACKUP,'control':str(args.control)})

def rearm(args,db,docker):
    cycle.verify_offline(db,docker)
    info=inspect(WORKER); offline_journal(info); q.require(info['Config']['Cmd']==['--config','/i7f/worker.json'],'not I7F on-demand worker')
    q.require(args.control.is_absolute() and args.control.parent.resolve()==PILOT.resolve() and (args.control/'control').is_dir(),'invalid I7F control directory')
    expected=daemon_path(mount(info['Mounts'],'/i7f-control',True)); q.require(expected.name=='control' and expected.parent.name==args.control.name,'control directory not mounted')
    control=args.control/'control'; q.require(not any(control.iterdir()),'use one interruption per deployment; retain evidence')
    cycle.cycle(cache_cfg(),db,docker)
    write_json(control/'arm.json',{'digest':DIGEST,'boundary':'unpublished-before-helper'})
    record(args.report,{'marker':'M05_I7F_INTERRUPTION_ARMED','digest':DIGEST,'control':str(args.control)})

def restore(args,db,docker):
    # Offline only. The approved receipt must exist and be independently verified.
    cycle.verify_offline(db,docker)
    info=inspect(WORKER); offline_journal(info); backup=inspect(BACKUP)
    q.require(info['Config']['Cmd']==['--config','/i7f/worker.json'] and backup['State']['Status']=='exited','unexpected worker deployment')
    q.require((STATE()/DIGEST[7:]/'receipt.json').is_file(),'approved environment still unpublished')
    with admin.exclusive(STATE()):
        cycle.verify_offline(db,docker)
        lock,_,_=cycle.check_inputs(cache_cfg(),docker)
        p=cache_cfg();p.lock=lock
        q.require(admin.prepare(p,docker,STATE())['status']=='HIT','warm environment not independently verified')
    preserved=WORKER+'-i7f-'+uuid.uuid4().hex[:12]
    n.docker('rename',WORKER,preserved);n.docker('rename',BACKUP,WORKER)
    record(args.report,{'marker':'M05_I7F_EAGER_RESTORED','preserved':preserved})

def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('mode',choices=['deploy','rearm','restore']);p.add_argument('--control',type=Path);p.add_argument('--report',type=Path,required=True);p.add_argument('--confirm-exclusive-offline-pilot',required=True,action='store_true'); args=p.parse_args();check_report(args.report)
    q.require(args.mode=='restore' or args.control is not None,'control directory required')
    {'deploy':deploy,'rearm':rearm,'restore':restore}[args.mode](args,q.Database(),admin.Docker(cycle.HOST))

if __name__=='__main__':
    try:main()
    except (q.Failure,ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError) as e:
        print(str(e) if isinstance(e,q.Failure) else 'I7F deployment stopped: '+type(e).__name__,file=sys.stderr);sys.exit(1)
