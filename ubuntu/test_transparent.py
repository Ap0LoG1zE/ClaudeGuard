import asyncio as aio
import os
import sys
import tempfile
import unittest
from pathlib import Path
from transparent import sandbox, Names

class Network(unittest.IsolatedAsyncioTestCase):
    async def spawn(self, code, handler, setup=None):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d)/'proxy'
            async with await aio.start_unix_server(handler,path):
                if setup:
                    await setup(path)
                proc = await aio.create_subprocess_exec(*sandbox(path,[
                    sys.executable,'-c',code]),stdout=-1,stderr=-1)
                try:
                    out,err = await aio.wait_for(proc.communicate(),12)
                finally:
                    if proc.returncode is None:
                        proc.kill()
                        await proc.wait()
                self.assertEqual(proc.returncode,0,err.decode())
                return out

    async def test_grandchild(self):
        requests = []
        async def mock(r,w):
            requests.append((await r.readuntil(b'\r\n\r\n')).splitlines()[0])
            w.write(b'HTTP/1.1 200 OK\r\n\r\n')
            w.write(await r.readexactly(4))
            await w.drain()
            w.close()
        child = """
import socket,os
assert {i for _,i in socket.if_nameindex()}=={'lo'}
assert int(open('/proc/self/status').read().split('CapEff:')[1].split()[0],16)==0
for host in ['example.invalid','192.0.2.7']:
 with socket.create_connection((host,443),2) as s:
  s.sendall(b'ping')
  assert s.recv(4)==b'ping'
"""
        await self.spawn("import subprocess,sys;subprocess.run([sys.executable,'-c',"+repr(child)+"],env={},check=True)",mock)
        self.assertEqual(requests,[b'CONNECT example.invalid:443 HTTP/1.1',b'CONNECT 192.0.2.7:443 HTTP/1.1'])

    async def test_refusal(self):
        async def deny(r,w):
            await r.readuntil(b'\r\n\r\n')
            w.write(b'HTTP/1.1 403 Forbidden\r\n\r\n')
            await w.drain()
            w.close()
        await self.spawn("""
import socket
with socket.create_connection(('192.0.2.5',443),2) as s:
 assert not s.recv(1)
""",deny)

    def test_dns_input(self):
        for raw in [b'',b'x'*30,b'\x00'*5+b'\x01'+b'\x00'*6+b'\x04a\nbc\x00\x00\x01\x00\x01']:
            with self.assertRaises(ValueError):
                Names().answer(raw)
