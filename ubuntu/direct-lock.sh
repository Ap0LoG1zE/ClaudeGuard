#!/bin/bash
# Root only. This script never edits vendor profiles or the global firewall.
set -euo pipefail
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
cd "$(dirname "$0")"
pins=/sys/fs/bpf/claudeguard
status(){
    local link info
    for link in cg_connect cg_create; do
        # Some bpftool builds return 255 even after successfully printing a link.
        info=$(bpftool -j link show pinned "$pins/$link" || true)
        [[ "$info" == *'"prog_type":"lsm"'* ]] || return 1
        echo "$link $info"
    done
}
remove(){
    for link in cg_connect cg_create; do
        if [ -e "$pins/$link" ]; then unlink "$pins/$link"; fi
    done
    if [ -d "$pins" ]; then rmdir "$pins"; fi
    if [ -f /run/claude-guard-lock.active ]; then unlink /run/claude-guard-lock.active; fi
}
case "${1:-status}" in
    apply)
        grep -qw bpf /sys/kernel/security/lsm
        test -e /sys/kernel/btf/vmlinux
        test ! -e "$pins" || { echo "策略目录已存在，请先检查"; exit 1; }
        if ! bpftool prog loadall direct-lock.bpf.o "$pins" autoattach || ! status; then
            remove
            exit 1
        fi
        touch /run/claude-guard-lock.active ;;
    status) status ;;
    remove) remove ;;
    *) echo "apply | status | remove"; exit 2 ;;
esac
