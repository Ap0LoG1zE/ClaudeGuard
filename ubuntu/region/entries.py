"""Reversible, per-user overrides for stock desktop launchers."""
from pathlib import Path
import re
import json
from system_region import atomic

ROOT = Path(__file__).resolve().parent
SYSTEM = Path('/usr/share/applications')
USER = Path.home()/'.local/share/applications'
STATE = Path.home()/'.local/state/claude-guard/desktop-entries'
TARGETS = {'chatgpt.desktop': 'chatgpt', 'codex-desktop.desktop':'codex-desktop',
           'com.anthropic.Claude.desktop':'claude-desktop'}


def sync(enable):
    for filename,exe in TARGETS.items():
        dest = USER/filename
        record = STATE/filename
        if dest.is_symlink() or record.is_symlink():
            continue
        existing = dest.read_text() if dest.is_file() else None
        saved = json.loads(record.read_text()) if record.is_file() else None
        if not enable:
            if saved and existing == saved['generated']:
                if saved['original'] is None:
                    dest.unlink()
                else:
                    atomic(dest,saved['original'])
                record.unlink()
            continue
        stock = SYSTEM/filename
        original = existing
        if saved and existing == saved['generated']:
            original = saved['original']
        if original is None and not stock.is_file():
            continue
        source = stock.read_text() if original is None else original
        menu = ROOT/('claude-menu' if exe=='claude-desktop' else 'codex-menu')
        updated = re.sub(r'^Exec=(?:/usr/bin/)?'+re.escape(exe)+r'(?= |$)',
                         lambda _: f'Exec="{menu}"',source,flags=re.M)
        if source==updated or existing==updated:
            continue
        atomic(record,json.dumps(dict(original=original,generated=updated)))
        atomic(dest,updated)


def configure(enable):
    flag = STATE/'enabled'
    if enable:
        atomic(flag,'1')
    else:
        flag.unlink(missing_ok=True)
    sync(enable)
