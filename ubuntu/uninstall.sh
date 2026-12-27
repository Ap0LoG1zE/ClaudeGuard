#!/bin/bash
set -eu
: "${HOME:?}"
units="$HOME/.config/systemd/user"
live=false
if [ -S "${XDG_RUNTIME_DIR:-/nonexistent}/bus" ] && [ "$HOME" = "$(getent passwd "$(id -u)" | cut -d: -f6)" ]; then
    live=true
    if [[ -n "$(systemctl --user list-units --no-legend 'claudeguard-*.scope')" ]]; then
        echo "请先退出受保护应用，再卸载"; exit 1
    fi
    systemctl --user disable --now claude-guard.service claude-guard-tray.service
    systemctl --user stop claude-guard-inbox.service
fi
python3 - <<'PY'
from pathlib import Path
import shutil
home=Path.home()
base=home/'.local/share/claude-guard'
if base.is_symlink():raise SystemExit('拒绝删除符号链接目录')
if base.exists() and not (base/'guard.py').is_file():raise SystemExit('未识别安装目录')
if base.exists():shutil.rmtree(base)
(home/'.local/bin/claude-guard').unlink(missing_ok=True)
for mode in ['desktop','browser','check','clean','tray','stack-only']:
    (home/f'.local/share/applications/claude-guard-{mode}.desktop').unlink(missing_ok=True)
for unit in ['claude-guard.service','claude-guard-node.service','claude-guard-inbox.service','claude-guard-tray.service','claudeguard.slice']:
    (home/'.config/systemd/user'/unit).unlink(missing_ok=True)
PY
if $live; then systemctl --user daemon-reload; fi
echo "已保留隔离浏览器数据、配置、日志、上传目录和管理员策略。"
