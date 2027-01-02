"""One per-user network supervisor. Never signal other users or reused PIDs."""

import asyncio as aio
import clients
import json
import logging
import os
import shutil
import signal
import subprocess
import time
from logging.handlers import TimedRotatingFileHandler
from pathlib import Path

from region.policy import verified as policy_installed
from health import CONFIG, STATE, egress, load, local, status, timezone, write

UNIT = "claude-guard.service"
ERRORS = (ValueError, OSError, RuntimeError, subprocess.SubprocessError)


def ctl(*args):
    subprocess.run(["systemctl", "--user", *args], check=True, timeout=12)


def managed_sessions():
    path = Path(
        f"/sys/fs/cgroup/user.slice/user-{os.getuid()}.slice/user@{os.getuid()}.service/claudeguard.slice"
    )
    items = {}
    for scope in path.glob("claudeguard-*.scope"):
        try:
            items[scope.name] = (
                "frozen"
                if (scope / "cgroup.freeze").read_text().strip() == "1"
                else "running"
            )
        except OSError:
            continue
    return items



def discover():
    paths = [
        Path.home() / ".local/bin/claude",
        Path("/usr/lib/claude-desktop/claude-desktop"),
    ]
    paths.extend(
        Path(p) for name in ["claude", "claude-desktop"] if (p := shutil.which(name))
    )
    return {str(p.resolve()) for p in paths if p.is_file()}


def targets(cfg):
    paths = {str(Path(x).resolve()) for x in cfg["extra_targets"]}
    if cfg["watch_claude"]:
        paths.update(discover())
    if cfg["watch_edge"]:
        paths.update(
            [
                "/opt/microsoft/msedge/msedge",
                "/opt/microsoft/msedge-beta/msedge",
                "/opt/microsoft/msedge-dev/msedge",
            ]
        )
    if cfg["watch_node"]:
        paths.add("/usr/bin/node")
        if node := shutil.which("node"):
            paths.add(str(Path(node).resolve()))
    return paths


def identity(entry):
    return (entry / "stat").read_text().rsplit(")", 1)[1].split()[19]


def recover():
    # Reopen only a PID from the same boot with the same start time.
    path = STATE / "paused.json"
    if not path.exists():
        return
    record = json.loads(path.read_text())
    if record["boot"] == Path("/proc/sys/kernel/random/boot_id").read_text():
        for pid, start in record["pids"].items():
            try:
                fd = os.pidfd_open(int(pid))
                try:
                    entry = Path("/proc") / pid
                    if entry.stat().st_uid == os.getuid() and identity(entry) == start:
                        signal.pidfd_send_signal(fd, signal.SIGCONT)
                finally:
                    os.close(fd)
            except OSError:
                continue
    path.unlink(missing_ok=True)


class Processes:
    def __init__(self):
        self.held = {}
        self.starts = {}
        self.journal = STATE / "paused.json"

    def scan(self, cfg):
        selected = targets(cfg)
        if not selected:
            return
        for entry in Path("/proc").iterdir():
            if not entry.name.isdecimal():
                continue
            pid = int(entry.name)
            if pid in self.held or pid in (1, os.getpid(), os.getppid()):
                continue
            fd = None
            try:
                if entry.stat().st_uid != os.getuid():
                    continue
                exe = os.readlink(entry / "exe")
                if exe not in selected and not (
                    cfg["watch_claude"]
                    and (
                        exe.startswith("/usr/lib/claude-desktop/")
                        or exe.startswith(
                            str(Path.home() / ".local/share/claude/versions") + "/"
                        )
                    )
                ):
                    continue
                fd = os.pidfd_open(pid)
                if (
                    os.readlink(entry / "exe") != exe
                    or entry.stat().st_uid != os.getuid()
                ):
                    continue
                if "/claudeguard-" in (entry / "cgroup").read_text():
                    continue
                if (entry / "stat").read_text().rsplit(")", 1)[1].split()[0] in (
                    "T",
                    "t",
                    "Z",
                ):
                    continue
                self.starts[pid] = identity(entry)
                write(
                    self.journal,
                    {
                        "boot": Path("/proc/sys/kernel/random/boot_id").read_text(),
                        "pids": self.starts,
                    },
                )
                signal.pidfd_send_signal(fd, signal.SIGSTOP)
                self.held[pid] = fd
                fd = None
            except OSError:
                continue
            finally:
                if fd is not None:
                    os.close(fd)

    def resume(self):
        for fd in self.held.values():
            try:
                signal.pidfd_send_signal(fd, signal.SIGCONT)
            except ProcessLookupError:
                pass
            finally:
                os.close(fd)
        self.held.clear()
        if self.starts:
            self.journal.unlink(missing_ok=True)
            self.starts.clear()


def notify(msg):
    logging.info(msg)
    if os.getenv("DISPLAY") or os.getenv("WAYLAND_DISPLAY"):
        try:
            subprocess.run(["notify-send", "ClaudeGuard for Ubuntu", msg], check=False, timeout=2)
        except ERRORS:
            pass


