"""ClaudeGuard for Ubuntu. The host owns the only proxy forwarding gate."""

import asyncio as aio
import fcntl
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import uuid
from pathlib import Path

from bridge import Gate, relay
from health import LOCAL, ROOT, load, status, verify, write
from supervisor import UNIT, ctl, monitor, ready, supervise

PORT = 17897
PROXY = f"http://{LOCAL}:{PORT}"


def report(message):
    print(message, file=sys.stderr, flush=True)
    if os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY"):
        subprocess.run(["notify-send", "ClaudeGuard", message], check=False)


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


async def launch(config, command, desktop=False, browser_profile=None):
    gate = Gate(config["proxy_port"], config["strict_node"])
    with tempfile.TemporaryDirectory(
        prefix="cg-", dir=os.getenv("XDG_RUNTIME_DIR")
    ) as tmp:
        unit = "claudeguard-" + uuid.uuid4().hex + ".scope"
        path = tmp + "/proxy"
        if browser_profile is not None:
            from browser import sandbox

            server = await aio.start_unix_server(gate.accept, path)
            child, clean = sandbox(
                browser_profile, path, config["browser_timezone"], command[0], unit=unit
            )
            args = [
                "/usr/bin/env",
                "-i",
                *(f"{k}={v}" for k, v in clean.items()),
                *child,
            ]
            env = None
        elif desktop:
            if (
                config["strict_node"]
                and not Path("/run/claude-guard-lock.active").exists()
            ):
                raise RuntimeError("严格桌面模式要求系统直连锁")
            server = await aio.start_server(
                gate.accept,
                LOCAL,
                PORT if config["strict_node"] and command[0] == "claude-desktop" else 0,
            )
            port = server.sockets[0].getsockname()[1]
            url = f"http://{LOCAL}:{port}"
            if command[0] == "claude-desktop" or Path(command[0]).name.startswith(
                "microsoft-edge"
            ):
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
            proc = await aio.create_subprocess_exec(
                "systemd-run",
                "--quiet",
                "--user",
                "--scope",
                "--slice=claudeguard.slice",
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
                if result and browser_profile is not None:
                    report(
                        f"隔离浏览器退出，状态码 {result}，请检查 Chrome、Wayland 与用户命名空间"
                    )
                if result and desktop and command[0] == "claude-desktop":
                    report(
                        f"桌面版退出，状态码 {result}，请在终端运行 claude-guard desktop 查看详情"
                    )
                return result
            finally:
                gate.switch(False)
                watch.cancel()
                await aio.gather(watch, return_exceptions=True)


def desktop_busy(profile):
    """Allow Electron to clean its own stale socket after a logout."""
    sock = profile / "SingletonSocket"
    if not sock.exists():
        return False
    try:
        host, pid = (profile / "SingletonLock").readlink().name.rsplit("-", 1)
        if host != socket.gethostname() or not pid.isdigit() or Path("/proc",pid).exists():
            return True
        if not sock.is_symlink() or sock.resolve().name != "SingletonSocket":
            return True
        with socket.socket(socket.AF_UNIX) as client:
            client.settimeout(0.3)
            try:
                client.connect(str(sock))
            except ConnectionRefusedError:
                return False
    except (OSError, ValueError):
        pass
    return True


async def main(mode="desktop", *args):
    if mode == "panel":
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "region/panel.py"), *args])
    if mode == "nodes":
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "strict_node.py"), "keys"])
    if mode in ("help", "--help", "-h"):
        print("""claude-guard desktop | code [ARGS] | browser [score] | edge | node [ARGS] | run COMMAND [ARGS]
claude-guard panel | tray | stack-only | stack | settings | details | signals | nodes
claude-guard check [--out PATH] | test | status | refresh | stop | unblock
claude-guard clean [FILES...] | folder | inbox | open {inbox,cleaned,originals,quarantine,reports,log}""")
        return 0
    if mode == "node":
        mode = "run"
        args = ("node", *args)
    if mode in ("settings", "details", "signals"):
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "tray.py"), mode])
    if mode == "tray":
        ctl("start", UNIT, "claude-guard-tray.service")
        return 0
    if mode == "recover":
        from supervisor import recover

        recover()
        return 0
    if mode == "unblock":
        from supervisor import managed_sessions

        ctl("stop", UNIT)
        for unit in managed_sessions():
            ctl("thaw", unit)
        report("已停止守护，恢复进程。受保护会话的转发仍关闭，用 refresh 重新验证。")
        return 0
    if mode == "stop":
        ctl("stop", UNIT)
        return 0
    if mode == "_inside":
        return await inside(args[0], args[1:])
    if mode in ("stack", "stack-only"):
        from stack import start

        await start()
        report("Clash 与网络守护已就绪")
        if mode == "stack-only":
            return 0
        mode = "desktop"
    if mode in ("clean", "folder", "inbox", "inbox-watch", "open"):
        import uploads

        if mode == "open":
            return uploads.open_item(*args)
        if mode == "inbox-watch":
            return uploads.watch()
        if mode != "inbox" and not args:
            args = uploads.select(mode == "folder")
            if not args:
                return 0
        result = uploads.process(args, mode == "inbox")
        if result:
            report(result[0])
            return result[1]
        return 0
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
    if mode not in ("check", "desktop", "code", "test", "run", "edge", "browser"):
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
    if mode == "browser":
        from browser import target

        url = target(args)
        if not config["strict_node"]:
            raise RuntimeError("隔离浏览器要求先配置 strict_node")
    await ready()
    if load() != config:
        raise RuntimeError("配置已变更，请重新启动")
    if mode == "browser":
        base = Path.home() / ".local/share/claude-guard-browser"
        base.mkdir(parents=True, mode=0o700, exist_ok=True)
        with (base / "session.lock").open("a") as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise RuntimeError(
                    "请先关闭已运行的隔离浏览器，或在其中打开新标签页"
                ) from None
            return await launch(config, [url], browser_profile=base / "home")
    if mode == "desktop":
        if desktop_busy(Path.home() / ".config/Claude"):
            raise RuntimeError("请先完全退出正在运行的 Claude Desktop")
        command = ["claude-desktop", "--disable-setuid-sandbox"]
        command.extend(
            arg
            for arg in args
            if arg.startswith("claude://")
            or Path(arg).is_file()
            and not arg.startswith("-")
        )
    elif mode == "edge":
        edge = shutil.which("microsoft-edge") or shutil.which("microsoft-edge-stable")
        if not edge:
            raise RuntimeError("未安装 Microsoft Edge")
        profile = Path.home() / ".config/claude-guard/edge-profile"
        if (profile / "SingletonSocket").exists():
            raise RuntimeError("受保护的 Edge 已运行")
        command = [edge, "--disable-setuid-sandbox", "--user-data-dir=" + str(profile)]
        command.extend(x for x in args if x.startswith(("https://", "http://")))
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
