"""Serialize manual and automatic cleaning, using the upstream sanitizer."""

import fcntl
import json
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from health import ROOT, STATE, load

BASE = Path.home() / "ClaudeGuard"
DIRS = ("inbox", "cleaned", "originals", "quarantine", "reports")


def prepare():
    for key in DIRS:
        directory = BASE / key
        if directory.is_symlink():
            raise ValueError(f"拒绝符号链接 {directory}")
        directory.mkdir(mode=0o700, parents=True, exist_ok=True)


def open_item(key):
    prepare()
    if key == "log":
        dest = STATE / "guard.log"
    elif key in DIRS:
        dest = BASE / key
    else:
        raise ValueError("未知目录")
    return subprocess.call(["xdg-open", dest])


def select(folder):
    # GTK returns paths directly, including filenames containing separators.
    result = subprocess.run(
        [
            "/usr/bin/python3",
            ROOT / "tray.py",
            "choose-folder" if folder else "choose-files",
        ],
        capture_output=True,
        check=True,
        text=True,
    )
    return json.loads(result.stdout)


def process(paths, inbox=False):
    prepare()
    config = load()
    with (
        (BASE / ".claudeguard.lock").open("a") as lock,
        tempfile.NamedTemporaryFile(mode="w") as manifest,
    ):
        fcntl.flock(lock, fcntl.LOCK_EX)
        dest = BASE / "cleaned"
        if inbox:
            if not any(files for _, _, files in os.walk(BASE / "inbox")):
                return None
            args = ["inbox", "--min-age", "2"]
            for key in DIRS[:-1]:
                args.extend(["--" + key, BASE / key])
        else:
            sources = [Path(p).expanduser().resolve() for p in paths]
            if any(p == dest.resolve() or p in dest.resolve().parents for p in sources):
                raise RuntimeError("输入目录不能包含输出目录")
            json.dump(list(map(str, sources)), manifest)
            manifest.flush()
            args = ["scrub", "--manifest", manifest.name, "--output-dir", dest]
        if config["allow_unclean"]:
            args.append("--allow-unclean")
        data = subprocess.check_output(
            [sys.executable, ROOT / "sanitize_uploads.py", *args]
        )
        results = json.loads(data)["results"]
        if not results:
            return None
        log = BASE / "reports" / f"report-{time.time_ns()}.json"
        log.write_bytes(data)
        count = sum(r["status"] == "cleaned" for r in results)
        same = sum(r["status"] == "passed_through" for r in results)
        unclean = sum(r["status"] == "unclean_passthrough" for r in results)
        failed = len(results) - count - same - unclean
        return (
            f"已清理 {count}，原样复制 {same}，未清理放行 {unclean}，未输出 {failed}。详见 {log}",
            int(bool(failed or unclean)),
        )


def watch():
    while True:
        try:
            result = process([], True)
            if result:
                print(result[0], flush=True)
                subprocess.run(
                    ["notify-send", "ClaudeGuard for Ubuntu", result[0]], check=False, timeout=3
                )
            delay = load()["inbox_seconds"]
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as exc:
            print(exc, file=sys.stderr, flush=True)
            delay = 10
        time.sleep(delay)
