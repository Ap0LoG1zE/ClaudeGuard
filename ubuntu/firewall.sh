#!/bin/bash
# Run as administrator only for apply/remove. The UID must own the user session.
set -euo pipefail
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
uid=${2:-${SUDO_UID:-$(id -u)}}
[[ $uid =~ ^[1-9][0-9]*$ ]] || exit 2
group="user.slice/user-$uid.slice/user@$uid.service/claudeguard.slice"
table="claudeguard_$uid"
rules(){
    cat <<EOF
add table inet $table
flush table inet $table
add chain inet $table output { type filter hook output priority 0; policy accept; }
add rule inet $table output socket cgroupv2 level 4 "$group" oifname != "lo" counter drop
EOF
}
case "${1:-print}" in
  print) rules ;;
  apply)
    test -d "/sys/fs/cgroup/$group" || { echo "请先启动 claudeguard.slice"; exit 1; }
    rules | nft -c -f -
    rules | nft -f - ;;
  remove) nft delete table inet "$table" ;;
  status) nft list table inet "$table" ;;
  *) exit 2 ;;
esac
