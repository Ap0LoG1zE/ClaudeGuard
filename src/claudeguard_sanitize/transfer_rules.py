"""Format detection and the region/provenance field rules used by the guard.

The field-level rules are a Python implementation of Claude-Cage's
transfermeta behaviour (MIT, see THIRD_PARTY_NOTICES-ClaudeCage.txt). It is
self-contained: no Cage process, service or API is called.
"""
from __future__ import annotations

import re

MAX_BYTES = 2 << 30

REGION_KEYS = {
    "latitude", "longitude", "location", "locationiso6709", "locationinformation",
    "locationname", "locationcreated", "locationshown", "country", "countrycode",
    "countryprimarylocationcode", "primarylocationname", "timezone", "timezoneoffset",
    "offsettime", "offsettimeoriginal", "offsettimedigitized", "region", "regioncode",
    "state", "province", "city", "sublocation",
}

TIMEZONE_OFFSET_RE = re.compile(
    r"(?:[T ]\d{2}:?\d{2}(?::?\d{2}(?:\.\d+)?)?|D:\d{8,14})\s*[+-]\d{2}(?::?\d{2}|['’]\d{2}['’]?)"
)
REGION_LANGUAGE_RE = re.compile(r"^[a-z]{2,3}(?:-[a-z]{4})?-(?:[a-z]{2}|[0-9]{3})$", re.I)
PROVENANCE_SPACES = {
    "http://ns.adobe.com/exif/1.0/", "http://cipa.jp/exif/1.0/",
    "http://ns.adobe.com/exif/1.0/aux/", "http://ns.adobe.com/photoshop/1.0/",
    "http://ns.adobe.com/xap/1.0/", "http://purl.org/dc/elements/1.1/",
    "http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/",
    "http://iptc.org/std/Iptc4xmpExt/2008-02-29/",
}

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


def regional_key(key: str) -> bool:
    k = (key or "").strip().lower()
    parts = [p for p in re.split(r"[.:/]", k) if p]
    if not parts:
        return False
    compact = parts[-1].replace("_", "").replace("-", "").replace(" ", "")
    if compact.startswith("gps"):
        return True
    if compact in REGION_KEYS:
        return True
    return len(parts) > 1 and parts[-2] == "location" and compact == "iso6709"


def regional_date(key: str, value: str) -> bool:
    k = (key or "").lower()
    return ("date" in k or "time" in k) and bool(TIMEZONE_OFFSET_RE.search(value or ""))


def provenance_namespace(space: str) -> bool:
    return (space or "") in PROVENANCE_SPACES


def blocked_format(name: str, head: bytes) -> bool:
    for sig in (
        b"8BPS", b"II+\x00", b"MM\x00+", b"\x1a\x45\xdf\xa3", b"OggS",
        b"\x30\x26\xb2\x75\x8e\x66\xcf\x11", b"FLV\x01", b"RF64",
        b"\x00\x00\x00\x0cjP  ", b"\x00\x00\x00\x0cJXL ",
    ):
        if head.startswith(sig):
            return True
    if len(head) >= 12:
        if head[:4] + head[8:12] in (b"RIFFAVI ", b"RIFFCDXA", b"FORMAIFF", b"FORMAIFC"):
            return True
    ext = (name or "").lower().rsplit(".", 1)[-1] if "." in (name or "") else ""
    return ext in {
        "tif", "tiff", "heic", "heif", "hif", "avif", "avifs", "jxl", "jp2", "psd",
        "dng", "raw", "cr2", "cr3", "nef", "arw", "orf", "rw2", "raf",
        "mp3", "mp2", "aac", "m4a", "m4b", "flac", "ogg", "oga", "opus", "aif", "aiff",
        "wma", "ape", "caf", "amr", "mp4", "m4v", "mov", "avi", "mkv", "mka", "webm",
        "wmv", "mpg", "mpeg", "mts", "m2ts", "3gp", "3g2", "flv", "vob",
    }


def mpeg1_layer3_frame_size(head: bytes) -> int:
    if len(head) < 4 or head[0] != 0xFF or (head[1] & 0xFE) != 0xFA or (head[3] & 3) == 2:
        return 0
    rates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0]
    hz = [44100, 48000, 32000, 0]
    bitrate = rates[head[2] >> 4]
    sample_rate = hz[(head[2] >> 2) & 3]
    if bitrate == 0 or sample_rate == 0:
        return 0
    return 144000 * bitrate // sample_rate + ((head[2] >> 1) & 1)


def id3v2_header(head: bytes) -> bool:
    if len(head) < 10 or head[:3] != b"ID3" or not (2 <= head[3] <= 4) or head[4] == 0xFF:
        return False
    return all((b & 0x80) == 0 for b in head[6:10])


