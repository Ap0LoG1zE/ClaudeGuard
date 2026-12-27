#!/bin/bash
set -euo pipefail
umask 022
cd "$(dirname "$0")"
[ "$(dpkg --print-architecture)" = amd64 ]
version=0.2.2+ubuntu4
out="${1:-../dist}"
mkdir -p "$out"
root=$(mktemp -d)
trap 'python3 -c "import shutil,sys; shutil.rmtree(sys.argv[1])" "$root"' EXIT
lib="$root/usr/lib/claude-guard"
units="$root/usr/lib/systemd/user"
apps="$root/usr/share/applications"
doc="$root/usr/share/doc/claude-guard"
mkdir -p "$lib/claudeguard_sanitize" "$root/usr/bin" "$units" "$apps" "$root/DEBIAN" "$doc"
install -m 644 browser.py bridge.py strict_node.py verify_strict.py guard.py health.py probe.py signals.py stack.py supervisor.py tray.py uploads.py config.example.json ../src/sanitize_uploads.py "$lib"
install -m 644 ../src/claudeguard_sanitize/*.py "$lib/claudeguard_sanitize"
mkdir -p "$lib/icons"
install -m 644 icons/*.svg "$lib/icons"
install -m 644 ../LICENSE "$doc/copyright"
install -m 644 direct-lock.bpf.c "$doc/"
install -m 644 ../THIRD_PARTY_NOTICES-*.txt README.md TESTING.md "$doc"
./build-lock.sh "$lib/direct-lock.bpf.o"
install -D -m 644 claude-guard-lock.system "$root/usr/lib/systemd/system/claude-guard-lock.service"
install -m 755 direct-lock.sh firewall.sh "$lib"
cc -Wall -Wextra -Werror -O2 -D_FORTIFY_SOURCE=2 -fstack-protector-strong -Wl,-z,relro,-z,now -s restrict.c -o "$lib/restrict"
for f in claude-guard*.service claudeguard.slice; do
    sed -e 's|%h/.local/bin/claude-guard|/usr/bin/claude-guard|g' -e 's|%h/.local/share/claude-guard|/usr/lib/claude-guard|g' "$f" > "$units/$f"
done
cat > "$lib/claude-guard" <<'EOF'
#!/bin/sh
exec /usr/bin/python3 /usr/lib/claude-guard/guard.py "$@"
EOF
chmod 755 "$lib/claude-guard"
ln -s ../lib/claude-guard/claude-guard "$root/usr/bin/claude-guard"
for mode in desktop browser check clean tray stack-only; do
    case "$mode" in
        tray) name="守护面板";;
        stack-only) name="启动 Clash 与守护";;
        browser) name="隔离浏览器";;
        desktop) name="Claude 桌面版";;
        check) name="检查出口";;
        clean) name="清理文件";;
    esac
    cat > "$apps/claude-guard-$mode.desktop" <<EOF
[Desktop Entry]
Name=ClaudeGuard · $name
Type=Application
Icon=/usr/lib/claude-guard/icons/cg-healthy.svg
Exec=/usr/bin/claude-guard $mode
Categories=Utility;
Terminal=false
EOF
done
./install-region.sh "$lib" "$units" "$apps" /usr/bin/claude-guard
desktop-file-validate "$apps"/*.desktop
cat > "$root/DEBIAN/control" <<EOF
Package: claude-guard
Version: $version
Section: utils
Priority: optional
Architecture: amd64
Maintainer: ClaudeGuard Ubuntu contributors <noreply@users.noreply.github.com>
Depends: libc6, python3 (>= 3.11), python3-gi, python3-yaml, python3-pypdf, gir1.2-gtk-3.0, gir1.2-appindicator3-0.1 | gir1.2-ayatanaappindicator3-0.1, bubblewrap, curl, libnotify-bin, iproute2, systemd, procps, libglib2.0-bin, xdg-utils, fontconfig, tzdata, util-linux, gir1.2-gtk-4.0, gir1.2-adw-1 (>= 1.5), zenity, accountsservice, locales, gsettings-desktop-schemas, dbus-user-session
Suggests: runc, bpftool, nftables, google-chrome-stable, fonts-droid-fallback
Description: Claude network supervisor and upload metadata cleaner
 User-session launcher, GTK tray and optional system policy for Ubuntu.
EOF
dpkg-deb --root-owner-group --build "$root" "$out/claude-guard_${version}_amd64.deb"
