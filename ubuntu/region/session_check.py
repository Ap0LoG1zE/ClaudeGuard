"""Read-only evidence for the current login and individual client processes."""
import json
import os
from pathlib import Path
import subprocess
import time

HOME = Path.home()
STATE = HOME/'.local/state/claude-guard'
MARK = STATE/'manual-login.json'
CONFIG = HOME/'.config/claude-guard/config.json'
GUARD = Path(__file__).resolve().parents[1]/'guard.py'


def login_id(query):
    display = query('loginctl','show-user',str(os.getuid()),'-p','Display','--value')
    if not display:
        return ''
    stamp = query('loginctl','show-session',display,'-p','TimestampMonotonic','--value')
    if not stamp.isdigit() or not int(stamp):
        return ''
    return (Path('/proc/sys/kernel/random/boot_id').read_text().strip()
            + '/' + display + '/' + stamp)


def phase(current):
    if not current:
        return 'unknown'
    try:
        record = json.loads(MARK.read_text())
        if record['from'] == current:
            return 'pending'
        if record.get('to') in (None, current):
            return 'returned'
    except (OSError, KeyError, TypeError, ValueError):
        pass
    return 'idle'


def mark(current, prepare, atomic):
    if not current:
        raise RuntimeError('无法识别图形登录会话，请在 Ubuntu 桌面打开。')
    if prepare:
        atomic(MARK, json.dumps({'from':current}))
    elif phase(current) == 'returned':
        record = json.loads(MARK.read_text())
        record['to'] = current
        atomic(MARK, json.dumps(record))


def evidence(proc, kind, sessions):
    if kind == 'code':
        scope = Path((proc/'cgroup').read_text().strip()).name
        return (scope.startswith('claudeguard-') and sessions.get(scope) == 'running'
                and (proc/'ns/net').readlink() != Path('/proc/self/ns/net').readlink())
    # GNOME can move Electron into app.slice. Check inherited filters and
    # the live guard parent instead of assuming its original cgroup survived.
    status = dict(line.split(':',1) for line in (proc/'status').read_text().splitlines() if ':' in line)
    if status['Seccomp'].strip() != '2' or status['NoNewPrivs'].strip() != '1':
        return False
    parent = proc.parent/status['PPid'].strip()
    args = (parent/'cmdline').read_bytes().split(b'\0')
    return args[1:3] == [os.fsencode(GUARD), b'desktop']


def applications(sessions, ready):
    clients = {'desktop':[], 'code':[]}
    for proc in Path('/proc').glob('[0-9]*'):
        name = ''
        try:
            if proc.stat().st_uid != os.getuid():
                continue
            name = (proc/'comm').read_text().strip()
            if name not in ('claude-desktop','claude'):
                continue
            kind = 'desktop' if name == 'claude-desktop' else 'code'
            if kind == 'desktop':
                # Inspect the main process, not each Chromium helper.
                parent = (proc/'stat').read_text().rsplit(')',1)[1].split()[1]
                if (proc.parent/parent/'comm').read_text().strip() == name:
                    continue
            clients[kind].append(evidence(proc,kind,sessions))
        except FileNotFoundError:
            continue
        except (OSError, KeyError, ValueError, IndexError):
            if name in ('claude-desktop','claude'):
                clients['desktop' if name=='claude-desktop' else 'code'].append(False)
    return {kind: verdict(kind, items, ready) for kind,items in clients.items()}


def verdict(kind, items, ready):
    if not items:
        return ('未运行','muted')
    if not ready or not all(items):
        return ('保护未确认','warn')
    return ('受控启动 · 过滤开启' if kind=='desktop' else '网络命名空间已隔离','good')


def test(cli):
    result = subprocess.run([str(cli),'test'], stdin=subprocess.DEVNULL,
                            capture_output=True, text=True, timeout=120)
    if result.returncode or not all(tag in result.stdout for tag in ('Code PASS','Desktop PASS')):
        raise RuntimeError('隔离自检未通过，请检查网络、直连锁和守护服务。')
    return (CONFIG.stat().st_mtime_ns, time.monotonic())