def detect_format(name: str, head: bytes) -> str:
    if not head:
        return "unknown"
    if len(head) >= 3 and head[:3] == b"\xff\xd8\xff":
        return "jpeg"
    if head.startswith(PNG_SIGNATURE):
        return "png"
    if head.startswith(b"GIF87a") or head.startswith(b"GIF89a"):
        return "gif"
    if len(head) >= 12 and head[:4] == b"RIFF" and head[8:12] == b"WEBP":
        return "webp"
    if len(head) >= 12 and head[:4] == b"RIFF" and head[8:12] == b"WAVE":
        return "wav"
    if head.lstrip()[:5] == b"%PDF-":
        return "pdf"
    if len(head) >= 4 and head[:4] in (b"II*\x00", b"MM\x00*"):
        return "tiff"
    if head.startswith(b"fLaC"):
        return "flac"
    if id3v2_header(head) or mpeg1_layer3_frame_size(head) != 0:
        return "mp3"
    if len(head) >= 8 and head[4:8] in (b"ftyp", b"moov", b"wide"):
        return "bmff"
    if blocked_format(name, head):
        return "blocked"
    low = (name or "").lower()
    ext = low.rsplit(".", 1)[-1] if "." in low else ""
    if ext in ("docx", "docm", "xlsx", "xlsm", "pptx", "pptm"):
        return "ooxml"
    if ext in ("odt", "ods", "odp", "odg", "odf"):
        return "odf"
    if ext in ("jpg", "jpeg", "png", "gif", "webp", "wav"):
        return "blocked"
    return "unknown"


class UnsupportedError(Exception):
    """The format/field cannot be cleaned safely; explicit pass-through applies."""


class MalformedError(Exception):
    """The structure is not safe to rewrite; explicit pass-through applies."""


def _local(qname: str) -> tuple[str, str]:
    if qname.startswith("{"):
        end = qname.find("}")
        return qname[1:end], qname[end + 1:]
    return "", qname


def scrub_regional_xml(data: bytes) -> tuple[bytes, bool]:
    """Remove only recognised optional XMP provenance fields.

    Returns (possibly new bytes, changed). Re-serialisation is allowed here;
    callers that need fixed offsets own that constraint.
    """
    import io
    import xml.etree.ElementTree as ET

    try:
        parser = ET.XMLParser(target=ET.TreeBuilder(insert_comments=True))
        root = ET.fromstring(data, parser=parser)
    except Exception as exc:
        raise UnsupportedError("invalid_xmp") from exc
    changes = [False]
    nsmap = {}
    try:
        for _, (prefix, uri) in ET.iterparse(io.BytesIO(data), events=("start-ns",)):
            nsmap.setdefault(prefix, uri)
    except Exception:
        pass
    for prefix, uri in nsmap.items():
        try:
            ET.register_namespace(prefix, uri)
        except Exception:
            pass

    def drop_attr_or_raise(space: str, local: str, value: str) -> bool:
        candidate = regional_key(local) or regional_date(local, value)
        if not candidate:
            return False
        if not provenance_namespace(space):
            raise UnsupportedError("regional_field_in_functional_namespace:" + local)
        changes[0] = True
        return True

    def walk(el):
        for k in list(el.attrib.keys()):
            space, local = _local(k)
            value = el.attrib.get(k) or ""
            if drop_attr_or_raise(space, local, value):
                del el.attrib[k]
        text = "".join(el.itertext()).strip()
        space, local = _local(el.tag) if isinstance(el.tag, str) else ("", "")
        drop = False
        if local:
            if regional_key(local):
                if not provenance_namespace(space):
                    raise UnsupportedError("regional_field_in_functional_namespace:" + local)
                drop = True
            if regional_date(local, text):
                if not provenance_namespace(space):
                    raise UnsupportedError("regional_field_in_functional_namespace:" + local)
                drop = True
            if local == "language" and space == "http://purl.org/dc/elements/1.1/" and REGION_LANGUAGE_RE.match(text):
                drop = True
        if drop:
            changes[0] = True
            return None, True
        for child in list(el):
            _, child_drop = walk(child)
            if child_drop:
                el.remove(child)
        return el, False

    root_local = _local(root.tag)[1] if isinstance(root.tag, str) else ""
    root_space = _local(root.tag)[0] if isinstance(root.tag, str) else ""
    if not ((root_local == "xmpmeta" and root_space == "adobe:ns:meta/") or
            (root_local == "RDF" and root_space == "http://www.w3.org/1999/02/22-rdf-syntax-ns#")):
        raise UnsupportedError("unsupported_xmp_root")
    if not changes[0] and len(list(root)) == 0:
        return data, False
    # Drop comments (ElementTree only keeps them when requested).
    for parent in root.iter():
        for child in list(parent):
            if not isinstance(child.tag, str):
                parent.remove(child)
                changes[0] = True
    walk(root)
    if not changes[0]:
        return data, False
    try:
        out = ET.tostring(root, encoding="utf-8", xml_declaration=True)
    except Exception as exc:
        raise UnsupportedError("xmp_serialise_failed") from exc
    return out, True
