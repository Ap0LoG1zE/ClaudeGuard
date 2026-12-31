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
cp /usr/bin/python3 "$dir/codex"
cp /usr/bin/python3 "$dir/ChatGPT"
cp /usr/bin/python3 "$dir/claude/versions/1"
cat > "$dir/demo.py" <<'PY'
import socket, sys
locked = sys.argv[1] == 'locked'
for ip,port in [('127.0.0.1',17897),('127.0.0.2',17897),('127.0.0.1',0)]:
    denied = locked and (ip, port) != ('127.0.0.1',17897)
    with socket.socket() as listener, socket.socket() as client:
        listener.setsockopt(socket.SOL_SOCKET,socket.SO_REUSEADDR,1)
        listener.bind(('0.0.0.0',port))
        listener.listen()
        client.settimeout(2)
        try:
            client.connect((ip,listener.getsockname()[1]))
            listener.accept()[0].close()
        except PermissionError:
            if not denied: raise
        else:
            if denied: raise SystemExit('lock ineffective')
try:
    socket.socket(socket.AF_INET,socket.SOCK_DGRAM).close()
except PermissionError:
    if not locked:raise
else:
    if locked:raise SystemExit('UDP allowed')
PY
demo(){
    "$dir/claude-desktop" "$dir/demo.py" "$1"
    "$dir/codex" "$dir/demo.py" "$1"
    "$dir/ChatGPT" "$dir/demo.py" "$1"
    "$dir/claude/versions/1" "$dir/demo.py" "$1"
}
demo free
./direct-lock.sh apply
./direct-lock.sh audit
./direct-lock.sh replace
./direct-lock.sh audit
trap './direct-lock.sh remove; python3 -c "import shutil,sys; shutil.rmtree(sys.argv[1])" "$dir"' EXIT
demo locked
"$dir/codex" -c 'import subprocess,sys;subprocess.run(["/usr/bin/python3",sys.argv[1],"locked"],check=True)' "$dir/demo.py"
/usr/bin/python3 "$dir/demo.py" free
./direct-lock.sh remove
demo free
echo PASS
