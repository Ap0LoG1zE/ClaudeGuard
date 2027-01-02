import asyncio
import tempfile
import unittest
from pathlib import Path
from unittest.mock import AsyncMock, Mock, patch

import diagnostics as diag
import health
import supervisor
from region import policy


class PolicyTests(unittest.TestCase):
    def test_upgrade(self):
        with tempfile.TemporaryDirectory() as d, patch.object(policy, 'MARKER', Path(d)/'active'):
            self.assertFalse(policy.installed())
            for data in [b'', b'tcp4:127.0.0.1:7897\n']:
                policy.MARKER.write_bytes(data)
                self.assertFalse(policy.installed())
            policy.MARKER.write_text(f'v2 tcp4:127.0.0.1:{policy.PORT}\n')
            self.assertTrue(policy.installed())

    def test_no_proxy_loop(self):
        with self.assertRaises(ValueError):
            health.validate(dict(proxy_port=policy.PORT))

    def test_timing(self):
        self.assertEqual(diag.timings(b'0.01 0.03 0.08 0.1',0),
                         '连接 10 · 隧道及 TLS 20 · 首字节等待 50 · 总计 100 ms')
        for raw in [b'0 1 2 3', b'1 2 1 4', b'private', b'1 2 3 inf']:
            self.assertEqual(diag.timings(raw,0),'计时不可用')
        self.assertEqual(diag.timings(b'private',28),'超时')


class ProbeTests(unittest.IsolatedAsyncioTestCase):
    async def test_strict_lock_loss(self):
        cfg = health.DEFAULT | dict(strict_node='x',freeze_sessions=False)
        gate = diag.Gate(None,'x')
        gate.switch(True)
        with (patch.object(supervisor,'status',return_value=dict(healthy=True,config_version=1)),
              patch.object(supervisor,'CONFIG') as config,
              patch.object(supervisor,'load',return_value=cfg),
              patch.object(supervisor,'policy_installed',return_value=False),
              patch.object(asyncio,'sleep',side_effect=asyncio.CancelledError),
              patch.object(gate,'switch',wraps=gate.switch) as switch):
            config.stat.return_value.st_mtime_ns = 1
            with self.assertRaises(asyncio.CancelledError):
                await supervisor.monitor(cfg,gate,'unit',require_lock=True)
            self.assertEqual([c.args for c in switch.call_args_list],[(False,),(False,)])

    async def test_local_only(self):
        with (patch.object(diag,'upstream') as upstream,
              patch.object(diag,'https',return_value='ok') as https):
            lines = await diag.diagnose(health.DEFAULT | dict(endpoints=['https://private']*4))
            upstream.assert_not_called()
            self.assertEqual(https.await_count,3)
            self.assertNotIn('private',str(lines))

    async def test_mismatch(self):
        writer = Mock(wait_closed=AsyncMock())
        writer.get_extra_info.return_value.getsockopt.return_value = b'eth1\x00'
        with (patch.object(diag.strict_node,'select'),
              patch.object(diag.strict_node,'build',return_value=(None,None)),
              patch.object(diag.strict_node,'interface',return_value='eth0'),
              patch.object(diag.strict_node,'dial',return_value=(None,writer))):
            self.assertIn('不匹配',await diag.upstream('pin'))
            writer.close.assert_called_once()
            writer.get_extra_info.return_value.getsockopt.return_value = b'eth0\x00'
            self.assertIn('绑定匹配',await diag.upstream('pin'))

    async def test_redaction(self):
        with patch.object(diag.strict_node,'select',side_effect=ValueError('password')):
            self.assertNotIn('password',await diag.upstream('pin'))

    async def test_real_curl_local_rejection(self):
        async def reject(reader,writer):
            await reader.read(2048)
            writer.write(b'HTTP/1.1 403 Forbidden\r\n\r\n')
            await writer.drain()
            writer.close()
        async with await asyncio.start_server(reject,'127.0.0.1',0) as server:
            lines = await diag.diagnose(health.DEFAULT | dict(
                proxy_port=server.sockets[0].getsockname()[1], endpoints=['https://private.invalid']))
            self.assertEqual(len(lines),2)
            self.assertIn('失败',lines[1])
            self.assertNotIn('private',str(lines))
