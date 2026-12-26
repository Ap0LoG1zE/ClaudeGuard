import io
import json
import os
import struct
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "src"))
from sanitize_uploads import process_one
from PIL import Image
from pypdf import PdfReader, PdfWriter
from docx import Document
from openpyxl import Workbook, load_workbook
from pptx import Presentation

def must(cond, msg):
    if not cond:
        raise AssertionError(msg)

def main():
    work = Path(tempfile.mkdtemp(prefix="cg-sanitize-test-"))
    src, out = work / "in", work / "out"
    src.mkdir(); out.mkdir()
    results = []

    # JPEG: author + EXIF must disappear after re-encode.
    p = src / "photo.jpg"
    ex = Image.Exif(); ex[0x010F] = "SecretCameraMaker"; ex[0x013B] = "SecretArtist"
    Image.new("RGB", (32, 24), (10, 120, 200)).save(p, exif=ex, quality=90)
    r = process_one(p, out); results.append(r)
    with Image.open(out / p.name) as im:
        must(r["status"] == "cleaned" and not im.getexif(), "jpeg exif survived")

    # PDF: Info metadata must disappear.
    p = src / "doc.pdf"
    w = PdfWriter(); w.add_blank_page(width=200, height=200)
    w.add_metadata({"/Author": "Secret Author", "/Title": "Secret Title", "/Subject": "Secret Subject"})
    with open(p, "wb") as fh: w.write(fh)
    r = process_one(p, out); results.append(r)
    meta = PdfReader(str(out / p.name)).metadata or {}
    must(r["status"] == "cleaned" and not any("Secret" in str(v) for v in meta.values()), "pdf metadata survived")

    # OOXML: author/title/custom props must disappear.
    p = src / "notes.docx"
    d = Document(); d.add_paragraph("hello claude")
    d.core_properties.author = "Secret Author"; d.core_properties.title = "Secret Title"
    d.core_properties.last_modified_by = "Secret Editor"; d.core_properties.comments = "Secret Comment"
    d.save(p)
    r = process_one(p, out); results.append(r)
    d2 = Document(out / p.name); cp = d2.core_properties
    must(r["status"] == "cleaned" and not cp.author and not cp.title and not cp.last_modified_by, "docx metadata survived")

    p = src / "sheet.xlsx"
    wb = Workbook(); ws = wb.active; ws["A1"] = "safe data"
    wb.properties.creator = "Secret Author"; wb.properties.lastModifiedBy = "Secret Editor"
    wb.properties.title = "Secret Title"; wb.save(p)
    r = process_one(p, out); results.append(r)
    wb2 = load_workbook(out / p.name); pr = wb2.properties
    must(r["status"] == "cleaned" and pr.creator != "Secret Author" and pr.lastModifiedBy != "Secret Editor" and pr.title != "Secret Title" and wb2.active["A1"].value == "safe data", "xlsx metadata survived")

    p = src / "deck.pptx"
    prs = Presentation(); slide = prs.slides.add_slide(prs.slide_layouts[6]); prs.core_properties.author = "Secret Author"
    prs.save(p)
    r = process_one(p, out); results.append(r)
    prs2 = Presentation(out / p.name)
    must(r["status"] == "cleaned" and not prs2.core_properties.author and len(prs2.slides) == 1, "pptx metadata survived")

    # MP3: ID3v2 + ID3v1 removed, frame payload untouched.
    p = src / "voice.mp3"
    frame = b"\xff\xfb" + b"\x11" * 80
    p.write_bytes(b"ID3\x04\x00\x00\x00\x00\x00\x05hello" + frame + b"TAG" + b"Secret".ljust(125, b"\x00"))
    r = process_one(p, out); results.append(r)
    must(r["status"] == "cleaned" and (out / p.name).read_bytes() == frame, "mp3 tags not stripped exactly")

    # FLAC: only STREAMINFO + audio frames remain.
    p = src / "song.flac"
    info = b"\x00" * 34
    comment = b"TITLE=SecretArtist"
    raw = b"fLaC" + bytes([0x00]) + len(info).to_bytes(3, "big") + info + bytes([0x84]) + len(comment).to_bytes(3, "big") + comment + b"AUDIOFRAMES"
    p.write_bytes(raw)
    r = process_one(p, out); results.append(r)
    must(r["status"] == "cleaned" and (out / p.name).read_bytes() == b"fLaC\x80\x00\x00\x22" + info + b"AUDIOFRAMES", "flac metadata blocks survived")

    # WAV: LIST metadata dropped, fmt+data kept.
    import wave
    p = src / "tone.wav"
    with wave.open(str(p), "wb") as wf:
        wf.setnchannels(1); wf.setsampwidth(2); wf.setframerate(8000); wf.writeframes(b"\x00\x01" * 40)
    extra = b"LIST" + struct.pack("<I", 16) + b"INFOISFT" + struct.pack("<I", 4) + b"evil"
    p.write_bytes(p.read_bytes() + extra)
    r = process_one(p, out); results.append(r)
    outwav = (out / p.name).read_bytes()
    must(r["status"] == "cleaned" and b"LIST" not in outwav and b"evil" not in outwav and b"data" in outwav, "wav metadata chunk survived")

    # MP4: metadata boxes removed, mdat payload untouched.
    def box(t, payload): return struct.pack(">I", 8 + len(payload)) + t + payload
    p = src / "clip.mp4"
    mvhd = box(b"mvhd", b"\x00\x00\x00\x00" + struct.pack(">II", 12345, 67890) + b"\x00" * 80)
    moov = box(b"moov", mvhd + box(b"udta", b"SECRETGPS"))
    mp4 = box(b"ftyp", b"isom\x00\x00\x02\x00isomiso2") + moov + box(b"mdat", b"MEDIA-PAYLOAD-123")
    p.write_bytes(mp4)
    r = process_one(p, out); results.append(r)
    clean = (out / p.name).read_bytes()
    must(r["status"] == "cleaned" and b"SECRETGPS" not in clean and b"MEDIA-PAYLOAD-123" in clean and b"udta" not in clean and struct.pack(">II", 12345, 67890) not in clean, "mp4 metadata/timestamps survived")

    # Text bytes preserved; unknown format quarantined; original untouched.
    p = src / "main.py"; p.write_text("print('hi')\n", encoding="utf-8")
    r = process_one(p, out); results.append(r)
    must(r["status"] == "copied_text" and (out / p.name).read_bytes() == p.read_bytes(), "text copy changed")
    p = src / "mystery.bin"; p.write_bytes(b"unknown")
    r = process_one(p, out); results.append(r)
    must(r["status"] == "quarantined" and p.exists() and not (out / p.name).exists(), "unknown not quarantined safely")

    bad = [x for x in results if x["status"] == "error"]
    print(json.dumps({"passed": len(results) - len(bad), "total": len(results), "quarantined_expected": [x["name"] for x in results if x["status"] == "quarantined"]}, ensure_ascii=False))
    if bad:
        print(json.dumps(bad, ensure_ascii=False, indent=2)); return 1
    return 0

if __name__ == "__main__":
    sys.exit(main())
