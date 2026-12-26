"""Non-disruptive live test. Run with /usr/bin/python3 from the source tree."""

import asyncio
import json
import ssl
import subprocess
from pathlib import Path

from bridge import LOCAL, Gate
from health import load, status
from strict_node import PROFILE, build, select


def output(*args):
    return subprocess.check_output(args, text=True, timeout=5).strip()


def verify_peer(expected):
    pid = output(
        "systemctl",
        "--user",
        "show",
        "claude-guard-node.service",
        "-p",
        "MainPID",
        "--value",
    )
    if not pid.isdecimal() or int(pid) < 1:
        raise RuntimeError("专属代理未运行")
    peers = {
        r.split()[4]
        for r in output("ss", "-Hntp").splitlines()
        if "pid=" + pid + "," in r and r.startswith("ESTAB")
    }
    if peers != {expected[0] + ":" + str(expected[1])}:
        raise RuntimeError("专属代理连接与固定上游不符")
    print("PASS 观察到的专属转发器外部连接仅指向指定节点")


def verify_ipv6():
    global_addrs = json.loads(
        output("ip", "-j", "-6", "addr", "show", "scope", "global")
    )
    default_routes = json.loads(output("ip", "-j", "-6", "route", "show", "default"))
    print("IPv6 全局地址接口数", len(global_addrs), "默认路由数", len(default_routes))
    # Use a temporary executable so kernel denial is distinguishable from no route.
    import shutil
    import tempfile

    code = """import socket
for ip in ('::1','::ffff:127.0.0.1'):
    with socket.socket(socket.AF_INET6,socket.SOCK_STREAM) as s:
        s.settimeout(2)
        if s.connect_ex((ip,7897)) != 13:raise SystemExit("IPv6 TCP 未被策略拒绝")
try:socket.socket(socket.AF_INET6,socket.SOCK_DGRAM).close()
except PermissionError:pass
else:raise SystemExit("IPv6 UDP 未被策略拒绝")
"""
    with tempfile.TemporaryDirectory() as d:
        target = Path(d) / "claude-desktop"
        shutil.copy("/usr/bin/python3", target)
        subprocess.run([target, "-I", "-c", code], check=True, timeout=8)
    print("PASS IPv6 TCP、IPv4 映射和 IPv6 UDP 受限")


async def main():
    cfg = load()
    pin = cfg["strict_node"]
    if not pin or not status()["healthy"] or not status().get("strict_node"):
        raise RuntimeError("请先启用专属节点并通过出口检查")
    expected, _ = build(select(PROFILE, pin))
    gate = Gate(None, pin)
    gate.switch(True)
    server = await asyncio.start_server(gate.accept, LOCAL, 0)
    async with server, asyncio.timeout(18):
        reader, writer = await asyncio.open_connection(
            LOCAL, server.sockets[0].getsockname()[1]
        )
        try:
            host = "api.anthropic.com"
            writer.write(
                f"CONNECT {host}:443 HTTP/1.1\r\nHost: {host}:443\r\n\r\n".encode()
            )
            await writer.drain()
            if b" 200 " not in (await reader.readuntil(b"\r\n\r\n")).splitlines()[0]:
                raise RuntimeError("CONNECT 失败")
            await writer.start_tls(ssl.create_default_context(), server_hostname=host)
            print("PASS api.anthropic.com TLS 证书校验，未发送账号信息")
            verify_peer(expected)
        finally:
            writer.close()
            gate.switch(False)
    verify_ipv6()


if __name__ == "__main__":
    asyncio.run(main())
