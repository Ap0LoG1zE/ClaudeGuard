#!/bin/bash
# Shared staging for the user install and the Debian package.
set -euo pipefail
cd "$(dirname "$0")"
lib=$1 units=$2 apps=$3 cli=$4
install -d "$lib/region" "$units" "$apps"
install -Dm644 icons/io.github.ClaudeGuard.RegionPanel.svg "$apps/../icons/hicolor/scalable/apps/io.github.ClaudeGuard.RegionPanel.svg"
install -m644 region/{entries,panel,system_region,launch,desktop_entry,policy,code_check,session_check}.py "$lib/region/"
install -m755 region/codex-menu region/claude-menu "$lib/region/"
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
cat > "$apps/io.github.ClaudeGuard.RegionPanel.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=ClaudeGuard for Ubuntu
Comment=保护与隔离、区域切换、网络检查和文件清理
Keywords=Claude;Code;Chrome;Clash;区域检测;系统区域切换;守护;隔离浏览器;检查出口;清理文件;
Exec="$cli" panel
Icon=io.github.ClaudeGuard.RegionPanel
StartupWMClass=io.github.ClaudeGuard.RegionPanel
Categories=Utility;
Terminal=false
DESKTOP
