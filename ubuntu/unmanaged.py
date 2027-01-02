"""Identify unmanaged native clients without reading argv, environment or tokens."""
import os
from pathlib import Path
import subprocess
import time
from region.session_check import evidence
from supervisor import managed_sessions

NAMES = {'desktop':'Claude Desktop','code':'Claude Code',
         'codex':'Codex CLI','codex-desktop':'Codex Desktop'}
BINARIES = {'claude-desktop':'desktop','claude':'code','codex':'codex',
            'ChatGPT':'codex-desktop','Codex':'codex-desktop','codex-desktop':'codex-desktop'}


def identify(exe):
    if str(exe).startswith('/usr/lib/chatgpt/') and exe.name=='codex':
        return 'codex-desktop'
    if exe.parent.name=='versions' and exe.parent.parent.name=='claude':
        return 'code'
    return BINARIES.get(exe.name)


def scan(root=Path('/proc')):
    sessions = managed_sessions()
    found = {}
    for p in root.glob('[0-9]*'):
        try:
            if p.stat().st_uid!=os.getuid():
                continue
            exe = (p/'exe').readlink()
            kind = identify(exe)
            if not kind:
                continue
            start = (p/'stat').read_text().rsplit(')',1)[1].split()[19]
            try:
                protected = evidence(p,kind,sessions)
            except PermissionError:
                protected = False
            if not protected:
                found.setdefault(kind,set()).add((p.name,start))
        except (OSError,ValueError,IndexError):
            continue
    return found


def confirm(kind):
    result = subprocess.run(['zenity','--question','--title=ClaudeGuard for Ubuntu',
        '--text='+NAMES[kind]+' 未从 Guard 启动。请保存工作并完全退出该应用。确认后将复查并打开新会话，不重放原命令或参数。',
        '--ok-label=已退出，受管启动','--cancel-label=稍后','--default-cancel'])
    if result.returncode:
        return
    if kind in scan():
        subprocess.run(['notify-send','ClaudeGuard for Ubuntu','应用仍在运行，未启动第二个实例。请完全退出后点击原图标或使用保护面板。'])
        return
    cli = Path(__file__).resolve().parent/'claude-guard'
    if not cli.is_file():
        cli = Path.home()/'.local/bin/claude-guard'
    command = [str(cli),kind]
    if kind in ('code','codex'):
        command = ['x-terminal-emulator','-e',*command]
    subprocess.run(['systemd-run','--user','--collect','--quiet','--',*command],
                   cwd=Path.home(),check=True)


def watch():
    seen = set()
    while True:
        current = set(scan())
        for kind in sorted(current-seen):
            if kind in scan():
                confirm(kind)
        seen = current
        time.sleep(1)


if __name__=='__main__':
    watch()
