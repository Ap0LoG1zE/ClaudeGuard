import asyncio as aio
import os
import shutil
import subprocess

from health import load, local
from supervisor import ERRORS, ctl, ready


async def start():
    cfg = load()
    if cfg["strict_node"]:
        ctl("start", "claude-guard-node.service")
    try:
        await local(cfg)
    except ERRORS:
        if subprocess.run(
            ["pgrep", "-x", "-u", str(os.getuid()), "clash-verge"],
            capture_output=True,
            check=False,
        ).returncode:
            app = shutil.which("clash-verge")
            if not app:
                raise RuntimeError("找不到 Clash Verge，请先手动启动代理")
            subprocess.Popen(
                ["systemd-run", "--user", "--collect", "--quiet", app],
                start_new_session=True,
            )
        for _ in range(45):
            await aio.sleep(1)
            try:
                await local(cfg)
                break
            except ERRORS:
                continue
        else:
            raise RuntimeError("等待代理或隧道就绪超时，请检查 Clash 与系统配置")
    await ready()
    ctl("start", "claude-guard-tray.service")
