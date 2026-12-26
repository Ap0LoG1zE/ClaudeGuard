"""ClaudeGuard for Ubuntu. The host owns the only proxy forwarding gate."""

import asyncio as aio
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent
CONFIG = Path.home() / ".config/claude-guard/config.json"
LOCAL = "127.0.0.1"
PORT = 17897
PROXY = f"http://{LOCAL}:{PORT}"


def report(message):
    print(message, file=sys.stderr, flush=True)
    if os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY"):
        subprocess.run(["notify-send", "ClaudeGuard", message], check=False)


async def relay(reader, writer, connect):
    async def copy(src, dst):
        while data := await src.read(65536):
            dst.write(data)
            await dst.drain()
        if dst.can_write_eof():
            dst.write_eof()

    streams = [writer]
    tasks = []
    try:
        peer, output = await aio.wait_for(connect(), 4)
        streams.append(output)
        tasks = [
            aio.create_task(copy(reader, output)),
            aio.create_task(copy(peer, writer)),
        ]
        await aio.gather(*tasks)
    except (OSError, TimeoutError):
        pass
    finally:
        for task in tasks:
            task.cancel()
        for stream in streams:
            stream.close()


class Gate:
    def __init__(self, port):
        self.port = port
        self.enabled = False
        self.sessions = set()

    def switch(self, enabled):
        self.enabled = enabled
        if not enabled:
            for session in self.sessions:
                session.cancel()

    async def accept(self, reader, writer):
        if not self.enabled:
            writer.close()
            return
        task = aio.current_task()
        self.sessions.add(task)
        try:
            await relay(reader, writer, lambda: aio.open_connection(LOCAL, self.port))
        finally:
            self.sessions.remove(task)


def local_check(config):
    tun = config["tun"]
    if tun:
        flags = Path("/sys/class/net") / tun / "flags"
        if not flags.exists() or not int(flags.read_text(), 16) & 1:
            raise RuntimeError(f"隧道未开启 {tun}")
    zone = config["system_timezone"]
    if (
        zone
        and Path("/etc/localtime").resolve()
        != (Path("/usr/share/zoneinfo") / zone).resolve()
    ):
        raise RuntimeError("系统时区与配置不符")


async def verify(config, remote=True):
    local_check(config)
    port = config["proxy_port"]
    if not remote:
        _, writer = await aio.wait_for(aio.open_connection(LOCAL, port), 1)
        writer.close()
        return
    proc = await aio.create_subprocess_exec(
        "curl",
        "-q",
        "-fsS",
        "--max-time",
        "8",
        "--noproxy",
        "",
        "--proxy",
        f"http://{LOCAL}:{port}",
        "https://www.cloudflare.com/cdn-cgi/trace",
        stdout=aio.subprocess.PIPE,
    )
    data, _ = await proc.communicate()
    country = dict(
        line.split("=", 1) for line in data.decode().splitlines() if "=" in line
    ).get("loc")
    if proc.returncode or not country or len(country) != 2:
        raise RuntimeError("无法验证出口")
    allowed = config["allowed_countries"]
    if allowed and country not in allowed:
        raise RuntimeError(f"出口 {country} 不在允许列表")
    local_check(config)
    return country


async def monitor(config, gate):
    deadline = time.monotonic() + config["check_seconds"]
    while True:
        await aio.sleep(1.5)
        try:
            remote = not gate.enabled or time.monotonic() >= deadline
            if remote:
                country = await verify(config)
                deadline = time.monotonic() + config["check_seconds"]
                if not gate.enabled:
                    gate.switch(True)
                    report(f"已恢复代理连接，出口 {country}")
            else:
                await verify(config, False)
        except (OSError, RuntimeError, ValueError) as exc:
            if gate.enabled:
                gate.switch(False)
                report(f"已切断代理连接，等待恢复。{exc}")
            await aio.sleep(3)


async def inside(path, command):
    async def forward(reader, writer):
        await relay(reader, writer, lambda: aio.open_unix_connection(path))

    server = await aio.start_server(forward, LOCAL, PORT)
    async with server:
        env = proxy_env(PROXY)
        proc = await aio.create_subprocess_exec(*command, env=env)
        return await proc.wait()


def proxy_env(url):
    env = {
        k: v
        for k, v in os.environ.items()
        if k.lower() not in ("http_proxy", "https_proxy", "all_proxy", "no_proxy")
    }
    for key in ("http_proxy", "https_proxy"):
        env[key] = env[key.upper()] = url
    env["NO_PROXY"] = env["no_proxy"] = "localhost,127.0.0.1,::1"
    return env


