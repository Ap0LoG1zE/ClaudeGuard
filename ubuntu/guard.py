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

from bridge import Gate
import transparent
import console_bridge
import clients
from contextlib import asynccontextmanager
import ports
from health import LOCAL, ROOT, load, status, verify, write
from supervisor import UNIT, ctl, monitor, ready, supervise
from region.policy import PORT, installed, verified as policy_installed

PROXY = f"http://{LOCAL}:{PORT}"


def report(message):
    print(message, file=sys.stderr, flush=True)
    if os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY"):
        subprocess.run(["notify-send", "ClaudeGuard for Ubuntu", message], check=False)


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


@asynccontextmanager
async def aio_safe_terminal(size):
    with console_bridge.forward(size):
        yield


async def launch(config, command, desktop=False, browser_profile=None, app=""):
    profile = clients.codex_profile() if app in ('codex','codex-desktop') else None
    if profile:
        if not config['strict_node']:
            raise RuntimeError('Codex 专属配置要求独立节点')
        if not clients.matches_exit(profile,status().get('routes',{}).get('proxy',{})):
            raise RuntimeError('专属出口与 codex-env.json 不符或缺少地区信息，已取消启动')
        if desktop:
            command = [*command,'--lang='+profile['language']]
    gate = Gate(config["proxy_port"], config["strict_node"])
    with tempfile.TemporaryDirectory(
        prefix="cg-", dir=os.getenv("XDG_RUNTIME_DIR")
    ) as tmp:
        unit = "claudeguard-" + uuid.uuid4().hex + ".scope"
        path = tmp + "/proxy"
        terminal = None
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
        elif not (desktop and Path(command[0]).name.startswith("microsoft-edge")):
            if config["strict_node"] and not policy_installed():
                raise RuntimeError("严格模式要求新版系统锁，请运行 claude-guard policy audit")
            server = await aio.start_unix_server(gate.accept, path)
            if desktop and command[0] != sys.executable:
                command = [*command, "--proxy-server=" + PROXY]
            if not desktop and os.isatty(0) and os.isatty(1):
                terminal = Path(tmp)/"winsize"
                command = ["/usr/bin/python3","-I",str(ROOT/"console_bridge.py"),str(terminal),*command]
            child_env = proxy_env(PROXY)
            if profile:
                child_env = clients.codex_environment(profile, child_env)
            args = transparent.sandbox(path, command, app, child_env, unit)
            env = None
        else:
            if config["strict_node"] and not policy_installed():
                raise RuntimeError("请运行 claude-guard policy repair")
            server = await aio.start_server(gate.accept, LOCAL, 0)
            port = server.sockets[0].getsockname()[1]
            url = f"http://{LOCAL}:{port}"
            command.append("--proxy-server=" + url)
            args = [ROOT / "restrict", str(port), *command]
            env = proxy_env(url)
        async with server, ports.active(path,app), aio_safe_terminal(terminal):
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
            watch = aio.create_task(monitor(config, gate, unit, codex_profile=profile, require_lock=bool(browser_profile is None and config["strict_node"])))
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
    if mode == "policy":
        if len(args)!=1 or args[0] not in ("apply","audit","repair","remove"):
            raise ValueError("policy apply | audit | repair | remove")
        if args[0] in ("apply","repair","remove"):
            from unmanaged import scan
            from supervisor import managed_sessions
            if scan() or managed_sessions():
                raise RuntimeError("请保存工作并退出 Claude、Codex 和受管会话后再更改规则")
        if args[0] in ("apply","repair"):
            ctl("start","claudeguard.slice")
        helper = Path("/usr/lib/claude-guard/policy_admin.py")
        if not helper.is_file():
            raise RuntimeError("系统策略管理需要安装新版 DEB")
        result = subprocess.run(["/usr/bin/pkexec",str(helper),args[0],str(os.getuid())])
        return result.returncode
    if mode == "entries":
        if args not in (("on",),("off",)):
            raise ValueError("entries on | off")
        enable = args[0]=="on"
        if not enable:
            ctl("disable","--now","region-claude-menu.path","claude-guard-watch.service")
        subprocess.run(["/usr/bin/python3", str(ROOT/"region/desktop_entry.py"),
                        "integrate" if enable else "restore-entries"],check=True)
        if enable:
            ctl("enable","--now","region-claude-menu.path","claude-guard-watch.service")
        return 0
    if mode == "panel":
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "region/panel.py"), *args])
    if mode == "diagnose":
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "diagnostics.py")])
    if mode == "nodes":
        os.execv("/usr/bin/python3", ["python3", str(ROOT / "strict_node.py"), "keys"])
    if mode in ("help", "--help", "-h"):
        print("""claude-guard policy apply|audit|repair|remove
claude-guard entries on|off | codex-desktop | codex [ARGS]
claude-guard desktop | code [ARGS] | browser [score] | edge | node [ARGS] | run COMMAND [ARGS]
claude-guard panel | tray | stack-only | stack | settings | details | signals | nodes
claude-guard diagnose | check [--out PATH] | test | status | refresh | stop | unblock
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
    if mode not in ("check", "desktop", "code", "codex", "codex-desktop", "test", "run", "edge", "browser"):
        raise ValueError("未知命令")
    config = load()
    if mode in ("desktop","codex-desktop","code","codex"):
        from unmanaged import scan, NAMES
        if mode in scan():
            raise RuntimeError("请先保存工作并完全退出未受管的 "+NAMES[mode]+"，再通过 Guard 启动")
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
    if config["strict_node"] and mode!="browser" and installed():
        # At login the slice may have been recreated since the last timer run.
        for _ in range(30):
            if policy_installed():
                break
            await aio.sleep(0.5)
        if not policy_installed():
            raise RuntimeError("系统策略核验未通过，请运行 claude-guard policy repair")
        if not status()["healthy"]:
            raise RuntimeError("等待系统核验期间网络状态发生变化")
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
    def has_managed_instance(kind):
        from region.session_check import applications
        from supervisor import managed_sessions
        return applications(managed_sessions(),True)[kind][1]=="good"

    if mode == "desktop":
        if not has_managed_instance(mode) and desktop_busy(Path.home() / ".config/Claude"):
            raise RuntimeError("请先完全退出正在运行的 Claude Desktop")
        command = ["claude-desktop", "--disable-setuid-sandbox"]
        command.extend(
            arg
            for arg in args
            if arg.startswith("claude://")
            or Path(arg).is_file()
            and not arg.startswith("-")
        )
    elif mode in ("codex", "codex-desktop"):
        from clients import codex_command
        if mode == "codex-desktop" and not has_managed_instance(mode) and desktop_busy(Path.home()/".config/Codex"):
            raise RuntimeError("请保存工作，完全退出 Codex 桌面版，再点击原图标")
        command = codex_command(mode == "codex-desktop",args)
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
    return await launch(config, command, mode not in ("code", "codex", "run"),
                        app=mode if mode in ("desktop","code","codex","codex-desktop") else "")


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
