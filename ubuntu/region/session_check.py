"""Read-only evidence for the current login and individual client processes."""
import json
import os
import re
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
    parts = (proc/'cgroup').read_text().strip().split('/')
    return (any(s.startswith('claudeguard-') and s.endswith('.scope')
                and sessions.get(s)=='running' for s in parts)
            and (proc/'ns/net').readlink() != Path('/proc/self/ns/net').readlink())


def applications(sessions, ready):
    clients = {k:[] for k in ('desktop','code','codex','codex-desktop')}
    names = {'claude-desktop':'desktop','claude':'code','codex':'codex',
             'ChatGPT':'codex-desktop','Codex':'codex-desktop','codex-desktop':'codex-desktop'}
    for proc in Path('/proc').glob('[0-9]*'):
        name = ''
        try:
            if proc.stat().st_uid != os.getuid():
                continue
            name = (proc/'comm').read_text().strip()
            if name not in names:
                continue
            kind = names[name]
            if name=='codex' and str((proc/'exe').readlink()).startswith('/usr/lib/chatgpt/'):
                kind = 'codex-desktop'
            if kind in ('desktop','codex-desktop'):
                # Inspect the main process, not each Chromium helper.
                parent = (proc/'stat').read_text().rsplit(')',1)[1].split()[1]
                if (proc.parent/parent/'comm').read_text().strip() == name:
                    continue
            clients[kind].append(evidence(proc,kind,sessions))
        except FileNotFoundError:
            continue
        except (OSError, KeyError, ValueError, IndexError):
            if name in names:
                clients[names[name]].append(False)
    return {kind: verdict(kind, items, ready) for kind,items in clients.items()}


def verdict(kind, items, ready):
    if not items:
        return ('未运行','muted')
    if not ready or not all(items):
        return ('保护未确认','warn')
    return ('网络命名空间已隔离','good')


class ProbeFailure(RuntimeError):
    """Safe diagnostic for display without raw command output."""


def explain(message):
    for line in message.splitlines():
        match = re.fullmatch(r'(tun|proxy) 出口 ([A-Za-z]{2}) 不在允许列表', line.strip())
        if match:
            route, country = match.groups()
            label = '系统 TUN' if route == 'tun' else '代理'
            try:
                allowed = json.loads(CONFIG.read_text())['allowed_countries']
                codes = '、'.join(c for c in allowed if re.fullmatch('[A-Z]{2}', c))
            except (OSError, ValueError, KeyError, TypeError):
                codes = ''
            hint = f'允许的出口为 {codes}。' if codes else '该地区不在允许列表中。'
            return f'{label} 出口为 {country.upper()}。{hint}请检查对应线路后重试。'
        if line.strip() in ('系统时区与配置不符','检测到全局 IPv6 地址','GNOME 系统代理不匹配',
                            'tun 出口无法验证','proxy 出口无法验证','守护启动超时'):
            return line.strip() + '。请检查高级设置后重试。'
    return ''


def test(cli):
    result = subprocess.run([str(cli),'test'], stdin=subprocess.DEVNULL,
                            capture_output=True, text=True, timeout=120)
    if result.returncode or not all(tag in result.stdout for tag in ('Code PASS','Desktop PASS')):
        reason = explain(result.stderr) if isinstance(result.stderr,str) else ''
        raise ProbeFailure(reason or '隔离自检未通过，请检查网络、直连锁和守护服务。')
    return (CONFIG.stat().st_mtime_ns, time.monotonic())
