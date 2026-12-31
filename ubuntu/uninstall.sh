#!/bin/bash
set -eu
: "${HOME:?}"
units="$HOME/.config/systemd/user"
if [[ -e "$HOME/.local/state/region-switch/original.json" && -f "$HOME/.local/share/claude-guard/region/system_region.py" ]]; then
    echo "请先在系统区域切换面板中恢复原设置"; exit 1
fi
live=false
if [ -S "${XDG_RUNTIME_DIR:-/nonexistent}/bus" ] && [ "$HOME" = "$(getent passwd "$(id -u)" | cut -d: -f6)" ]; then
    live=true
    if [[ -n "$(systemctl --user list-units --no-legend 'claudeguard-*.scope')" ]]; then
        echo "请先退出受保护应用，再卸载"; exit 1
    fi
    if [[ -f "$HOME/.local/share/claude-guard/region/desktop_entry.py" ]]; then
        systemctl --user disable --now claude-guard-watch.service region-login.service region-claude-menu.path
        systemctl --user stop region-claude-menu.service
    fi
    systemctl --user disable --now claude-guard.service claude-guard-tray.service
    systemctl --user stop claude-guard-inbox.service
fi
if [[ -f "$HOME/.local/share/claude-guard/region/desktop_entry.py" ]]; then
    /usr/bin/python3 "$HOME/.local/share/claude-guard/region/desktop_entry.py" undo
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
(home/'.local/share/icons/hicolor/scalable/apps/io.github.ClaudeGuard.RegionPanel.svg').unlink(missing_ok=True)
(home/'.local/share/applications/io.github.ClaudeGuard.RegionPanel.desktop').unlink(missing_ok=True)
for mode in ['panel','desktop','browser','check','clean','tray','stack-only']:
    (home/f'.local/share/applications/claude-guard-{mode}.desktop').unlink(missing_ok=True)
for unit in ['region-login.service','region-claude-menu.path','region-claude-menu.service','claude-guard.service','claude-guard-node.service','claude-guard-inbox.service','claude-guard-tray.service','claude-guard-watch.service','claudeguard.slice']:
    (home/'.config/systemd/user'/unit).unlink(missing_ok=True)
PY
if $live; then systemctl --user daemon-reload; fi
echo "已保留隔离浏览器数据、配置、日志、上传目录和管理员策略。"