async def supervise():
    STATE.mkdir(mode=0o700, parents=True, exist_ok=True)
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s %(message)s",
        handlers=[
            TimedRotatingFileHandler(
                STATE / "guard.log", when="midnight", backupCount=14
            ),
            logging.StreamHandler(),
        ],
    )
    recover()
    processes = Processes()
    wake = aio.Event()
    loop = aio.get_running_loop()
    current = aio.current_task()
    for sig in (signal.SIGINT, signal.SIGTERM):
        loop.add_signal_handler(sig, current.cancel)
    loop.add_signal_handler(signal.SIGUSR1, wake.set)
    probe = None
    cfg = None
    result = {}
    reason = "首次检查"
    last = None
    recheck = 0
    next_local = 0
    stamp = None
    last_pin = None

    async def reset():
        nonlocal probe, result, recheck
        if probe:
            probe.cancel()
            await aio.gather(probe, return_exceptions=True)
            probe = None
        result = {}
        recheck = 0

    try:
        while True:
            now = loop.time()
            try:
                version = CONFIG.stat().st_mtime_ns if CONFIG.exists() else 0
                if stamp != version:
                    await reset()
                    cfg = load()
                    if last_pin is not None and last_pin != cfg["strict_node"]:
                        await aio.to_thread(ctl, "restart", "claude-guard-node.service")
                    last_pin = cfg["strict_node"]
                    stamp = version
                    next_local = 0
                    reason = "配置检查中"
                if wake.is_set():
                    wake.clear()
                    next_local = recheck = 0
                if now >= next_local:
                    await local(cfg)
                    next_local = now + cfg["poll_seconds"]
                    if not result and now >= recheck:
                        reason = "正在验证出口"
                if probe and probe.done():
                    result = probe.result()
                    probe = None
                    reason = ""
                    recheck = now + cfg["check_seconds"]
                if not probe and now >= recheck:
                    probe = aio.create_task(egress(cfg))
            except ERRORS as exc:
                await reset()
                reason = str(exc) or type(exc).__name__
                next_local = 0
                recheck = now + 2
                # Retry the local check before any new remote result can be accepted.
            healthy = bool(result) and not reason
            if healthy:
                processes.resume()
            elif cfg:
                processes.scan(cfg | {"watch_claude": False} if policy_installed() else cfg)
            state = "healthy" if healthy else ("checking" if probe else "blocked")
            data = {
                "state": state,
                "healthy": healthy,
                "reason": reason,
                "routes": result,
                "strict_node": bool(cfg and cfg["strict_node"]),
                "updated": time.time(),
                "ttl": 5,
                "timezone": timezone(),
                "policy_installed": policy_installed(),
                "held": list(processes.held),
                "sessions": managed_sessions(),
                "detected": sorted(discover()),
                "config_version": stamp,
            }
            write(STATE / "status.json", data)
            if last != state:
                notify(
                    {
                        "checking": "正在检查网络",
                        "healthy": "出口验证完成，已放行",
                        "blocked": f"异常，已阻断受保护会话。{reason}",
                    }[state]
                )
                last = state
            await aio.sleep(
                0.25
                if not healthy or probe
                else min(1, max(0.05, next_local - loop.time()))
            )
    finally:
        processes.resume()
        await reset()
        write(
            STATE / "status.json",
            {
                "state": "stopped",
                "healthy": False,
                "updated": time.time(),
                "ttl": 5,
                "reason": "守护已停止",
            },
        )


async def ready():
    cfg = load()
    await aio.to_thread(ctl, "start", UNIT)
    for attempt in range(150):
        try:
            d = status()
            if d.get("config_version") == CONFIG.stat().st_mtime_ns:
                if d["healthy"]:
                    return d
                if d["state"] == "blocked":
                    # The user service and the pinned proxy start concurrently.
                    if not (cfg["strict_node"] and attempt<16 and
                            d["reason"].startswith(("[Errno 2]", "[Errno 111]"))):
                        raise RuntimeError(d["reason"])
        except (FileNotFoundError, json.JSONDecodeError):
            pass
        except RuntimeError as exc:
            if str(exc) != "守护状态已过期":
                raise
        await aio.sleep(0.5)
    raise RuntimeError("守护启动超时")


async def monitor(cfg, gate, unit, *, require_lock=False, codex_profile=None):
    frozen = False
    try:
        while True:
            try:
                data = status()
                ok = (
                    data["healthy"]
                    and data.get("config_version") == CONFIG.stat().st_mtime_ns
                    and (fresh := load())["proxy_port"] == cfg["proxy_port"]
                    and fresh["strict_node"] == cfg["strict_node"]
                    and (not require_lock or policy_installed())
                    and (codex_profile is None or clients.matches_exit(
                        codex_profile, data.get('routes',{}).get('proxy',{})))
                )
            except ERRORS:
                ok = False
            if ok != gate.enabled:
                gate.switch(ok)
            if cfg["freeze_sessions"] and ok == frozen:
                try:
                    await aio.to_thread(ctl, "thaw" if ok else "freeze", unit)
                    frozen = not ok
                except ERRORS:
                    logging.exception("无法切换会话冻结状态")
            await aio.sleep(0.25)
    finally:
        gate.switch(False)
        if frozen:
            try:
                ctl("thaw", unit)
            except ERRORS:
                pass