async def launch(config, command, desktop=False):
    gate = Gate(config["proxy_port"])
    with tempfile.TemporaryDirectory(
        prefix="cg-", dir=os.getenv("XDG_RUNTIME_DIR")
    ) as tmp:
        path = tmp + "/proxy"
        if desktop:
            server = await aio.start_server(gate.accept, LOCAL, 0)
            port = server.sockets[0].getsockname()[1]
            url = f"http://{LOCAL}:{port}"
            if command[0] == "claude-desktop":
                command.append("--proxy-server=" + url)
            args = [ROOT / "restrict", str(port), *command]
            env = proxy_env(url)
        else:
            server = await aio.start_unix_server(gate.accept, path)
            args = [
                "bwrap",
                "--die-with-parent",
                "--unshare-net",
                "--bind",
                "/",
                "/",
                "--dev-bind",
                "/dev",
                "/dev",
                "--proc",
                "/proc",
                sys.executable,
                str(Path(__file__).resolve()),
                "_inside",
                path,
                *command,
            ]
            env = None
        async with server:
            gate.switch(True)
            proc = await aio.create_subprocess_exec(*args, env=env)
            watch = aio.create_task(monitor(config, gate))
            end = aio.create_task(proc.wait())
            try:
                await aio.wait([watch, end], return_when=aio.FIRST_COMPLETED)
                if watch.done():
                    watch.result()
                result = end.result()
                if result and desktop and command[0] == "claude-desktop":
                    report(
                        f"桌面版退出，状态码 {result}，请在终端运行 claude-guard desktop 查看详情"
                    )
                return result
            finally:
                gate.switch(False)
                watch.cancel()


def clean(paths):
    if not paths:
        dialog = subprocess.run(
            ["zenity", "--file-selection", "--title=选择要清理的文件"],
            check=False,
            capture_output=True,
            text=True,
        )
        if dialog.returncode:
            return 0
        paths = [dialog.stdout.removesuffix("\n")]
    dest = Path.home() / "ClaudeGuard" / "cleaned"
    sources = [Path(p).expanduser().resolve() for p in paths]
    if any(p == dest.resolve() or p in dest.resolve().parents for p in sources):
        raise RuntimeError("输入目录不能包含输出目录")
    dest.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(mode="w") as manifest:
        json.dump([str(p) for p in sources], manifest)
        manifest.flush()
        data = subprocess.check_output(
            [
                sys.executable,
                ROOT / "sanitize_uploads.py",
                "scrub",
                "--manifest",
                manifest.name,
                "--output-dir",
                dest,
            ]
        )
    log = dest.parent / ("report-" + str(time.time_ns()) + ".json")
    log.write_bytes(data)
    results = json.loads(data)["results"]
    count = sum(r["status"] == "cleaned" for r in results)
    same = sum(r["status"] == "passed_through" for r in results)
    failed = len(results) - count - same
    report(f"已清理 {count}，原样复制 {same}，未输出 {failed}。详见 {log}")
    return int(bool(failed))


async def main(mode="desktop", *args):
    if mode == "_inside":
        return await inside(args[0], args[1:])
    if mode == "clean":
        return clean(args)
    if mode not in ("check", "desktop", "code", "test"):
        raise RuntimeError("用法 claude-guard [desktop|code|check|test|clean]")
    config = json.loads(CONFIG.read_text())
    if not isinstance(config["allowed_countries"], list) or not all(
        isinstance(c, str) and len(c) == 2 and c.isalpha() and c.isupper()
        for c in config["allowed_countries"]
    ):
        raise ValueError("allowed_countries 应为大写双字母国家代码列表")
    if (
        type(config["check_seconds"]) is not int
        or not 5 <= config["check_seconds"] <= 3600
    ):
        raise ValueError("check_seconds 应为 5 至 3600 的整数")
    if type(config["proxy_port"]) is not int or not 1 <= config["proxy_port"] <= 65535:
        raise ValueError("proxy_port 无效")
    country = await verify(config)
    report(f"网络检查通过，出口 {country}")
    if mode == "check":
        return 0
    if mode == "desktop":
        if (Path.home() / ".config/Claude/SingletonSocket").exists():
            raise RuntimeError("请先完全退出正在运行的 Claude Desktop")
        command = ["claude-desktop", "--disable-setuid-sandbox"]
    elif mode == "code":
        command = [
            shutil.which("claude") or str(Path.home() / ".local/bin/claude"),
            *args,
        ]
    else:
        command = [sys.executable, str(ROOT / "probe.py")]
    if not shutil.which(command[0]):
        raise RuntimeError(f"找不到 {command[0]}")
    if mode == "test":
        result = await launch(config, command)
        if result:
            return result
        command.append("desktop")
    return await launch(config, command, mode != "code")


if __name__ == "__main__":
    try:
        sys.exit(aio.run(main(*sys.argv[1:])))
    except KeyboardInterrupt:
        sys.exit(130)
    except (
        OSError,
        RuntimeError,
        ValueError,
        KeyError,
        TypeError,
        subprocess.SubprocessError,
    ) as error:
        report(str(error))
        sys.exit(1)
