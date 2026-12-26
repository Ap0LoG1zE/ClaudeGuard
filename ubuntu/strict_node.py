"""Isolate the proxy engine. The host relay knows exactly one upstream endpoint."""

import asyncio as aio
import hashlib
import ipaddress
import json
import os
import shutil
import socket
import subprocess
import sys
from pathlib import Path

from bridge import relay
from health import LOCAL, load

PROFILE = (
    Path.home()
    / ".local/share/io.github.clash-verge-rev.clash-verge-rev/clash-verge.yaml"
)
HTTP = 19981
BRIDGE = 19982


def runtime():
    return Path(os.environ["XDG_RUNTIME_DIR"]) / "claude-guard-node"


def key(node):
    return hashlib.sha256(
        json.dumps([node["type"], node["server"], node["port"]]).encode()
    ).hexdigest()


def select(profile, pin):
    import yaml

    source = yaml.safe_load(profile.read_text())
    matches = [p for p in source["proxies"] if key(p) == pin]
    if len(matches) != 1:
        raise ValueError("节点不存在或重复")
    return matches[0]


def build(node):
    addr = ipaddress.IPv4Address(node["server"])
    port = node["port"]
    if (
        not addr.is_global
        or addr.is_multicast
        or type(port) is not int
        or not 1 <= port <= 65535
    ):
        raise ValueError("需要公网 IPv4 节点")
    if node.get("skip-cert-verify") or node.get("dialer-proxy") or node.get("plugin"):
        raise ValueError("不接受跳过证书校验、串联代理或插件")
    if (
        node["type"] == "vless"
        and node.get("tls") is True
        and node.get("network", "tcp") == "tcp"
        and node.get("servername")
    ):
        fields = (
            "uuid",
            "tls",
            "servername",
            "client-fingerprint",
            "reality-opts",
            "network",
            "flow",
        )
    elif node["type"] == "ss" and node.get("cipher") in (
        "2022-blake3-aes-256-gcm",
        "2022-blake3-aes-128-gcm",
        "aes-256-gcm",
        "chacha20-ietf-poly1305",
    ):
        fields = ("cipher", "password")
    else:
        raise ValueError("仅支持 VLESS TCP+TLS 或指定加密的 Shadowsocks")
    fixed = {k: node[k] for k in fields if k in node}
    fixed.update(type=node["type"], name="PINNED", server=LOCAL, port=BRIDGE, udp=False)
    return (str(addr), port), {
        "port": HTTP,
        "allow-lan": False,
        "ipv6": False,
        "mode": "rule",
        "log-level": "silent",
        "dns": {"enable": False},
        "tun": {"enable": False},
        "proxies": [fixed],
        "rules": ["MATCH,PINNED"],
    }


def interface():
    entries = json.loads(
        subprocess.check_output(
            ["ip", "-j", "-4", "route", "show", "table", "main", "default"]
        )
    )
    devices = [
        r
        for r in entries
        if r.get("dev") and (Path("/sys/class/net") / r["dev"] / "device").exists()
    ]
    if not devices:
        raise OSError("找不到物理默认路由")
    return min(devices, key=lambda r: r.get("metric", 0))["dev"]


async def dial(endpoint):
    # The only host-side Internet socket. Never use a destination supplied by a client.
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    try:
        s.setsockopt(
            socket.SOL_SOCKET, socket.SO_BINDTODEVICE, interface().encode() + b"\0"
        )
        s.setblocking(False)
        await aio.get_running_loop().sock_connect(s, endpoint)
        return await aio.open_connection(sock=s)
    except BaseException:
        s.close()
        raise


async def inside(root, core, filename):
    if {name for _, name in socket.if_nameindex()} != {"lo"}:
        raise RuntimeError("网络未隔离")

    async def to_host(r, w):
        await relay(r, w, lambda: aio.open_unix_connection(root / "peer.sock"))

    async def to_engine(r, w):
        await relay(r, w, lambda: aio.open_connection(LOCAL, HTTP))

    peer = await aio.start_server(to_host, LOCAL, BRIDGE)
    cfg = Path("/tmp/config.yaml")
    cfg.write_bytes(sys.stdin.buffer.read())
    proc = await aio.create_subprocess_exec(
        core,
        "-d",
        "/tmp",
        "-f",
        str(cfg),
        stdout=aio.subprocess.DEVNULL,
        stderr=aio.subprocess.DEVNULL,
    )
    for _ in range(100):
        if proc.returncode is not None:
            raise RuntimeError("代理内核初始化失败")
        try:
            _, w = await aio.open_connection(LOCAL, HTTP)
            w.close()
            break
        except OSError:
            await aio.sleep(0.05)
    else:
        raise RuntimeError("代理内核超时")
    cfg.unlink()
    server = await aio.start_unix_server(to_engine, root / filename)
    async with server, peer:
        print("ClaudeGuard node ready (loopback only)", flush=True)
        await proc.wait()
        raise RuntimeError("代理内核已退出")


async def serve(pin, root):
    endpoint, config = build(select(PROFILE, pin))
    core = shutil.which("verge-mihomo") or shutil.which("mihomo")
    if not core:
        raise RuntimeError("缺少 Mihomo")
    root.mkdir(exist_ok=True, mode=0o700)
    if (
        root.is_symlink()
        or root.stat().st_uid != os.getuid()
        or root.stat().st_mode & 0o077
    ):
        raise RuntimeError("运行目录权限错误")

    async def forward(r, w):
        await relay(r, w, lambda: dial(endpoint))

    for name in ("peer.sock", pin[:24] + ".sock"):
        (root / name).unlink(missing_ok=True)
    peer = await aio.start_unix_server(forward, root / "peer.sock")
    async with peer:
        proc = await aio.create_subprocess_exec(
            "bwrap",
            "--unshare-net",
            "--unshare-pid",
            "--die-with-parent",
            "--ro-bind",
            "/",
            "/",
            "--dev",
            "/dev",
            "--proc",
            "/proc",
            "--tmpfs",
            "/tmp",
            "--bind",
            str(root),
            str(root),
            sys.executable,
            str(Path(__file__).resolve()),
            "inside",
            str(root),
            core,
            pin[:24] + ".sock",
            stdin=aio.subprocess.PIPE,
        )
        await proc.communicate(json.dumps(config).encode())
        raise RuntimeError("隔离代理已退出")


if __name__ == "__main__":
    os.umask(0o077)
    try:
        if len(sys.argv) > 1 and sys.argv[1] == "inside":
            aio.run(inside(Path(sys.argv[2]), sys.argv[3], sys.argv[4]))
        elif len(sys.argv) > 1 and sys.argv[1] == "keys":
            import yaml

            source = yaml.safe_load(PROFILE.read_text())
            for p in source["proxies"]:
                try:
                    build(p)
                except (ValueError, KeyError):
                    continue
                print(p["name"], key(p))
        elif pin := load()["strict_node"]:
            aio.run(serve(pin, runtime()))
    except Exception as e:
        # Do not log configuration or parser errors containing subscription credentials.
        sys.exit("ClaudeGuard node unavailable (" + type(e).__name__ + ")")
