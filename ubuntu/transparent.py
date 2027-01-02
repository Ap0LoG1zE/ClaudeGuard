"""One private IPv4 TCP network per application tree. No host network device."""
import asyncio as aio
import ipaddress
import os
from pathlib import Path
import re
import socket
import struct
import subprocess
import sys

import ports
from bridge import LOCAL, relay
from region.policy import PORT

REDIRECT = 17898
POOL = ipaddress.ip_network('198.18.0.0/15')


from runtime import sandbox


class Names(aio.DatagramProtocol):
    """Resolve A records to per-session tokens. The proxy resolves the real name."""
    def __init__(self):
        self.hosts = {}
        self.tokens = {}

    def connection_made(self, transport):
        self.transport = transport

    def answer(self, packet):
        if len(packet) < 17 or packet[2] & 0xf8 or packet[4:6] != b'\x00\x01':
            raise ValueError
        pos, labels = 12, []
        while pos < len(packet) and packet[pos]:
            size = packet[pos]
            label = packet[pos+1:pos+1+size]
            if size != len(label) or not re.fullmatch(rb'[a-zA-Z0-9_-]{1,63}',label):
                raise ValueError
            labels.append(label.decode().lower())
            pos += size+1
        if not labels or pos > 266 or pos+5 > len(packet):
            raise ValueError
        name = '.'.join(labels)
        answer = b''
        if packet[pos+1:pos+5] == b'\x00\x01\x00\x01':
            if name not in self.tokens:
                if len(self.tokens) >= 32768:
                    raise ValueError
                token = POOL[len(self.tokens)+1]
                self.tokens[name] = token
                self.hosts[token] = name
            answer = struct.pack('!HHHIH',0xc00c,1,1,15,4)+self.tokens[name].packed
        return (packet[:2]+struct.pack('!HHHHH',0x8180,1,int(bool(answer)),0,0)
                +packet[12:pos+5]+answer)

    def datagram_received(self, data, addr):
        try:
            self.transport.sendto(self.answer(data),addr)
        except ValueError:
            pass


async def tunnel(path, target):
    reader, writer = await aio.open_unix_connection(path)
    try:
        writer.write(f'CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n'.encode())
        await writer.drain()
        response = await reader.readuntil(b'\r\n\r\n')
        if not re.match(rb'HTTP/1\.[01] 200(?: |\r)',response):
            raise OSError('上游拒绝 CONNECT')
        return reader, writer
    except BaseException:
        writer.close()
        raise


async def redirect(reader, writer, path, names):
    try:
        # Linux SO_ORIGINAL_DST, sockaddr_in in network byte order.
        original = writer.get_extra_info('socket').getsockopt(socket.SOL_IP,80,16)
        ip = ipaddress.IPv4Address(original[4:8])
        port = int.from_bytes(original[2:4],'big')
        host = names.hosts.get(ip) if ip in POOL else str(ip)
        if not host or ip.is_loopback or ip.is_multicast or ip.is_unspecified or not port:
            return
        await relay(reader,writer,lambda: tunnel(path,f'{host}:{port}'))
    except (OSError,aio.IncompleteReadError,aio.LimitOverrunError):
        pass
    finally:
        writer.close()


def configure(path):
    if os.getpid()!=1 or os.geteuid()!=0 or {n for _,n in socket.if_nameindex()} != {'lo'}:
        raise RuntimeError('要求非 root 私有网络')
    subprocess.run(['/usr/sbin/ip','link','set','lo','up'],check=True)
    subprocess.run(['/usr/sbin/ip','route','add','default','dev','lo','src',LOCAL],check=True)
    resolv = Path(path).with_name('resolv.conf')
    resolv.write_text('nameserver 127.0.0.1\noptions attempts:1 timeout:1\n')
    subprocess.run(['/usr/bin/mount','--bind',str(resolv),'/etc/resolv.conf'],check=True)
    rules = f"""table inet cg {{
 set local_tcp {{ type inet_service; }}
 chain cg_out {{
  type nat hook output priority dstnat; policy accept;
  ip daddr != 127.0.0.0/8 meta l4proto tcp redirect to :{REDIRECT}
 }}
 chain guard {{
  type filter hook output priority filter; policy accept;
  meta nfproto ipv6 reject
  ct state established,related accept
  ip daddr 127.0.0.1 udp dport 53 accept
  meta l4proto udp drop
  ip daddr 127.0.0.1 tcp dport @local_tcp accept
  ct state new ip daddr 127.0.0.0/8 tcp dport != {{ {PORT}, {REDIRECT} }} reject
 }}
}}"""
    subprocess.run(['/usr/sbin/nft','-f','-'],input=rules,text=True,check=True)


async def inside(path, app, uid, gid, command):
    configure(path)
    names = Names()
    dns, _ = await aio.get_running_loop().create_datagram_endpoint(
        lambda: names,local_addr=(LOCAL,53))
    async def forward(r,w):
        await relay(r,w,lambda: aio.open_unix_connection(path))
    proxy = await aio.start_server(forward,LOCAL,PORT)
    raw = await aio.start_server(lambda r,w:redirect(r,w,path,names),LOCAL,REDIRECT)
    async with proxy,raw,ports.active(path,app,inside=True):
        try:
            child = await aio.create_subprocess_exec(
                '/usr/bin/unshare', '--map-user='+uid, '--map-group='+gid, '--keep-caps',
                '/usr/bin/setpriv','--no-new-privs','--bounding-set=-all',
                '--ambient-caps=-all','--inh-caps=-all','--',*command)
            return await child.wait()
        finally:
            dns.close()


if __name__ == '__main__':
    sys.exit(aio.run(inside(sys.argv[1],sys.argv[2],sys.argv[3],sys.argv[4],sys.argv[5:])))
