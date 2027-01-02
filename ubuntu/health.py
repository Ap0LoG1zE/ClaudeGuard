"""Local checks, independent proxy/TUN probes and configuration."""

import asyncio as aio
import json
import os
import subprocess
import time
from pathlib import Path
from urllib.parse import urlsplit
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

from bridge import Gate, node_socket

ROOT = Path(__file__).resolve().parent
CONFIG = Path.home() / ".config/claude-guard/config.json"
STATE = Path.home() / ".local/state/claude-guard"
LOCAL = "127.0.0.1"
DEFAULT = json.loads((ROOT / "config.example.json").read_text())


def validate(values):
    if not isinstance(values, dict) or values.keys() - DEFAULT.keys():
        raise ValueError("未知配置项，请核对 config.example.json")
    cfg = DEFAULT | values
    for k, default in DEFAULT.items():
        v = cfg[k]
        if type(default) is float and type(v) is int:
            continue
        if type(v) is not type(default) or (
            isinstance(v, list) and not all(isinstance(i, str) and i.strip() for i in v)
        ):
            raise ValueError(f"配置类型不正确 {k}")
    from ports import parse as port_rules
    port_rules(cfg["local_ports"],cfg["proxy_port"])
    from region.policy import PORT
    if not cfg["strict_node"] and cfg["proxy_port"] == PORT:
        raise ValueError("代理端口与 Desktop 专用端口冲突")
    for k, low, high in [
        ("proxy_port", 1, 65535),
        ("poll_seconds", 0.5, 10),
        ("check_seconds", 5, 3600),
        ("request_timeout", 1, 30),
        ("overall_timeout", 1, 60),
        ("inbox_seconds", 1, 600),
    ]:
        if not low <= cfg[k] <= high:
            raise ValueError(f"配置超出范围 {k}")
    if any(
        len(c) != 2 or not c.isascii() or not c.isalpha() or not c.isupper()
        for c in cfg["allowed_countries"]
    ):
        raise ValueError("使用大写双字母国家代码")
    pin = cfg["strict_node"]
    if pin and (len(pin) != 64 or not all(c in "0123456789abcdef" for c in pin)):
        raise ValueError("strict_node 需要 64 位小写十六进制标识")
    if pin and not cfg["block_unverified"]:
        raise ValueError("严格模式必须阻断未验证出口")
    if "/" in cfg["tun"] or cfg["tun"] in (".", ".."):
        raise ValueError("无效接口名")
    if cfg["check_tun_egress"] and not cfg["tun"]:
        raise ValueError("检查 TUN 出口需要接口名称")
    try:
        ZoneInfo(cfg["browser_timezone"])
    except (ValueError, ZoneInfoNotFoundError) as e:
        raise ValueError("无效浏览器时区") from e
    if cfg["system_timezone"]:
        try:
            ZoneInfo(cfg["system_timezone"])
        except ZoneInfoNotFoundError as e:
            raise ValueError("无效时区") from e
    if not cfg["endpoints"] or any(
        urlsplit(s).scheme != "https"
        or not urlsplit(s).hostname
        or urlsplit(s).username
        for s in cfg["endpoints"]
    ):
        raise ValueError("探测地址必须是 HTTPS")
    if any(not Path(s).is_absolute() for s in cfg["extra_targets"]):
        raise ValueError("自定义目标需要绝对路径")
    if any(
        Path(s).resolve().name
        in {"systemd", "systemctl", "clash-verge", "mihomo", "curl", "gnome-shell"}
        or Path(s).resolve().name.startswith("python")
        for s in cfg["extra_targets"]
    ):
        raise ValueError("不可将会话或守护依赖进程设为暂停目标")
    return cfg


def load():
    if not CONFIG.exists():
        CONFIG.parent.mkdir(parents=True, exist_ok=True)
        try:
            with CONFIG.open("x") as f:
                json.dump(DEFAULT, f, indent=2)
        except FileExistsError:
            pass
    values = json.loads(CONFIG.read_text())
    if (
        isinstance(values, dict)
        and values.get("tun") == ""
        and "check_tun_egress" not in values
    ):
        values["check_tun_egress"] = False
    return validate(values)


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
    tmp = path.with_suffix(f".{os.getpid()}.tmp")
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n")
    tmp.replace(path)


def output(*args):
    return subprocess.check_output(
        args, text=True, timeout=2, stderr=subprocess.DEVNULL
    ).strip()


def timezone():
    return str(Path("/etc/localtime").resolve()).removeprefix("/usr/share/zoneinfo/")


def system_proxy(port):
    def get(s, k):
        return output("gsettings", "get", "org.gnome.system.proxy" + s, k).strip("'")

    if get("", "mode") != "manual":
        return False
    return all(
        get(s, "host") in ("localhost", LOCAL) and get(s, "port") == str(port)
        for s in (".http", ".https")
    )


