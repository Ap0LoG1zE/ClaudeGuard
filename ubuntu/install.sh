#!/bin/bash
set -eu
[ "$(uname -m)" = x86_64 ] || { echo "仅支持 x86_64"; exit 1; }
cd "$(dirname "$0")"
base="$HOME/.local/share/claude-guard"
apps="$HOME/.local/share/applications"
cfg="$HOME/.config/claude-guard"
for tool in cc bwrap curl notify-send python3; do command -v "$tool" >/dev/null; done
mkdir -p "$base" "$cfg" "$apps" "$HOME/.local/bin"
cc -Wall -Wextra -O2 restrict.c -o "$base/restrict"
python3 -m venv "$base/venv"
"$base/venv/bin/python" -m pip install --only-binary=:all: pypdf==7.4.2
cp -r browser.py bridge.py strict_node.py uploads.py stack.py signals.py tray.py icons ../THIRD_PARTY_NOTICES-*.txt config.example.json health.py supervisor.py guard.py probe.py ../src/{sanitize_uploads.py,claudeguard_sanitize} ../LICENSE "$base/"
if [[ ! -e "$cfg/config.json" ]]; then cp config.example.json "$cfg/config.json"; fi
cat > "$HOME/.local/bin/claude-guard" <<'EOF'
#!/bin/bash
base="$HOME/.local/share/claude-guard"
exec "$base/venv/bin/python" "$base/guard.py" "$@"
EOF
chmod +x "$HOME/.local/bin/claude-guard"
for mode in desktop browser check clean tray stack-only; do
    case "$mode" in
        tray) name="ClaudeGuard · 守护面板";;
        stack-only) name="ClaudeGuard · 启动 Clash 与守护";;
        browser) name="ClaudeGuard · 隔离浏览器";;
        desktop) name="ClaudeGuard · Claude 桌面版";;
        check) name="ClaudeGuard · 检查出口";;
        clean) name="ClaudeGuard · 清理文件";;
    esac
    cat > "$apps/claude-guard-$mode.desktop" <<EOF
[Desktop Entry]
Name=$name
Type=Application
Icon=$base/icons/cg-healthy.svg
Exec="$HOME/.local/bin/claude-guard" $mode
Categories=Utility;
Terminal=false
EOF
done
mkdir -p "$HOME/.config/systemd/user"
cp claudeguard.slice claude-guard*.service "$HOME/.config/systemd/user/"
./install-region.sh "$base" "$HOME/.config/systemd/user" "$apps" "$HOME/.local/bin/claude-guard"
if [ -S "${XDG_RUNTIME_DIR:-/nonexistent}/bus" ] && [ "$HOME" = "$(getent passwd "$(id -u)" | cut -d: -f6)" ]; then
    systemctl --user daemon-reload
    systemctl --user try-restart claude-guard.service claude-guard-tray.service
fi
