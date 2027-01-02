import io
import json
import os
import struct
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "ubuntu"))
from sanitize_uploads import process_one
from PIL import Image, PngImagePlugin
from pypdf import PdfReader, PdfWriter
from docx import Document


def must(cond, msg):
    if not cond:
        raise AssertionError(msg)


def syncsafe(n):
    return bytes([(n >> 21) & 0x7F, (n >> 14) & 0x7F, (n >> 7) & 0x7F, n & 0x7F])


def id3_frame(fid, payload):
    return fid + struct.pack(">I", len(payload)) + b"\x00\x00" + payload


def main():
    work = Path(tempfile.mkdtemp(prefix="cg-sanitize-test-"))
    src, out = work / "in", work / "out"
    src.mkdir()
    out.mkdir()
    results = []

    # JPEG: EXIF author/camera removed, orientation kept, pixels untouched.
    p = src / "photo.jpg"
    ex = Image.Exif()
    ex[0x010F] = "SecretCameraMaker"
    ex[0x013B] = "SecretArtist"
    ex[0x0112] = 6
    Image.new("RGB", (32, 24), (10, 120, 200)).save(p, exif=ex, quality=90)
    r = process_one(p, out)
    results.append(r)
    with Image.open(out / p.name) as im:
        must(r["status"] == "cleaned", "jpeg not cleaned")
        must(not im.getexif().get(0x010F) and not im.getexif().get(0x013B), "jpeg exif survived")
        must(im.getexif().get(0x0112) == 6, "jpeg orientation lost")
        must(im.tobytes() == Image.open(p).tobytes(), "jpeg pixels changed")

    # PNG: text chunks gone, pixels unchanged.
    p = src / "shot.png"
    info = PngImagePlugin.PngInfo()
    info.add_text("Comment", "secret")
    info.add_text("Author", "Secret")
    Image.new("RGB", (32, 24), (10, 120, 200)).save(p, pnginfo=info)
    r = process_one(p, out)
    results.append(r)
    with Image.open(out / p.name) as im:
        must(r["status"] == "cleaned", "png not cleaned")
        must("Comment" not in im.info and "Author" not in im.info, "png text survived")
        must(im.tobytes() == Image.open(p).tobytes(), "png pixels changed")

    # GIF: animation and loop kept, comment removed.
    p = src / "anim.gif"
    frames = [Image.new("RGB", (16, 16), (255, 0, 0)), Image.new("RGB", (16, 16), (0, 0, 255))]
    frames[0].save(p, save_all=True, append_images=frames[1:], loop=0, duration=100, comment=b"secret-gif")
    r = process_one(p, out)
    results.append(r)
    with Image.open(out / p.name) as im:
        must(r["status"] == "cleaned", "gif not cleaned")
        must(im.n_frames == 2 and im.info.get("loop") == 0, "gif animation/loop lost")
        must(not im.info.get("comment"), "gif comment survived")

    # WebP: EXIF removed, pixels unchanged.
    p = src / "pic.webp"
    Image.new("RGB", (32, 24), (10, 120, 200)).save(p, "WEBP", exif=ex, quality=90)
    r = process_one(p, out)
    results.append(r)
    with Image.open(out / p.name) as im:
        must(r["status"] == "cleaned", "webp not cleaned")
        must(not im.getexif().get(0x010F), "webp exif survived")
        must(im.tobytes() == Image.open(p).tobytes(), "webp pixels changed")

    # OOXML: properties cleared, document body kept.
    p = src / "notes.docx"
    d = Document()
    d.add_paragraph("hello claude")
    d.core_properties.author = "Secret Author"
    d.core_properties.title = "Secret Title"
    d.save(p)
    r = process_one(p, out)
    results.append(r)
    d2 = Document(out / p.name)
    must(r["status"] == "cleaned", "docx not cleaned")
    must(not d2.core_properties.author and not d2.core_properties.title, "docx properties survived")
    must(d2.paragraphs[0].text == "hello claude", "docx body changed")
    with zipfile.ZipFile(out / p.name) as z:
        must("word/styles.xml" in z.namelist(), "docx styles dropped")

    # PDF: regional fields removed, title/author/language kept.
    p = src / "doc.pdf"
    w = PdfWriter()
    w.add_blank_page(width=200, height=200)
    w.add_metadata({"/Author": "Secret Author", "/Title": "Secret Title", "/Country": "CN",
                    "/CreationDate": "D:20250101000000+08'00'"})
    xmp = (b'<?xpacket begin="\xef\xbb\xbf" id="W5M0MpCehiHzreSzNTczkc9d"?>'
           b'<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">'
           b'<rdf:Description rdf:about="" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/" '
           b'xmlns:xmp="http://ns.adobe.com/xap/1.0/" photoshop:City="Shanghai" '
           b'xmp:CreateDate="2025-01-01T00:00:00+08:00"><photoshop:Country>CN</photoshop:Country>'
           b'<dc:language xmlns:dc="http://purl.org/dc/elements/1.1/">zh-CN</dc:language>'
           b'</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end="w"?>')
    w.xmp_metadata = xmp
    with open(p, "wb") as fh:
        w.write(fh)
    r = process_one(p, out)
    results.append(r)
    rd = PdfReader(str(out / p.name))
    meta = rd.metadata or {}
    must(r["status"] == "cleaned" and len(rd.pages) == 1, "pdf not cleaned")
    must(meta.get("/Author") == "Secret Author" and meta.get("/Title") == "Secret Title", "pdf over-cleaned")
    must("/Country" not in meta and "/CreationDate" not in meta, "pdf regional field survived")
    xmp_out = rd.xmp_metadata.stream.get_data()
    must(b"Shanghai" not in xmp_out and b"zh-CN" not in xmp_out, "pdf xmp regional field survived")

    # OOXML/ODF property roots are emptied only for genuine property parts.
    p = src / "sheet.xlsx"
    from openpyxl import Workbook
    wb = Workbook()
    wb.active["A1"] = "safe data"
    wb.properties.creator = "Secret Author"
    wb.save(p)
    r = process_one(p, out)
    results.append(r)
    from openpyxl import load_workbook
    wb2 = load_workbook(out / p.name)
    must(r["status"] == "cleaned" and wb2.active["A1"].value == "safe data", "xlsx content changed")
    must(wb2.properties.creator != "Secret Author", "xlsx creator survived")

    # MP3: regional ID3 frames dropped; title/language/audio kept.
    p = src / "voice.mp3"
    frames = (id3_frame(b"TXXX", b"\x00COUNTRY\x00CN") +
              id3_frame(b"TXXX", b"\x00CITY\x00Shanghai") +
              id3_frame(b"TLAN", b"\x00eng") +
              id3_frame(b"TIT2", b"\x00Keep Title"))
    header = b"ID3\x03\x00\x00" + syncsafe(len(frames))
    audio = (b"\xff\xfb\x11\x00" + b"X" * 100) * 2
    p.write_bytes(header + frames + audio)
    r = process_one(p, out)
    results.append(r)
    cleaned = (out / p.name).read_bytes()
    must(r["status"] == "cleaned", "mp3 not cleaned")
    must(b"COUNTRY" not in cleaned and b"Shanghai" not in cleaned, "mp3 regional frame survived")
    must(b"TLAN" in cleaned and b"Keep Title" in cleaned and cleaned.endswith(audio), "mp3 over-cleaned")

    # FLAC: country comment removed, language/title/audio kept.
    p = src / "song.flac"
    lib = struct.pack("<I", 7) + b"vendor1" + struct.pack("<I", 3)
    for s in (b"TITLE=Hidden Artist", b"COUNTRY=CN", b"LANGUAGE=eng"):
        lib += struct.pack("<I", len(s)) + s
    info = b"\x00" * 34
    raw = b"fLaC" + bytes([0]) + len(info).to_bytes(3, "big") + info + \
        bytes([0x84]) + len(lib).to_bytes(3, "big") + lib + b"AUDIOFRAMES"
    p.write_bytes(raw)
    r = process_one(p, out)
    results.append(r)
    cleaned = (out / p.name).read_bytes()
    must(r["status"] == "cleaned", "flac not cleaned")
    must(b"COUNTRY=CN" not in cleaned and b"LANGUAGE=eng" in cleaned and b"AUDIOFRAMES" in cleaned, "flac scope wrong")

    # WAV: LIST INFO removed; fmt/data kept.
    import wave
    p = src / "tone.wav"
    with wave.open(str(p), "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(8000)
        wf.writeframes(b"\x00\x01" * 40)
    wav = bytearray(p.read_bytes())
    wav += b"LIST" + struct.pack("<I", 16) + b"INFOISFT" + struct.pack("<I", 4) + b"evil"
    wav[4:8] = struct.pack("<I", len(wav) - 8)
    p.write_bytes(bytes(wav))
    r = process_one(p, out)
    results.append(r)
    cleaned = (out / p.name).read_bytes()
    must(r["status"] == "cleaned" and b"LIST" not in cleaned, "wav metadata survived")
    with wave.open(io.BytesIO(cleaned)) as wf:
        must(wf.getnframes() == 40, "wav frames changed")

    # TIFF: structure-aware cleaning must not corrupt the image.
    p = src / "plain.tiff"
    exif = Image.Exif()
    exif[0x013B] = "SecretArtist"
    Image.new("RGB", (20, 16), (1, 2, 3)).save(p, "TIFF", exif=exif)
    r = process_one(p, out)
    results.append(r)
    with Image.open(out / p.name) as im:
        must(r["status"] in ("cleaned", "passed_through"), "tiff not passed")
        must(im.size == (20, 16) and im.tobytes() == Image.open(p).tobytes(), "tiff pixels changed")

    # ODF: meta.xml cleared, document body kept.
    odt = io.BytesIO()
    with zipfile.ZipFile(odt, "w") as z:
        z.writestr("mimetype", "application/vnd.oasis.opendocument.text")
        z.writestr("content.xml", "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\"><office:body><office:text><text:p xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\">Hello</text:p></office:text></office:body></office:document-content>")
        z.writestr("meta.xml", "<office:document-meta xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\"><office:meta><meta:generator xmlns:meta=\"urn:oasis:names:tc:opendocument:xmlns:meta:1.0\">secret</meta:generator></office:meta></office:document-meta>")
    from claudeguard_sanitize.formats import sanitize_bytes
    clean_odt, changed, unclean = sanitize_bytes("note.odt", odt.getvalue())
    with zipfile.ZipFile(io.BytesIO(clean_odt)) as z:
        must(changed and b"secret" not in z.read("meta.xml"), "odf meta not cleared")
        must(b"Hello" in z.read("content.xml"), "odf content changed")

    # MP4: optional metadata boxes freed, timestamps/mdat untouched.
    def box(t, payload):
        return struct.pack(">I", 8 + len(payload)) + t + payload
    p = src / "clip.mp4"
    mvhd = box(b"mvhd", b"\x00\x00\x00\x00" + struct.pack(">II", 12345, 67890) + b"\x00" * 80)
    udta = box(b"udta", box(b"\xa9xyz", b"+00.000+000.000/"))
    mp4 = box(b"ftyp", b"isom\x00\x00\x02\x00isomiso2") + box(b"moov", mvhd + udta) + \
        box(b"mdat", b"MEDIA-PAYLOAD-123")
    p.write_bytes(mp4)
    r = process_one(p, out)
    results.append(r)
    cleaned = (out / p.name).read_bytes()
    must(r["status"] == "cleaned" and b"\xa9xyz" not in cleaned, "mp4 metadata survived")
    must(b"MEDIA-PAYLOAD-123" in cleaned and struct.pack(">II", 12345, 67890) in cleaned, "mp4 content/timing changed")
    must(len(cleaned) == len(mp4), "mp4 size changed")

    # Unknown ordinary file passes through unchanged.
    p = src / "main.py"
    p.write_text("print('hi')\n", encoding="utf-8")
    r = process_one(p, out)
    results.append(r)
    must(r["status"] == "passed_through" and (out / p.name).read_bytes() == p.read_bytes(), "unknown file not passed through")

    # Blocked media is quarantined by default and passes only with consent.
    p = src / "blocked.psd"
    p.write_bytes(b"8BPS" + b"secret-bytes")
    r = process_one(p, out)
    results.append(r)
    must(r["status"] == "quarantined" and not (out / p.name).exists(), "blocked media not quarantined")
    r = process_one(p, out, allow_unclean=True)
    results.append(r)
    must(r["status"] == "unclean_passthrough" and (out / p.name).read_bytes() == p.read_bytes(), "explicit pass-through failed")

    # Recursive folder scrub preserves the tree; allow-unclean passes blocked files.
    bundle = src / "bundle"
    (bundle / "sub").mkdir(parents=True)
    (bundle / "a.txt").write_text("plain", encoding="utf-8")
    Image.new("RGB", (16, 16), (1, 2, 3)).save(bundle / "sub" / "p.jpg", exif=ex)
    (bundle / "blocked.psd").write_bytes(b"8BPS" + b"abc")
    manifest = work / "manifest.json"
    manifest.write_text(json.dumps({"inputs": [str(bundle)], "output_dir": str(out)}), encoding="utf-8")
    report = work / "report.json"
    cp = subprocess.run([sys.executable, str(ROOT / "ubuntu" / "sanitize_uploads.py"), "scrub",
                         "--manifest", str(manifest), "--json-out", str(report), "--output-dir", str(out),
                         "--allow-unclean"], capture_output=True, text=True)
    must(cp.returncode == 0, "folder scrub failed: " + cp.stderr)
    rep = json.loads(report.read_text(encoding="utf-8"))
    must((out / "bundle" / "a.txt").is_file(), "folder file missing")
    must((out / "bundle" / "sub" / "p.jpg").is_file(), "nested folder path not preserved")
    must((out / "bundle" / "blocked.psd").is_file(), "allow-unclean folder file missing")
    must(rep["counts"]["unclean"] == 1, "unclean count wrong")

    # Inbox recursively keeps directories for cleaned and originals.
    inbox = work / "inbox"
    (inbox / "sub").mkdir(parents=True)
    (inbox / "sub" / "note.txt").write_text("inbox note", encoding="utf-8")
    before = os.stat(inbox / "sub" / "note.txt").st_mtime
    if before > 0:
        os.utime(inbox / "sub" / "note.txt", (before - 5, before - 5))
    cp = subprocess.run([sys.executable, str(ROOT / "ubuntu" / "sanitize_uploads.py"), "inbox",
                         "--inbox", str(inbox), "--originals", str(work / "orig"),
                         "--cleaned", str(work / "cleaned2"), "--quarantine", str(work / "quarantine")],
                        capture_output=True, text=True)
    must(cp.returncode == 0, "inbox failed: " + cp.stderr)
    must((work / "cleaned2" / "sub" / "note.txt").is_file(), "inbox nested cleaned path missing")
    must((work / "orig" / "sub" / "note.txt").is_file(), "inbox nested original path missing")

    bad = [x for x in results if x["status"] == "error"]
    print(json.dumps({"passed": len(results) - len(bad), "total": len(results),
                      "quarantined_expected": [x["name"] for x in results if x["status"] == "quarantined"]}, ensure_ascii=False))
    if bad:
        print(json.dumps(bad, ensure_ascii=False, indent=2))
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
