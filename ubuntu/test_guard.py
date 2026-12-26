"""Offline checks. No changes to system networking or running Claude instances."""

import asyncio
import unittest
from unittest.mock import patch

import guard
import health


async def echo(reader, writer):
    try:
        while data := await reader.read(1024):
            writer.write(data)
            await writer.drain()
    finally:
        writer.close()


class GuardTests(unittest.IsolatedAsyncioTestCase):
    async def test_drop_and_recover(self):
        upstream = await asyncio.start_server(echo, guard.LOCAL, 0)
        gate = guard.Gate(upstream.sockets[0].getsockname()[1])
        listener = await asyncio.start_server(gate.accept, guard.LOCAL, 0)
        port = listener.sockets[0].getsockname()[1]
        async with upstream, listener, asyncio.timeout(4):
            for enabled in (False, True, False, True):
                gate.switch(enabled)
                reader, writer = await asyncio.open_connection(guard.LOCAL, port)
                try:
                    if enabled:
                        writer.write(b"ok")
                        self.assertEqual(await reader.readexactly(2), b"ok")
                        gate.switch(False)
                    self.assertEqual(await reader.read(), b"")
                finally:
                    writer.close()
                    await writer.wait_closed()

    async def test_reject_wrong_country_or_failed_check(self):
        cfg = {
            "proxy_port": 7897,
            "endpoints": ["https://example.invalid"],
            "request_timeout": 1,
            "tun": "",
            "system_timezone": "",
            "allowed_countries": ["US"],
        }
        with patch.object(health.aio, "create_subprocess_exec") as run:
            proc = run.return_value
            for code, data in [(0, b"loc=CA"), (0, b""), (28, b"loc=US")]:
                proc.returncode = code
                proc.communicate.return_value = (data, None)
                with self.assertRaises((RuntimeError, OSError)):
                    await health.probe(cfg)

    def test_missing_tun(self):
        with self.assertRaises((RuntimeError, OSError)):
            health.local_check({"tun": "nonexistent-guard-interface"})
