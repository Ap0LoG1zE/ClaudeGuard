"""Check both HTTP proxy and transparent TCP paths inside the managed network."""
import os
import socket
import subprocess
import sys
from pathlib import Path

if {name for _, name in socket.if_nameindex()} != {"lo"}:
    raise SystemExit("意外的外部网络接口")
if int(Path('/proc/self/status').read_text().split('CapEff:')[1].split()[0],16):
    raise SystemExit("应用仍有网络管理权限")
url = 'https://www.cloudflare.com/cdn-cgi/trace'
for direct in (False, True):
    args = ['curl','-q','-fsS','-m','12','-o','/dev/null']
    if direct:
        args.extend(['--proxy','','--noproxy','*','-4'])
    subprocess.run([*args,url],check=True)
print('Desktop' if len(sys.argv)>1 else 'Code','PASS 仅回环接口，显式代理及透明 TCP 均通过')
