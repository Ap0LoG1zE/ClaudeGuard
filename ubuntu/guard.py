"""ClaudeGuard for Ubuntu. The host owns the only proxy forwarding gate."""

import asyncio as aio
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
from pathlib import Path

from health import LOCAL, ROOT, load, status, verify, write
from supervisor import UNIT, ctl, monitor, ready, supervise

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
            unit = "claudeguard-" + uuid.uuid4().hex + ".scope"
            proc = await aio.create_subprocess_exec(
                "systemd-run",
                "--quiet",
                "--user",
                "--scope",
                "--unit=" + unit,
                "--",
                *args,
                env=env,
            )
            watch = aio.create_task(monitor(config, gate, unit))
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
                await aio.gather(watch, return_exceptions=True)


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
    if mode in ("settings", "details", "signals"):
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "tray.py"), mode])
    if mode == "tray":
        ctl("start", UNIT, "claude-guard-tray.service")
        return 0
    if mode == "stop":
        ctl("stop", UNIT)
        return 0
    if mode == "_inside":
        return await inside(args[0], args[1:])
    if mode == "clean":
        return clean(args)
    if mode == "daemon":
        try:
            await supervise()
        except aio.CancelledError:
            pass
        return 0
    if mode == "status":
        print(json.dumps(status(), ensure_ascii=False, indent=2))
        return 0
    if mode == "refresh":
        ctl("reload-or-restart", UNIT)
        return 0
    if mode not in ("check", "desktop", "code", "test", "run"):
        raise ValueError("未知命令")
    config = load()
    if mode == "check":
        routes = await verify(config | {"auto_fix_timezone": False})
        if args:
            if len(args) != 2 or args[0] != "--out":
                raise ValueError("check --out PATH")
            write(Path(args[1]), routes)
        report(
            "网络检查通过 "
            + str({k: v.get("country", "未验证") for k, v in routes.items()})
        )
        return 0
    await ready()
    if mode == "desktop":
        if (Path.home() / ".config/Claude/SingletonSocket").exists():
            raise RuntimeError("请先完全退出正在运行的 Claude Desktop")
        command = ["claude-desktop", "--disable-setuid-sandbox"]
        command.extend(
            arg
            for arg in args
            if arg.startswith("claude://")
            or Path(arg).is_file()
            and not arg.startswith("-")
        )
    elif mode == "run":
        if not args:
            raise ValueError("run PROGRAM [ARGS]")
        command = list(args)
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
    return await launch(config, command, mode not in ("code", "run"))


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
