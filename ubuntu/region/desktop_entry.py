"""Claude desktop integration for this user. No credentials or profile changes."""
from pathlib import Path
import re
import sys
import subprocess
import time
from system_region import atomic

ROOT = Path(__file__).resolve().parent
MENU = ROOT / 'claude-menu'
ENTRY = Path.home() / '.local/share/applications/com.anthropic.Claude.desktop'
ONCE = Path.home() / '.config/autostart/region-claude-once.desktop'


def fix_entry():
    if not ENTRY.is_file() or ENTRY.is_symlink():
        return
    raw = ENTRY.read_text()
    updated = re.sub(r'^Exec=(?:/usr/bin/)?claude-desktop(?= |$)',
                     lambda _: f'Exec="{MENU}"', raw, flags=re.M)
    if raw != updated and ENTRY.read_text() == raw:
        atomic(ENTRY, updated)


def undo():
    if ENTRY.is_file() and not ENTRY.is_symlink():
        raw = ENTRY.read_text()
        updated = re.sub(r'^Exec=' + re.escape(f'"{MENU}"') + r'(?= |$)',
                         'Exec=claude-desktop', raw, flags=re.M)
        if raw != updated and ENTRY.read_text() == raw:
            atomic(ENTRY, updated)
    if ONCE.is_file() and str(ROOT/'desktop_entry.py') in ONCE.read_text():
        schedule(False)


def schedule(on):
    if on:
        atomic(ONCE, '[Desktop Entry]\nType=Application\nName=Claude Desktop (once)\n'
               f'Exec=/usr/bin/python3 "{ROOT}/desktop_entry.py" login\nTerminal=false\n')
    else:
        ONCE.unlink(missing_ok=True)


def launch():
    subprocess.run(['systemd-run', '--user', '--quiet', '--collect',
                    '--property=Type=exec', '--property=PartOf=graphical-session.target',
                    str(MENU)], check=True)


def health(data):
    if not 0 <= time.time() - data['updated'] < data['ttl']:
        return '状态过期', 'warn'
    if data.get('healthy') and data.get('state') == 'healthy':
        return '已通过', 'good'
    return ('检查中' if data.get('state') == 'checking' else '未通过'), 'warn'


def login():
    try:
        ONCE.unlink()
    except FileNotFoundError:
        return
    # Give the desktop network and the user's guard time to initialize.
    subprocess.run(['systemctl','--user','start','claude-guard.service'], check=True)
    import json
    state = Path.home() / '.local/state/claude-guard/status.json'
    for _ in range(45):
        try:
            ready = health(json.loads(state.read_text()))[1] == 'good'
        except (OSError, ValueError, KeyError, TypeError):
            ready = False
        if ready:
            launch()
            return
        time.sleep(2)
    raise RuntimeError('ClaudeGuard for Ubuntu 尚未通过检查，请在系统区域切换中查看网络状态。')


if __name__ == '__main__':
    import entries
    if sys.argv[1:] == ['fix']:
        if (entries.STATE/'enabled').exists():
            entries.sync(True)
        else:
            fix_entry()
    elif sys.argv[1:] == ['integrate']:
        entries.configure(True)
    elif sys.argv[1:] == ['restore-entries']:
        entries.configure(False)
    elif sys.argv[1:] == ['undo']:
        entries.configure(False)
        undo()
    elif sys.argv[1:] == ['login']:
        try:
            login()
        except (RuntimeError, OSError, subprocess.CalledProcessError) as exc:
            subprocess.run(['notify-send','Claude 未自动打开',str(exc)])
            raise
    else:
        raise SystemExit('Use fix, undo or login')
