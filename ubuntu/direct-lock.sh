#!/bin/bash
# Staged replacement keeps the old links pinned until both replacements attach.
set -euo pipefail
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
cd "$(dirname "$0")"
pins=/sys/fs/bpf/claudeguard
marker=/run/claude-guard-lock.active
receipt=/run/claude-guard-lock.links
status(){
    local link info
    for link in cg_connect cg_create cg_fork; do
        info=$(bpftool -j link show pinned "$1/$link" || true)
        [[ "$info" == *'"prog_type":"lsm"'* ]] || return 1
        echo "$link $info"
    done
}
clean(){
    local link
    for link in cg_connect cg_create cg_fork; do
        if [ -e "$1/$link" ]; then unlink "$1/$link"; fi
    done
    if [ -d "$1" ]; then rmdir "$1"; fi
}
fingerprint(){
    sha256sum direct-lock.bpf.o || return 1
    status "$pins"
}
case "${1:-status}" in
    apply|replace)
        grep -qw bpf /sys/kernel/security/lsm
        test -e /sys/kernel/btf/vmlinux
        stage=/sys/fs/bpf/claudeguard_next
        clean "$stage"
        if ! bpftool prog loadall direct-lock.bpf.o "$stage" autoattach || ! status "$stage"; then
            clean "$stage"
            exit 1
        fi
        clean "$pins"
        mv "$stage" "$pins"
        fingerprint > "$receipt"
        echo 'v2 tcp4:127.0.0.1:17897' > "$marker"
        chmod 644 "$marker" ;;
    status) status "$pins" ;;
    audit)
        grep -Fxq 'v2 tcp4:127.0.0.1:17897' "$marker"
        fingerprint | cmp - "$receipt" ;;
    remove)
        clean "$pins"
        clean /sys/fs/bpf/claudeguard_next
        rm -f "$marker" "$receipt" ;;
    *) exit 2 ;;
esac
