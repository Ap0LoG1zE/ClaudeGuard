"""Chrome in private Linux namespaces, with a single Unix-socket proxy bridge."""

import asyncio
import json
import os
import shutil
import sys
import uuid
from pathlib import Path

from bridge import relay

CHROME = "/opt/google/chrome/chrome"
SCORE = "https://fuck-claude.vercel.app/zh/"
HOME = Path("/mnt/browser")
PORT = 17897

FONTS = """<fontconfig>
<dir>/usr/share/fonts/truetype/dejavu</dir>
<dir>/usr/share/fonts/truetype/liberation</dir>
<dir>/usr/share/fonts/truetype/droid</dir>
<dir>/usr/share/fonts/truetype/noto</dir>
<cachedir>/tmp/fonts</cachedir>
<include>/etc/fonts/conf.d/60-latin.conf</include>
</fontconfig>
"""


def target(args):
    if not args:
        return "https://claude.ai/"
    if args == ("score",):
        return SCORE
    raise ValueError("用法：claude-guard browser [score]")


def sandbox(profile, path, zone, url, headless=False, unit=None):
    if not Path(CHROME).is_file():
        raise RuntimeError("需要原生 Google Chrome 稳定版")
    display = ""
    if not headless:
        name = os.environ.get("WAYLAND_DISPLAY") or "wayland-0"
        sock = Path(os.environ["XDG_RUNTIME_DIR"]) / name
        if not sock.is_socket():
            raise RuntimeError("隔离浏览器需要 Wayland 会话")
        display = str(sock)
    profile.mkdir(parents=True, mode=0o700, exist_ok=True)
    if profile.is_symlink():
        raise RuntimeError("浏览器目录不能是符号链接")
    profile.chmod(0o700)
    env = dict(
        PATH="/usr/sbin:/usr/bin:/sbin:/bin",
        HOME=str(HOME),
        XDG_RUNTIME_DIR="/mnt/runtime",
        WAYLAND_DISPLAY="wayland-0",
        TZ=zone,
        LANG="en_US.UTF-8",
        LC_ALL="en_US.UTF-8",
        FONTCONFIG_FILE="/mnt/fonts.conf",
    )
    runtime = shutil.which("runc", path=env["PATH"])
    if not runtime or not os.getuid():
        raise RuntimeError("请以普通用户运行并安装 runc")
    bundle = Path(path).parent / "bundle"
    root = bundle / "rootfs"
    (root / "mnt/runtime").mkdir(mode=0o700, parents=True)
    for name in ("home", "run", "tmp", "var/tmp"):
        (root / name).mkdir(parents=True)
    for name in ("lib", "lib64", "bin", "sbin"):
        (root / name).symlink_to("usr/" + name)
    for file in ("browser.py", "bridge.py"):
        shutil.copyfile(Path(__file__).with_name(file), root / "mnt" / file)
    (root / "mnt/fonts.conf").write_text(FONTS)
    (root / "etc").mkdir()
    (root / "etc/passwd").write_text(
        f"browser:x:{os.getuid()}:{os.getgid()}:Browser:{HOME}:/bin/false\n"
    )
    (root / "etc/group").write_text(f"browser:x:{os.getgid()}:\n")
    (root / "etc/hosts").write_text("127.0.0.1 localhost\n::1 localhost\n")
    mounts = []

    def bind(src, dest=None, writable=False):
        mounts.append(
            dict(
                type="bind",
                source=str(src),
                destination=dest or str(src),
                options=["bind", "nosuid", "nodev", "rw" if writable else "ro"],
            )
        )

    for src in [
        "/usr",
        "/opt/google/chrome",
        "/etc/fonts",
        "/etc/ssl/certs",
        "/etc/nsswitch.conf",
        "/etc/ld.so.cache",
    ]:
        bind(src)
    bind(profile, str(HOME), True)
    bind(path, "/mnt/proxy")
    if display:
        bind(display, "/mnt/runtime/wayland-0")
    for dest, kind in [("/proc", "proc"), ("/dev", "tmpfs"), ("/dev/shm", "tmpfs")]:
        mounts.append(dict(type=kind, source=kind, destination=dest))
    # Only one host UID/GID is mapped. runc needs zero in its own user namespace.
    # The inner user namespace presents our ordinary nonzero UID to Chrome.
    caps = ["CAP_SETUID", "CAP_SETGID", "CAP_SETFCAP"]
    process = dict(
        user=dict(uid=0, gid=0),
        cwd=str(HOME),
        noNewPrivileges=True,
        capabilities=dict(bounding=caps, effective=caps, permitted=caps),
        env=[f"{k}={v}" for k, v in env.items()],
        args=[
            "/usr/bin/unshare",
            f"--map-user={os.getuid()}",
            f"--map-group={os.getgid()}",
            "/usr/bin/python3",
            "-B",
            "/mnt/browser.py",
            "headless" if headless else "wayland",
            url,
        ],
    )
    linux = dict(
        namespaces=[
            dict(type=n) for n in ("pid", "network", "ipc", "uts", "mount", "user")
        ],
        uidMappings=[dict(containerID=0, hostID=os.getuid(), size=1)],
        gidMappings=[dict(containerID=0, hostID=os.getgid(), size=1)],
    )
    if unit:
        linux["cgroupsPath"] = unit + "/browser"
    spec = dict(
        ociVersion="1.0.2",
        root=dict(path="rootfs"),
        process=process,
        mounts=mounts,
        linux=linux,
    )
    (bundle / "config.json").write_text(json.dumps(spec))
    return [
        runtime,
        "--root",
        str(bundle / "state"),
        "--rootless=true",
        "run",
        "--bundle",
        str(bundle),
        "cg-browser-" + uuid.uuid4().hex,
    ], {"PATH": env["PATH"]}


