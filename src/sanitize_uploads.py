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
from claudeguard_sanitize.common import MAX_INPUT_BYTES, IMAGE_FORMATS, TEXT_EXTS, unique_dest
from claudeguard_sanitize.images import clean_image
from claudeguard_sanitize.pdf_clean import clean_pdf
from claudeguard_sanitize.ooxml_clean import clean_ooxml
from claudeguard_sanitize.audio_clean import clean_mp3, clean_flac, clean_wav
from claudeguard_sanitize.mp4_clean import clean_mp4


def write_text_atomic(path: str, text: str) -> None:
    dest = Path(path)
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_name("." + dest.name + ".tmp-" + str(os.getpid()))
    with open(tmp, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)
        fh.flush()
        os.fsync(fh.fileno())
    os.replace(tmp, dest)


UNSUPPORTED_IMAGES = {".heic", ".heif", ".avif", ".raw", ".cr2", ".nef", ".arw", ".dng"}
UNSUPPORTED_OFFICE = {".doc", ".xls", ".ppt", ".docm", ".xlsm", ".pptm", ".xlsb"}
UNSUPPORTED_MEDIA = {".ogg", ".opus", ".oga", ".aac", ".mka", ".mkv", ".webm", ".avi", ".wmv", ".wma", ".3gp", ".ts", ".m2ts"}
UNSUPPORTED_ARCHIVE = {".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz"}

def dispatch(src: Path, tmp: Path):
    ext = src.suffix.lower()
    if ext in IMAGE_FORMATS:
        return "cleaned", clean_image(src, tmp)
    if ext == ".pdf":
        return "cleaned", clean_pdf(src, tmp)
    if ext in (".docx", ".xlsx", ".pptx"):
        return "cleaned", clean_ooxml(src, tmp)
    if ext == ".mp3":
        return "cleaned", clean_mp3(src, tmp)
    if ext == ".flac":
        return "cleaned", clean_flac(src, tmp)
    if ext == ".wav":
        return "cleaned", clean_wav(src, tmp)
    if ext in (".mp4", ".m4v", ".mov", ".m4a"):
        return "cleaned", clean_mp4(src, tmp)
    if ext in TEXT_EXTS or src.name.lower() in TEXT_EXTS:
        shutil.copyfile(src, tmp)
        return "copied_text", "plain text/source: no container metadata; copied byte-for-byte"
    if ext in UNSUPPORTED_IMAGES:
        raise ValueError("image_format_not_supported_by_sanitizer")
    if ext in UNSUPPORTED_OFFICE:
        raise ValueError("legacy_or_macro_office_quarantined")
    if ext in UNSUPPORTED_MEDIA:
        raise ValueError("media_format_not_supported_by_sanitizer")
    if ext in UNSUPPORTED_ARCHIVE:
        raise ValueError("archive_not_inspected_by_sanitizer")
    raise ValueError("unknown_format_quarantined")

def process_one(src: Path, output_dir: Path, move_to: Path | None = None) -> dict:
    started = time.time()
    res = {"input": str(src), "name": src.name, "status": "error", "format": src.suffix.lower().lstrip("."), "bytes": 0, "detail": "", "output": None}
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
        status, detail = dispatch(src, tmp)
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

def main() -> int:
    ap = argparse.ArgumentParser(description="ClaudeGuard metadata sanitizer")
    sub = ap.add_subparsers(dest="cmd")
    m = sub.add_parser("scrub")
    m.add_argument("--manifest", required=True)
    m.add_argument("--output-dir")
    m.add_argument("--json-out")
    i = sub.add_parser("inbox")
    i.add_argument("--inbox", required=True)
    i.add_argument("--originals", required=True)
    i.add_argument("--cleaned", required=True)
    i.add_argument("--quarantine", required=True)
    i.add_argument("--json-out")
    i.add_argument("--min-age", type=float, default=1.2)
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
            else:
                report["results"].append(process_one(p, out_dir))
    elif args.cmd == "inbox":
        inbox = Path(args.inbox).expanduser().resolve()
        inbox.mkdir(parents=True, exist_ok=True)
        originals = Path(args.originals).expanduser().resolve()
        cleaned = Path(args.cleaned).expanduser().resolve()
        quarantine = Path(args.quarantine).expanduser().resolve()
        for src in sorted(inbox.iterdir()):
            if not src.is_file() or src.name.startswith(".claudeguard"):
                continue
            try:
                if time.time() - src.stat().st_mtime < args.min_age:
                    continue
            except FileNotFoundError:
                continue
            r = process_one(src, cleaned, move_to=originals)
            if r["status"] == "quarantined":
                moved = r.get("original_moved_to")
                if moved and os.path.exists(moved):
                    qdest = unique_dest(quarantine, src.name)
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
        "cleaned": sum(1 for r in report["results"] if r["status"] in ("cleaned", "copied_text")),
        "quarantined": sum(1 for r in report["results"] if r["status"] == "quarantined"),
    }
    text = json.dumps(report, ensure_ascii=False, indent=2)
    if getattr(args, "json_out", None):
        write_text_atomic(args.json_out, text)
    else:
        print(text)
    return 0

if __name__ == "__main__":
    sys.exit(main())
