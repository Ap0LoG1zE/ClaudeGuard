"""Unit tests plus opt-in Linux network namespace and actual Chrome checks."""

import asyncio
import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import browser
import guard
from health import validate


class BrowserTests(unittest.TestCase):
    def test_targets(self):
        self.assertEqual(browser.target(()), "https://claude.ai/")
        self.assertEqual(browser.target(("score",)), browser.SCORE)
        for args in [("--no-sandbox",), ("score", "--proxy-server=direct://")]:
            with self.assertRaises(ValueError):
                browser.target(args)

    def test_timezone(self):
        self.assertEqual(validate({})["browser_timezone"], "America/Los_Angeles")
        for bad in ("", "../etc/localtime", "Asia/Invalid"):
            with self.assertRaises(ValueError):
                validate({"browser_timezone": bad})

    def test_no_shared_proxy_fallback(self):
        with patch.object(guard, "load", return_value=validate({})):
            with self.assertRaisesRegex(RuntimeError, "strict_node"):
                asyncio.run(guard.main("browser"))

    def test_private_environment(self):
        with (
            tempfile.TemporaryDirectory() as tmp,
            patch.object(browser, "CHROME", "/bin/true"),
            patch.object(browser.shutil, "which", return_value="/usr/sbin/runc"),
            patch.object(browser.os, "getuid", return_value=1000),
        ):
            home = Path(tmp) / "profile"
            args, _ = browser.sandbox(
                home, tmp + "/socket", "UTC", browser.SCORE, True, unit="test.scope"
            )
            spec = json.loads((Path(tmp) / "bundle/config.json").read_text())
            self.assertEqual(
                spec["linux"]["uidMappings"], [dict(hostID=1000, containerID=0, size=1)]
            )
            self.assertIn("--rootless=true", args)
            self.assertEqual(spec["linux"]["cgroupsPath"], "test.scope/browser")
            self.assertIn("network", [i["type"] for i in spec["linux"]["namespaces"]])
            env = dict(i.split("=", 1) for i in spec["process"]["env"])
            self.assertEqual(home.stat().st_mode & 0o777, 0o700)
            self.assertEqual(env["TZ"], "UTC")
            self.assertNotIn("DBUS_SESSION_BUS_ADDRESS", env)
            self.assertNotIn("HTTP_PROXY", env)
            self.assertNotEqual(env["HOME"], os.environ["HOME"])
            link = Path(tmp) / "alias"
            link.symlink_to(home)
            with self.assertRaises(RuntimeError):
                browser.sandbox(link, "socket", "UTC", browser.SCORE, True)


@unittest.skipUnless(
    os.getenv("CG_TEST_CHROME") == "1", "requires native Chrome, runc and unshare"
)
class LiveBrowser(unittest.IsolatedAsyncioTestCase):
    async def test_isolation(self):
        # A synthetic HTTP origin exists only on the test Unix socket.
        async def respond(reader, writer):
            try:
                request = await asyncio.wait_for(reader.readuntil(b"\r\n\r\n"), 5)
                if request.startswith(b"GET http://check.invalid/ "):
                    body = b"""<body><script>
                    document.body.textContent = navigator.languages.join(',') + '|' +
                    Intl.DateTimeFormat().resolvedOptions().timeZone + '|' +
                    Intl.DateTimeFormat().resolvedOptions().locale
                    </script>"""
                    writer.write(
                        b"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nConnection: close\r\n\r\n"
                        + body
                    )
                    await writer.drain()
            except (OSError, asyncio.IncompleteReadError):
                pass
            finally:
                writer.close()

        with tempfile.TemporaryDirectory() as tmp:
            path = tmp + "/socket"
            args, env = browser.sandbox(
                Path(tmp) / "home",
                path,
                "America/Los_Angeles",
                "http://check.invalid/",
                True,
            )
            async with await asyncio.start_unix_server(respond, path):
                config = Path(tmp) / "bundle/config.json"
                saved = config.read_text()
                spec = json.loads(saved)
                spec["process"]["args"][-4:] = [
                    "-I",
                    "-c",
                    """import errno, socket, pathlib
assert {i for _,i in socket.if_nameindex()} == {'lo'}
assert not list(pathlib.Path('/home').iterdir())
assert not pathlib.Path('/run/user').exists()
assert not pathlib.Path('/run/dbus').exists()
for family,host in [(socket.AF_INET,'192.0.2.1'),(socket.AF_INET6,'2001:db8::1')]:
    with socket.socket(family) as s:
        assert s.connect_ex((host,443)) in (errno.ENETUNREACH,errno.EADDRNOTAVAIL,errno.EACCES)
""",
                ]
                config.write_text(json.dumps(spec))
                await asyncio.to_thread(
                    subprocess.run, args, env=env, timeout=10, check=True
                )
                config.write_text(saved)
                for _ in range(2):
                    proc = await asyncio.create_subprocess_exec(
                        *args, env=env, stdout=-1, stderr=-1
                    )
                    try:
                        out, err = await asyncio.wait_for(proc.communicate(), 20)
                    finally:
                        if proc.returncode is None:
                            proc.kill()
                            await proc.wait()
                    self.assertEqual(proc.returncode, 0, err[-500:])
                    self.assertIn(
                        b"<body>en-US,en|America/Los_Angeles|en-US</body>", out
                    )