def local_check(cfg):
    tun = cfg["tun"]
    if tun:
        flags = Path("/sys/class/net") / tun / "flags"
        if not flags.exists() or not int(flags.read_text(), 16) & 1:
            raise RuntimeError(f"隧道未开启 {tun}")
    zone = cfg["system_timezone"]
    if (
        zone
        and Path("/etc/localtime").resolve()
        != (Path("/usr/share/zoneinfo") / zone).resolve()
    ):
        if cfg.get("auto_fix_timezone"):
            output("timedatectl", "--no-ask-password", "set-timezone", zone)
        if (
            Path("/etc/localtime").resolve()
            != (Path("/usr/share/zoneinfo") / zone).resolve()
        ):
            raise RuntimeError("系统时区与配置不符")
    if cfg.get("require_system_proxy") and not system_proxy(cfg["proxy_port"]):
        raise RuntimeError("GNOME 系统代理不匹配")
    if cfg.get("forbid_global_ipv6") and json.loads(
        output("ip", "-j", "-6", "addr", "show", "scope", "global")
    ):
        raise RuntimeError("检测到全局 IPv6 地址")


async def local(cfg):
    await aio.to_thread(local_check, cfg)
    if cfg.get("strict_node"):
        connection = aio.open_unix_connection(node_socket(cfg["strict_node"]))
    else:
        connection = aio.open_connection(LOCAL, cfg["proxy_port"])
    _, w = await aio.wait_for(connection, 1)
    w.close()
    await w.wait_closed()


class Mismatch(RuntimeError):
    pass


def parse(data, cfg):
    s = data.decode().strip()
    d = (
        json.loads(s)
        if s.startswith("{")
        else dict(l.split("=", 1) for l in s.splitlines() if "=" in l)
    )
    if not isinstance(d, dict) or d.get("success") is False:
        raise ValueError("invalid response")
    cc = d.get("country_code") or d.get("loc")
    region = d.get("region") or ""
    if (
        not isinstance(cc, str)
        or len(cc) != 2
        or not cc.isalpha()
        or not isinstance(region, str)
    ):
        raise ValueError("missing location")
    if cfg["allowed_countries"] and cc.upper() not in cfg["allowed_countries"]:
        raise Mismatch(f"出口 {cc} 不在允许列表")
    allowed = cfg.get("allowed_regions", [])
    if allowed and not region:
        raise ValueError("missing region")
    if allowed and region.casefold() not in [item.casefold() for item in allowed]:
        raise Mismatch(f"出口地区 {region} 不在允许列表")
    return {"country": cc.upper(), "region": region, "ip": d.get("ip", "")}


async def probe(cfg, tun=False):
    if tun or not cfg.get("strict_node"):
        return await curl_probe(cfg, tun)
    gate = Gate(None, cfg["strict_node"])
    server = await aio.start_server(gate.accept, LOCAL, 0)
    async with server:
        gate.switch(True)
        try:
            return await curl_probe(
                cfg | {"proxy_port": server.sockets[0].getsockname()[1]}, False
            )
        finally:
            gate.switch(False)


async def curl_probe(cfg, tun):
    for url in cfg["endpoints"]:
        route = (
            ["--proxy", "", "--noproxy", "*", "--interface", "if!" + cfg["tun"]]
            if tun
            else ["--noproxy", "", "--proxy", f"http://{LOCAL}:{cfg['proxy_port']}"]
        )
        proc = await aio.create_subprocess_exec(
            "curl",
            "-q",
            "-fs",
            "--max-time",
            str(cfg["request_timeout"]),
            "--max-filesize",
            "65536",
            *route,
            url,
            stdout=aio.subprocess.PIPE,
        )
        try:
            data, _ = await proc.communicate()
        finally:
            if proc.returncode is None:
                proc.kill()
                await proc.wait()
        if proc.returncode:
            continue
        try:
            result = parse(data, cfg)
        except ValueError:
            continue
        return result | {"source": urlsplit(url).hostname}
    raise OSError("查询服务不可用")


async def egress(cfg):
    routes = ["proxy", "tun"] if cfg["check_tun_egress"] else ["proxy"]

    async def one(route):
        try:
            return await aio.wait_for(
                probe(cfg, route == "tun"), cfg["overall_timeout"]
            )
        except Mismatch as exc:
            raise Mismatch(f"{route} {exc}") from exc
        except OSError as exc:
            if cfg["block_unverified"]:
                raise RuntimeError(f"{route} 出口无法验证") from exc
            return {"warning": "未验证"}

    tasks = [aio.create_task(one(route)) for route in routes]
    try:
        return dict(zip(routes, await aio.gather(*tasks), strict=True))
    finally:
        for t in tasks:
            t.cancel()
        await aio.gather(*tasks, return_exceptions=True)


async def verify(cfg):
    await local(cfg)
    results = await egress(cfg)
    await local(cfg)
    return results


def status():
    data = json.loads((STATE / "status.json").read_text())
    if not 0 <= time.time() - data["updated"] < data["ttl"]:
        raise RuntimeError("守护状态已过期")
    return data
