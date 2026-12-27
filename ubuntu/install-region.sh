#!/bin/bash
# Shared staging for the user install and the Debian package.
set -euo pipefail
cd "$(dirname "$0")"
lib=$1 units=$2 apps=$3 cli=$4
install -d "$lib/region" "$units" "$apps"
install -m644 region/{panel,system_region,launch,desktop_entry,code_check}.py "$lib/region/"
install -m755 region/claude-menu "$lib/region/"
install -m644 region/{region-login.service,region-claude-menu.path} "$units/"
dir='%h/.local/share/claude-guard'
if [[ $cli == /usr/bin/claude-guard ]]; then dir=/usr/lib/claude-guard; fi
cat > "$units/region-claude-menu.service" <<UNIT
[Unit]
Description=Update the user Claude Desktop launcher
[Service]
Type=oneshot
ExecStart=/usr/bin/python3 "$dir/region/desktop_entry.py" fix
UNIT
cat > "$apps/claude-guard-panel.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=ClaudeGuard · 系统区域切换
Exec="$cli" panel
Icon=preferences-system-time
Categories=Utility;
Terminal=false
DESKTOP
