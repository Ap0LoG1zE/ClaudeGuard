import asyncio as aio
import json
import os
from pathlib import Path
import socket
import sys
import tempfile
import unittest

import ports
import transparent
import health


def unused():
    with socket.socket() as s:
        s.bind(('127.0.0.1',0))
        return s.getsockname()[1]


class PortTests(unittest.IsolatedAsyncioTestCase):
    def test_invalid(self):
        for rules in [['code:mcp:7897'],['desktop:mcp:17897'],['*:oauth:3000'],
                      ['code:mcp:1234','code:oauth:1234'],['codex:oauth:99999']]:
            with self.assertRaises(ValueError):
                health.validate(dict(local_ports=rules))

    async def test_live(self):
        async def echo(r,w):
            w.write(await r.readexactly(4))
            await w.drain()
            w.close()
        async with await aio.start_server(echo,'127.0.0.1',0) as host:
            mcp = host.sockets[0].getsockname()[1]
            oauth = unused()
            with tempfile.TemporaryDirectory() as d:
                cfg = Path(d)/'.config/claude-guard/config.json'
                cfg.parent.mkdir(parents=True)
                path = Path(d)/'proxy'
                cfg.write_text(json.dumps(dict(local_ports=[f'code:mcp:{mcp}',f'code:oauth:{oauth}'])))
                code = f"""
import socket,time
with socket.create_connection(('127.0.0.1',{mcp}),2) as c:
 c.sendall(b'ping')
 assert c.recv(4)==b'ping'
s=socket.socket()
s.bind(('127.0.0.1',{oauth}))
s.listen()
s.settimeout(4)
print('ready',flush=True)
with s.accept()[0] as c:
 c.sendall(c.recv(4))
time.sleep(1.2)
try: socket.create_connection(('127.0.0.1',{mcp}),1)
except OSError: pass
else: raise RuntimeError('revoked MCP still accessible')
"""
                async with ports.active(path,'code',config=cfg):
                    proc = await aio.create_subprocess_exec(*transparent.sandbox(
                        path,[sys.executable,'-c',code],'code',dict(os.environ,HOME=d)),stdout=-1)
                    self.assertEqual(await aio.wait_for(proc.stdout.readline(),6),b'ready\n')
                    r,w = await aio.open_connection('127.0.0.1',oauth)
                    w.write(b'auth')
                    self.assertEqual(await aio.wait_for(r.readexactly(4),3),b'auth')
                    w.close()
                    cfg.write_text('{}')
                    self.assertEqual(await aio.wait_for(proc.wait(),5),0)
                    with self.assertRaises(OSError):
                        await aio.open_connection('127.0.0.1',oauth)
