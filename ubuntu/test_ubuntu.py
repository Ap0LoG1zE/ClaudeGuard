"""Run with python3 -m unittest in ubuntu/. All network and live settings are mocked."""

import asyncio
import os
import shutil
import subprocess
import tempfile
import time
import unittest
from pathlib import Path
from unittest.mock import AsyncMock, patch

import health
import signals
import stack
import supervisor
import uploads


class PolicyTests(unittest.TestCase):
    def test_validation(self):
        for value in [
            dict(proxy_port=True),
            dict(proxy_port=65536),
            dict(check_seconds=0),
            dict(endpoints=["http://host"]),
            dict(tun="../lo"),
            dict(extra_targets=["node"]),
            dict(system_timezone="not/a/zone"),
            dict(allowed_countries=["us"]),
            dict(bad=True),
        ]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                health.validate(value)

    def test_legacy_config(self):
        with (
            tempfile.TemporaryDirectory() as d,
            patch.object(health, "CONFIG", Path(d) / "config.json"),
        ):
            health.CONFIG.write_text('{"tun":""}')
            self.assertFalse(health.load()["check_tun_egress"])

    def test_missing_region(self):
        with self.assertRaises(ValueError):
            health.parse(b"loc=US", health.DEFAULT | {"allowed_regions": ["Oregon"]})

    def test_reject_region(self):
        with self.assertRaises(health.Mismatch):
            health.parse(
                b'{"country_code":"US","region":"WA"}',
                health.DEFAULT | {"allowed_regions": ["Oregon"]},
            )

    def test_parse_region(self):
        self.assertEqual(
            health.parse(
                b'{"country_code":"US","region":"Oregon"}',
                health.DEFAULT | {"allowed_regions": ["OREGON"]},
            )["region"],
            "Oregon",
        )

    def test_global_ipv6(self):
        with (
            patch.object(health, "output", return_value='[{"ifname":"wlan0"}]'),
            self.assertRaisesRegex(RuntimeError, "IPv6"),
        ):
            health.local_check(health.DEFAULT | {"tun": ""})

    def test_system_proxy(self):
        with patch.object(
            health,
            "output",
            side_effect=["'manual'", "'127.0.0.1'", "7897", "'localhost'", "7897"],
        ):
            self.assertTrue(health.system_proxy(7897))
        with patch.object(health, "output", return_value="'none'"):
            self.assertFalse(health.system_proxy(7897))

    def test_stale(self):
        with tempfile.TemporaryDirectory() as d, patch.object(health, "STATE", Path(d)):
            health.write(
                Path(d) / "status.json",
                {"healthy": True, "updated": time.time() - 20, "ttl": 5},
            )
            with self.assertRaises(RuntimeError):
                health.status()

    def test_signals(self):
        self.assertEqual(signals.language_score(["zh-TW", "zh"]), 0)
        self.assertEqual(signals.language_score(["en-US", "zh-CN"]), 0.7)
        self.assertEqual(signals.language_score(["zh-HK"]), 0.5)

    def test_pause_resume_single_disposable_target(self):
        with tempfile.TemporaryDirectory() as d:
            program = shutil.copy("/usr/bin/sleep", Path(d) / "sleep")
            tracker = supervisor.Processes()
            tracker.journal = Path(d) / "paused.json"
            with subprocess.Popen([program, "3"]) as child:
                try:
                    for _ in range(15):
                        tracker.scan(
                            health.DEFAULT
                            | {"extra_targets": [program], "watch_claude": False}
                        )
                        if child.pid in tracker.held:
                            break
                        time.sleep(0.02)
                    self.assertEqual(set(tracker.held), {child.pid})
                    pid, st = os.waitpid(child.pid, os.WUNTRACED)
                    self.assertTrue(os.WIFSTOPPED(st))
                    tracker.resume()
                    self.assertTrue(os.WIFCONTINUED(os.waitpid(pid, os.WCONTINUED)[1]))
                finally:
                    tracker.resume()
                    child.terminate()

    def test_inbox(self):
        with (
            tempfile.TemporaryDirectory() as d,
            patch.object(uploads, "BASE", Path(d)),
            patch.object(uploads, "ROOT", Path(__file__).resolve().parents[1] / "src"),
            patch.object(uploads, "load", return_value=health.DEFAULT),
        ):
            uploads.prepare()
            inbox = Path(d) / "inbox/sub"
            inbox.mkdir()
            for name, b in [("a.psd", b"8BPSabc"), ("b.txt", b"123")]:
                (inbox / name).write_bytes(b)
                os.utime(inbox / name, (1, 1))
            self.assertEqual(uploads.process([], True)[1], 1)
            self.assertTrue((Path(d) / "quarantine/sub/a.psd").exists())
            self.assertTrue((Path(d) / "originals/sub/b.txt").exists())
            self.assertIsNone(uploads.process([], True))
            source = Path(d) / "originals/sub/b.txt"
            uploads.process([source])
            uploads.process([source])
            self.assertEqual(len(list((Path(d) / "cleaned").glob("*.txt"))), 2)
            with self.assertRaises(RuntimeError):
                uploads.process([d])


class AsyncTests(unittest.IsolatedAsyncioTestCase):
    async def test_mismatch_is_not_ignored(self):
        with (
            patch.object(health, "probe", side_effect=health.Mismatch("unexpected")),
            self.assertRaises(health.Mismatch),
        ):
            await health.egress(health.DEFAULT | {"block_unverified": False})

    async def test_fail_closed(self):
        with patch.object(health, "probe", side_effect=TimeoutError):
            with self.assertRaises(RuntimeError):
                await health.egress(health.DEFAULT)
            self.assertIn(
                "warning",
                (await health.egress(health.DEFAULT | {"block_unverified": False}))[
                    "tun"
                ],
            )

    async def test_fallback(self):
        bad, good = AsyncMock(), AsyncMock()
        bad.returncode = 1
        bad.communicate.return_value = (b"", None)
        good.returncode = 0
        good.communicate.return_value = (b"loc=US", None)
        with patch.object(
            asyncio, "create_subprocess_exec", side_effect=[bad, good]
        ) as launch:
            result = await health.probe(health.DEFAULT, True)
            self.assertEqual(result["country"], "US")
            self.assertIn("if!Mihomo", launch.call_args.args)

    async def test_stack_cold_start(self):
        with (
            patch.object(stack, "load", return_value=health.DEFAULT),
            patch.object(stack, "local", side_effect=[OSError(), None]),
            patch.object(stack, "ready"),
            patch.object(stack, "ctl"),
            patch.object(stack.aio, "sleep"),
            patch.object(stack.shutil, "which", return_value="/usr/bin/clash-verge"),
            patch.object(
                stack.subprocess, "run", return_value=subprocess.CompletedProcess([], 1)
            ),
            patch.object(stack.subprocess, "Popen") as launch,
        ):
            await stack.start()
            self.assertEqual(launch.call_count, 1)
