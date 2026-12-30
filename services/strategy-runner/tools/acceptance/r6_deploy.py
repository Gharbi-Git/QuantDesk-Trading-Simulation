"""Offline-only R3-capable worker swap. Preserve old containers and journal.
No cache mutation, no start of an old binary, no credential changes.
"""
import argparse
from pathlib import Path
import sys
import uuid
import subprocess
import i7f_deploy as d
import i67_native as n
import p9b_native as q

IMAGE_TAG = 'quantdesk-strategy-runner:m05-i7f2r-r3-acceptance'


def mount_args(info, mode, control):
    mounts = {m['Destination']: m for m in info['Mounts']}
    q.require(len(mounts) == len(info['Mounts']), 'duplicate mount destinations')
    q.require(len(mounts) == (9 if mode == 'fault' else 11), 'unexpected mount inventory')
    j = mounts['/state']
    q.require(j['Type']=='volume' and j['Name']==n.STATE_VOLUME and j['RW'], 'wrong journal')
    bridge = mounts['/bridge.py']
    q.require(bridge['Type']=='bind' and not bridge['RW'], 'unexpected bridge')
    if mode == 'fault':
        q.require(bridge['Source'].endswith('/https_bridge.py'), 'normal bridge required')
    else:
        q.require(bridge['Source'].endswith('/r6_fault_bridge.py') and not mounts['/r6-real-bridge.py']['RW'] and mounts['/r6-real-bridge.py']['Source'].endswith('/https_bridge.py') and mounts['/r6-control']['RW'], 'R6 fault mount required')
    args = []
    for dst,m in mounts.items():
        if dst in ('/bridge.py','/r6-real-bridge.py','/r6-control'):
            continue
        if m['Type']=='volume':
            q.require(dst=='/state', 'unexpected volume')
            args += ['--mount','type=volume,source='+n.STATE_VOLUME+',target=/state']
        else:
            q.require(m['Type']=='bind', 'unsupported mount')
            args += d.bind(m['Source'],dst,not m['RW'])
    if mode=='fault':
        args += d.bind(Path(__file__).with_name('r6_fault_bridge.py'),'/bridge.py')
        args += d.bind(bridge['Source'],'/r6-real-bridge.py')
        args += d.bind(control,'/r6-control',False)
    else:
        args += d.bind(mounts['/r6-real-bridge.py']['Source'],'/bridge.py')
    return args


def idle():
    d.cycle.verify_offline(q.Database(),d.admin.Docker(d.cycle.HOST))
    info=d.inspect(d.WORKER)
    q.require(info['Config']['Cmd']==['--config','/i7f/worker.json'], 'unexpected worker command')
    d.offline_journal(info)
    return info


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('mode',choices=['fault','normal'])
    p.add_argument('--control',type=Path)
    p.add_argument('--confirm-exclusive-offline-pilot',action='store_true',required=True)
    args=p.parse_args()
    info=idle()
    image=q.digest(n.docker('image','inspect',IMAGE_TAG,'--format','{{.Id}}'))
    q.require(args.mode!='normal' or info['Image']==image,'normal restoration must use the same R3-capable image')
    n.docker('run','--rm','--pull=never','--network','none','--entrypoint','/bin/sh',image,'-c','test -x /opt/quantdesk/bin/quantdesk-strategy-runner && test -x /usr/local/bin/docker && test -x /usr/bin/python3')
    if args.mode=='fault':
        q.require(args.control is not None and args.control.is_absolute() and not args.control.exists() and not args.control.resolve().is_relative_to(q.ROOT), 'new external control directory required')
    mounts=mount_args(info,args.mode,args.control)
    if args.mode=='fault':
        args.control.mkdir()
        for mode in ('transient','persistent'):
            (args.control/mode).mkdir()
    uid=uuid.uuid4().hex[:12]
    backup=d.WORKER+'-r6-preserved-'+uid
    candidate=d.WORKER+'-r6-candidate-'+uid
    n.docker('create','--pull=never','--name',candidate,'--restart=no','--stop-timeout','200','--user','0:0','--pid=host','--cgroupns=host','--network','bridge','--cap-drop','ALL','--cap-add','SYS_PTRACE','--cap-add','DAC_OVERRIDE','--security-opt','no-new-privileges=true',*mounts,'--entrypoint','/opt/quantdesk/bin/quantdesk-strategy-runner',image,'--config','/i7f/worker.json')
    # Recheck before changing names. Never delete either container on failure.
    q.require(idle()['Id']==info['Id'],'worker changed during swap')
    n.docker('rename',d.WORKER,backup)
    n.docker('rename',candidate,d.WORKER)
    print('M05_R6_'+args.mode.upper()+'_DEPLOYED',flush=True)
    print('Preserved container: '+backup,flush=True)
    print('R3-capable image: '+image,flush=True)


if __name__=='__main__':
    try: main()
    except (q.Failure,ValueError,KeyError,TypeError,OSError,subprocess.SubprocessError) as e:
        print(str(e) if isinstance(e,q.Failure) else 'R6 deployment stopped: '+type(e).__name__,file=sys.stderr);sys.exit(1)
