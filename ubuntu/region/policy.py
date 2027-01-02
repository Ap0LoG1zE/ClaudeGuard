"""The system lock is shared by all users. Never take its port from user settings."""
from pathlib import Path

PORT = 17897
MARKER = Path('/run/claude-guard-lock.active')


def installed():
    try:
        return MARKER.read_bytes() == f'v2 tcp4:127.0.0.1:{PORT}\n'.encode()
    except OSError:
        return False


def verified():
    """A successful root-side audit must refer to the current slice, not a prior login."""
    import os
    import time
    uid = os.getuid()
    stamp = Path(f'/run/claude-guard-audit-{uid}')
    group = Path(f'/sys/fs/cgroup/user.slice/user-{uid}.slice/user@{uid}.service/claudeguard.slice')
    try:
        return (installed() and stamp.stat().st_uid==0 and
                0 <= time.time()-stamp.stat().st_mtime < 35 and
                stamp.read_text()==str(group.stat().st_ino))
    except (OSError,ValueError):
        return False
