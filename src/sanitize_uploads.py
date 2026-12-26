#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import os
import shutil
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from claudeguard_sanitize.common import MAX_INPUT_BYTES, unique_dest
from claudeguard_sanitize.formats import sanitize_bytes
from claudeguard_sanitize.transfer_rules import UnsupportedError, MalformedError


def write_text_atomic(path: str, text: str) -> None:
    dest = Path(path)
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_name("." + dest.name + ".tmp-" + str(os.getpid()))
    with open(tmp, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)
        fh.flush()
        os.fsync(fh.fileno())
    os.replace(tmp, dest)


def dispatch(src: Path, tmp: Path, allow_unclean: bool = False):
    data = src.read_bytes()
    try:
        out, changed, unclean = sanitize_bytes(src.name, data, allow_unclean)
    except UnsupportedError as exc:
        raise ValueError("unsupported_format:" + str(exc)) from exc
    except MalformedError as exc:
        raise ValueError("malformed_format:" + str(exc)) from exc
    tmp.write_bytes(out)
    if unclean:
        return "unclean_passthrough", "explicit allow-unclean pass-through; metadata may remain"
    if changed:
        return "cleaned", ""
    return "passed_through", "no removable metadata detected; passed through unchanged"


def process_one(src: Path, output_dir: Path, move_to: Path | None = None, allow_unclean: bool = False) -> dict:
    started = time.time()
    res = {"input": str(src), "name": src.name, "status": "error", "format": src.suffix.lower().lstrip("."),
           "bytes": 0, "detail": "", "output": None}
    tmp = None
    try:
        if src.is_symlink() or not src.is_file():
            raise ValueError("not_regular_file")
        if src.stat().st_size > MAX_INPUT_BYTES:
            raise ValueError("file_too_large")
        output_dir.mkdir(parents=True, exist_ok=True)
        dest = unique_dest(output_dir, src.name)
        if os.path.abspath(dest) == os.path.abspath(src):
            raise ValueError("input_already_in_output_dir")
        tmp = dest.with_name("." + dest.name + ".guardtmp-" + str(os.getpid()))
        status, detail = dispatch(src, tmp, allow_unclean)
        if not tmp.exists() or tmp.stat().st_size == 0:
            raise ValueError("sanitizer_output_empty")
        os.replace(tmp, dest)
        res.update(output=str(dest), bytes=dest.stat().st_size, status=status, detail=detail)
    except Exception as exc:
        if tmp is not None:
            try:
                tmp.unlink()
            except Exception:
                pass
        res.update(status="quarantined", detail=str(exc))
    res["seconds"] = round(time.time() - started, 3)
    if move_to is not None and src.exists():
        try:
            move_to.mkdir(parents=True, exist_ok=True)
            moved = unique_dest(move_to, src.name)
            shutil.move(str(src), str(moved))
            res["original_moved_to"] = str(moved)
            if res["status"] == "quarantined":
                moved.with_name(moved.name + ".quarantine-reason.txt").write_text(
                    json.dumps(res, ensure_ascii=False, indent=2), encoding="utf-8")
        except Exception as exc2:
            res["detail"] += " | original move failed: " + str(exc2)
    return res


def iter_tree(root: Path):
    """Yield (file, relative_parent) for ordinary files inside root."""
    for dirpath, dirnames, filenames in os.walk(root, followlinks=False):
        dirnames[:] = [d for d in dirnames
                       if not d.startswith(".claudeguard")
                       and not (Path(dirpath) / d).is_symlink()]
        for name in sorted(filenames):
            if name.startswith(".claudeguard"):
                continue
            fp = Path(dirpath) / name
            if fp.is_symlink() or not fp.is_file():
                continue
            yield fp, fp.relative_to(root).parent


def main() -> int:
    ap = argparse.ArgumentParser(description="ClaudeGuard metadata sanitizer")
    sub = ap.add_subparsers(dest="cmd")
    m = sub.add_parser("scrub")
    m.add_argument("--manifest", required=True)
    m.add_argument("--output-dir")
    m.add_argument("--json-out")
    m.add_argument("--allow-unclean", action="store_true")
    i = sub.add_parser("inbox")
    i.add_argument("--inbox", required=True)
    i.add_argument("--originals", required=True)
    i.add_argument("--cleaned", required=True)
    i.add_argument("--quarantine", required=True)
    i.add_argument("--json-out")
    i.add_argument("--min-age", type=float, default=1.2)
    i.add_argument("--allow-unclean", action="store_true")
    args = ap.parse_args()
    report = {"tool": "ClaudeGuard sanitizer", "ok": True, "results": []}
    if args.cmd == "scrub":
        manifest = json.loads(Path(args.manifest).read_text(encoding="utf-8-sig"))
        inputs = manifest.get("inputs", []) if isinstance(manifest, dict) else manifest
        out_dir = Path(args.output_dir or (manifest.get("output_dir") if isinstance(manifest, dict) else ".")).expanduser().resolve()
        out_dir.mkdir(parents=True, exist_ok=True)
        for raw in inputs:
            p = Path(raw).expanduser().resolve()
            if not p.exists():
                report["results"].append({"input": str(p), "name": p.name, "status": "quarantined", "detail": "input_missing"})
                continue
            if p.is_dir():
                for src, rel_parent in iter_tree(p):
                    report["results"].append(process_one(src, out_dir / p.name / rel_parent,
                                                         allow_unclean=args.allow_unclean))
            else:
                report["results"].append(process_one(p, out_dir, allow_unclean=args.allow_unclean))
    elif args.cmd == "inbox":
        inbox = Path(args.inbox).expanduser().resolve()
        inbox.mkdir(parents=True, exist_ok=True)
        originals = Path(args.originals).expanduser().resolve()
        cleaned = Path(args.cleaned).expanduser().resolve()
        quarantine = Path(args.quarantine).expanduser().resolve()
        for src, rel_parent in iter_tree(inbox):
            try:
                if time.time() - src.stat().st_mtime < args.min_age:
                    continue
            except FileNotFoundError:
                continue
            r = process_one(src, cleaned / rel_parent, move_to=originals / rel_parent,
                            allow_unclean=args.allow_unclean)
            if r["status"] == "quarantined":
                moved = r.get("original_moved_to")
                if moved and os.path.exists(moved):
                    qdest = unique_dest(quarantine / rel_parent, src.name)
                    shutil.move(moved, str(qdest))
                    r["original_moved_to"] = str(qdest)
                    qdest.with_name(qdest.name + ".quarantine-reason.txt").write_text(
                        json.dumps(r, ensure_ascii=False, indent=2), encoding="utf-8")
                    try:
                        Path(str(moved) + ".quarantine-reason.txt").unlink()
                    except Exception:
                        pass
            report["results"].append(r)
    else:
        ap.print_help()
        return 2
    report["counts"] = {
        "cleaned": sum(1 for r in report["results"] if r["status"] in ("cleaned", "passed_through")),
        "quarantined": sum(1 for r in report["results"] if r["status"] == "quarantined"),
        "unclean": sum(1 for r in report["results"] if r["status"] == "unclean_passthrough"),
    }
    text = json.dumps(report, ensure_ascii=False, indent=2)
    if getattr(args, "json_out", None):
        write_text_atomic(args.json_out, text)
    else:
        print(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
