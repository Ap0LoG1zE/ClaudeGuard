#!/bin/bash
# Run ONLY on a disposable test VM. The supplied lock affects every user.
set -euo pipefail
[[ ${1:-} = --disposable-vm && $EUID = 0 ]] || { echo "Requires a disposable VM and --disposable-vm"; exit 2; }
cd "$(dirname "$0")"
test ! -e /sys/fs/bpf/claudeguard
dir=$(mktemp -d)
trap 'python3 -c "import shutil,sys; shutil.rmtree(sys.argv[1])" "$dir"' EXIT
mkdir -p "$dir/claude/versions"
cp /usr/bin/python3 "$dir/claude-desktop"
cp /usr/bin/python3 "$dir/claude/versions/1"
cat > "$dir/demo.py" <<'PY'
import socket, sys
locked = sys.argv[1] == 'locked'
listener = socket.socket()
listener.bind(('0.0.0.0',0))
listener.listen()
for ip in ('127.0.0.1','127.0.0.2'):
    with socket.socket() as client:
        client.settimeout(2)
        try:
            client.connect((ip,listener.getsockname()[1]))
            listener.accept()[0].close()
        except PermissionError:
            if not locked or ip == '127.0.0.1':raise
        else:
            if locked and ip != '127.0.0.1':raise SystemExit('lock ineffective')
try:
    socket.socket(socket.AF_INET,socket.SOCK_DGRAM).close()
except PermissionError:
    if not locked:raise
else:
    if locked:raise SystemExit('UDP allowed')
PY
demo(){
    "$dir/claude-desktop" "$dir/demo.py" "$1"
    "$dir/claude/versions/1" "$dir/demo.py" "$1"
}
demo free
./direct-lock.sh apply
trap './direct-lock.sh remove; python3 -c "import shutil,sys; shutil.rmtree(sys.argv[1])" "$dir"' EXIT
demo locked
/usr/bin/python3 "$dir/demo.py" free
./direct-lock.sh remove
demo free
echo PASS
