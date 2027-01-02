"""Rootless OCI launcher. The mapped root configures only the private network."""
import json
import os
from pathlib import Path
import shutil
import uuid


def sandbox(path, command, app='', env=None, unit=None):
    runtime = shutil.which('runc')
    uid,gid = os.getuid(),os.getgid()
    if not runtime or not uid or not gid:
        raise RuntimeError('需要普通桌面用户和 runc')
    bundle = Path(path).parent/'net'
    root = bundle/'rootfs'
    bundle.mkdir(mode=0o700)
    root.mkdir()
    mounts = []
    for name in ('usr','etc','home','opt','var','tmp','run','sys','dev','mnt','media','srv'):
        source = '/'+name
        if Path(source).is_dir():
            mounts.append(dict(type='bind',source=source,destination=source,
                               options=['rbind','rprivate']))
    for name in ('bin','lib','lib64','sbin'):
        (root/name).symlink_to('usr/'+name)
    mounts.append(dict(type='proc',source='proc',destination='/proc'))
    caps = ['CAP_NET_ADMIN','CAP_NET_BIND_SERVICE','CAP_SETPCAP','CAP_SYS_ADMIN',
            'CAP_SETFCAP','CAP_SETUID','CAP_SETGID']
    args = ['/usr/bin/python3','-E','-s',str(Path(__file__).with_name('transparent.py')),
            str(path),app,str(uid),str(gid),*map(str,command)]
    environ = os.environ if env is None else env
    process = dict(user=dict(uid=0,gid=0),cwd=os.getcwd(),args=args,noNewPrivileges=True,
                   env=[f'{key}={v}' for key,v in environ.items()],
                   capabilities={k:caps for k in ('effective','bounding','permitted')})
    linux = dict(namespaces=[dict(type=n) for n in ('mount','network','user','pid')],
                 uidMappings=[dict(containerID=0,hostID=uid,size=1)],
                 gidMappings=[dict(containerID=0,hostID=gid,size=1)])
    if unit:
        linux['cgroupsPath'] = unit+'/network'
    spec = dict(ociVersion='1.0.2',root=dict(path='rootfs'),mounts=mounts,
                process=process,linux=linux)
    (bundle/'config.json').write_text(json.dumps(spec))
    return [runtime,'--root',str(bundle/'state'),'--rootless=true','run',
            '--bundle',str(bundle),'cg-net-'+uuid.uuid4().hex]
