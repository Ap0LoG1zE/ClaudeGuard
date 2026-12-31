#!/usr/bin/python3 -I
"""Root-only controller. No paths, shell fragments or proxy settings from users."""
import fcntl
import os
from pathlib import Path
import re
import subprocess
import sys

BASE = Path('/usr/lib/claude-guard')
LOCK = 'claude-guard-lock.service'
RUN = Path('/run')
UNITDIR = Path('/etc/systemd/system')


def run(*args, check=True):
    return subprocess.run(args,check=check,stdout=subprocess.PIPE,text=True,
                          timeout=20,stdin=subprocess.DEVNULL)


def firewall_valid(text, group):
    lines = [x.strip() for x in text.splitlines() if x.strip() and x.strip()!='}']
    return (len(lines)==4 and lines[1]=='chain output {'
            and lines[2]=='type filter hook output priority filter; policy accept;'
            and re.fullmatch(r'socket cgroupv2 level 4 "'+re.escape(group)
                             +r'" oifname != "lo" counter packets [0-9]+ bytes [0-9]+ drop',
                             lines[3]) is not None)


def lock_ok():
    return (run('systemctl','is-active','--quiet',LOCK,check=False).returncode==0
            and run(BASE/'direct-lock.sh','audit',check=False).returncode==0)


def check(uid, repair):
    group = f'user.slice/user-{uid}.slice/user@{uid}.service/claudeguard.slice'
    directory = Path('/sys/fs/cgroup/'+group)
    stamp = RUN/f'claude-guard-audit-{uid}'
    if not lock_ok():
        stamp.unlink(missing_ok=True)
        if not repair:
            raise RuntimeError('BPF 规则未加载、版本不符或链接已变化')
        if run('systemctl','is-active','--quiet',LOCK,check=False).returncode:
            run('systemctl','start',LOCK)
        else:
            run(BASE/'direct-lock.sh','replace')
        if not lock_ok():
            raise RuntimeError('无法验证修复后的 BPF 链接')
    if not directory.is_dir():
        stamp.unlink(missing_ok=True)
        if repair:
            return False
        raise RuntimeError('尚未创建用户会话组')
    inode = str(directory.stat().st_ino)
    fw = BASE/'firewall.sh'
    valid = firewall_valid(run(fw,'status',uid,check=False).stdout,group)
    if not valid or not stamp.exists() or stamp.read_text()!=inode:
        stamp.unlink(missing_ok=True)
        if not repair:
            raise RuntimeError('用户防火墙缺失、规则不符或会话组已变化')
        run(fw,'apply',uid)
        if not firewall_valid(run(fw,'status',uid).stdout,group):
            raise RuntimeError('用户防火墙复核失败')
    tmp = stamp.with_suffix('.tmp')
    tmp.write_text(inode)
    tmp.chmod(0o644)
    tmp.replace(stamp)
    return True


def manage(action,uid):
    timer = f'claude-guard-audit@{uid}.timer'
    if action=='remove':
        run('systemctl','disable','--now',timer)
        run('systemctl','stop',timer.replace('.timer','.service'))
        (RUN/f'claude-guard-audit-{uid}').unlink(missing_ok=True)
        if run('nft','list','table','inet','claudeguard_'+uid,check=False).returncode==0:
            run(BASE/'firewall.sh','remove',uid)
        if not any((UNITDIR/'timers.target.wants').glob('claude-guard-audit@*.timer')):
            run('systemctl','disable','--now',LOCK)
        print('已撤销本用户的维护任务及规则。其他受管用户仍需要的系统锁会保留。')
        return
    if action in ('apply','repair'):
        run('systemctl','daemon-reload')
        if run('systemctl','show','-p','FragmentPath','--value',LOCK).stdout.strip()!='/usr/lib/systemd/system/'+LOCK:
            raise RuntimeError('发现其他版本的系统服务覆盖，请先检查服务路径')
        legacy = f'claude-guard-firewall-{uid}.timer'
        if (UNITDIR/legacy).is_file():
            if 'ExecStart=/usr/local/lib/claude-guard-system/reconcile' not in (
                    UNITDIR/legacy.replace('.timer','.service')).read_text().splitlines():
                raise RuntimeError('发现自定义防火墙维护器，未替换')
            run('systemctl','disable','--now',legacy)
        run('systemctl','enable',LOCK,timer)
        run('systemctl','start',timer)
    if check(uid,action!='audit'):
        print('系统锁、内核链接和用户防火墙已核验')
    elif action!='reconcile':
        raise RuntimeError('请先启动 claudeguard.slice')


def main(action,uid):
    if os.geteuid()!=0 or action not in ('apply','audit','repair','remove','reconcile'):
        raise SystemExit(2)
    if not re.fullmatch('[1-9][0-9]{0,9}',uid) or os.getenv('PKEXEC_UID',uid)!=uid:
        raise SystemExit(2)
    os.environ.clear()
    os.environ.update(PATH='/usr/sbin:/usr/bin:/sbin:/bin',LC_ALL='C')
    with (RUN/'claude-guard-policy.lock').open('a') as mutex:
        fcntl.flock(mutex,fcntl.LOCK_EX)
        manage(action,uid)


if __name__=='__main__':
    try:
        main(*sys.argv[1:])
    except (RuntimeError,OSError,subprocess.SubprocessError) as exc:
        print(str(exc),file=sys.stderr)
        raise SystemExit(1)
