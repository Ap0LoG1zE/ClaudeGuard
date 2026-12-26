"""Offline tests. No real subscription data or running services required."""

import asyncio as aio
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch

import bridge
import health
import strict_node as node

SAMPLE = dict(
    type="ss", server="8.8.8.8", port=12345, cipher="aes-256-gcm", password="mock"
)


class StrictTests(unittest.IsolatedAsyncioTestCase):
    def test_only_one_upstream(self):
        endpoint, cfg = node.build(
            SAMPLE | {"name": "DIRECT", "udp": True, "rules": ["MATCH,DIRECT"]}
        )
        self.assertEqual(endpoint, (SAMPLE["server"], SAMPLE["port"]))
        self.assertEqual(cfg["rules"], ["MATCH,PINNED"])
        self.assertEqual(len(cfg["proxies"]), 1)
        self.assertEqual(cfg["proxies"][0]["server"], "127.0.0.1")
        self.assertFalse(cfg["proxies"][0]["udp"])
        self.assertFalse(cfg["ipv6"])
        self.assertFalse(cfg["dns"]["enable"])

    def test_no_special_addresses_or_passthrough(self):
        for change in [
            {"type": "direct"},
            {"type": "selector"},
            {"server": "10.0.0.1"},
            {"server": "example.org"},
            {"server": "::1"},
            {"server": "fc00::1"},
            {"server": "127.0.0.1"},
            {"server": "169.254.169.254"},
            {"dialer-proxy": "DIRECT"},
            {"skip-cert-verify": True},
            {"plugin": "unknown"},
        ]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                node.build(SAMPLE | change)

    def test_pin(self):
        self.assertNotEqual(node.key(SAMPLE), node.key(SAMPLE | {"port": 1}))
        with self.assertRaises(ValueError):
            health.validate({"strict_node": "DIRECT"})
        with self.assertRaises(ValueError):
            health.validate(
                {"strict_node": node.key(SAMPLE), "block_unverified": False}
            )

    async def test_no_fallback_to_regular_port(self):
        with (
            TemporaryDirectory() as tmp,
            patch.object(bridge, "node_socket", return_value=Path(tmp) / "absent"),
        ):
            called = aio.Event()

            def fallback(r, w):
                called.set()
                w.close()

            ordinary = await aio.start_server(fallback, bridge.LOCAL, 0)
            gate = bridge.Gate(ordinary.sockets[0].getsockname()[1], node.key(SAMPLE))
            gate.switch(True)
            guarded = await aio.start_server(gate.accept, bridge.LOCAL, 0)
            async with ordinary, guarded, aio.timeout(3):
                r, w = await aio.open_connection(
                    bridge.LOCAL, guarded.sockets[0].getsockname()[1]
                )
                self.assertEqual(await r.read(), b"")
                self.assertFalse(called.is_set())
                w.close()
                await w.wait_closed()

    async def test_strict_health_does_not_use_shared_proxy(self):
        with patch.object(health, "curl_probe", return_value={"country": "US"}) as curl:
            await health.probe(health.DEFAULT | {"strict_node": node.key(SAMPLE)})
            self.assertNotEqual(curl.call_args.args[0]["proxy_port"], 7897)
