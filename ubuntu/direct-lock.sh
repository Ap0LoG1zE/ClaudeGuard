#!/bin/bash
# Optional machine-wide policy. Only manage the unmodified Ubuntu vendor profile.
set -euo pipefail
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
cd "$(dirname "$0")"
target=/etc/apparmor.d/claude-desktop
backup=/var/lib/claude-guard
vendor=2e940d98075755fcf0c5e39dd8b0126a5f58f6daf59b2d9911509b9e6a9f9d42
case "${1:-check}" in
check) apparmor_parser -Q -T direct-lock.apparmor; exit ;;
status) grep -q '^profile claudeguard-code ' "$target" && echo "policy installed" || echo "policy absent"; exit ;;
apply|remove) [ "$EUID" = 0 ] || { echo "需要管理员权限"; exit 1; } ;;
*) echo "check | status | apply | remove"; exit 2 ;;
esac
exec 9>/run/claude-guard-policy.lock
flock -n 9
if [ "$1" = apply ]; then
    [ "$(cat /sys/kernel/security/apparmor/features/network_v8/af_inet)" = yes ]
    [ ! -s /etc/apparmor.d/local/claude-desktop ] || { echo "检测到已有本地策略，停止"; exit 1; }
    echo "$vendor  $target" | sha256sum -c -
    [ ! -e "$backup/vendor" ] || { echo "备份已存在，请先检查原策略"; exit 1; }
    install -d -m 700 "$backup"
    install -m 600 direct-lock.apparmor "$backup/policy"
    apparmor_parser -Q -T "$backup/policy"
    install -m 600 "$target" "$backup/vendor"
    if ! apparmor_parser -r -T "$backup/policy" || ! install -m 644 "$backup/policy" "$target"; then
        install -m 644 "$backup/vendor" "$target"
        apparmor_parser -r -T "$target"
        echo "安装失败，保留备份供检查"; exit 1
    fi
else
    cmp "$target" "$backup/policy" || { echo "策略已发生变化，拒绝覆盖"; exit 1; }
    echo "$vendor  $backup/vendor" | sha256sum -c -
    apparmor_parser -r -T "$backup/vendor"
    echo 'profile claudeguard-code {}' | apparmor_parser -R
    install -m 644 "$backup/vendor" "$target"
    unlink "$backup/vendor"
    unlink "$backup/policy"
fi
echo "已更新 AppArmor，请重新启动相关应用"