async def run(mode, url):
    sessions = set()

    async def forward(reader, writer):
        task = asyncio.current_task()
        sessions.add(task)
        try:
            await relay(
                reader, writer, lambda: asyncio.open_unix_connection("/mnt/proxy")
            )
        finally:
            sessions.discard(task)

    status = Path("/proc/self/status").read_text()
    if os.getuid() == 0 or int(status.split("CapEff:")[1].split()[0], 16):
        raise RuntimeError("浏览器必须以非特权用户运行")
    profile = HOME / "profile"
    prefs = profile / "Default/Preferences"
    prefs.parent.mkdir(parents=True, exist_ok=True)
    if not prefs.exists():
        prefs.write_text(
            json.dumps(
                {
                    "intl": {"accept_languages": "en-US,en"},
                    "profile": {"default_content_setting_values": {"geolocation": 2}},
                    "credentials_enable_service": False,
                }
            )
        )
    args = [
        CHROME,
        "--user-data-dir=" + str(profile),
        "--lang=en-US",
        "--no-first-run",
        "--no-default-browser-check",
        "--disable-sync",
        "--disable-extensions",
        "--disable-background-mode",
        "--disable-quic",
        "--disable-gpu",
        "--disable-setuid-sandbox",
        "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
        f"--proxy-server=http://127.0.0.1:{PORT}",
        "--proxy-bypass-list=<-loopback>",
    ]
    if mode == "headless":
        args.extend(["--headless", "--disable-background-networking", "--dump-dom"])
    else:
        args.extend(["--ozone-platform=wayland", "--enable-wayland-ime"])
    server = await asyncio.start_server(forward, "127.0.0.1", PORT)
    async with server:
        proc = await asyncio.create_subprocess_exec(*args, url)
        return await proc.wait()


if __name__ == "__main__":
    if not Path("/mnt/proxy").is_socket() or Path(__file__) != Path("/mnt/browser.py"):
        sys.exit("Use claude-guard browser")
    sys.exit(asyncio.run(run(*sys.argv[1:])))
