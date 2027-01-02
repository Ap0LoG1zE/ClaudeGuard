"""Selective region/date metadata cleanup for MP3, FLAC and WAV.

The audio bitstream is copied. Language frames, seek tables, cues and other
functional fields are kept; unsupported container variants need consent.
"""
from __future__ import annotations

import struct

from .transfer_rules import (
    MalformedError, UnsupportedError, regional_key, regional_date,
    mpeg1_layer3_frame_size,
)


def _syncsafe(b: bytes) -> int:
    if len(b) != 4:
        raise UnsupportedError("bad_syncsafe")
    n = 0
    for v in b:
        if v & 0x80:
            raise UnsupportedError("bad_syncsafe")
        n = (n << 7) | v
    return n


def _id3_text(b: bytes) -> str:
    if not b:
        raise UnsupportedError("empty_id3_text")
    enc = b[0]
    payload = b[1:]
    if enc in (0, 3):
        return payload.decode("latin-1") if enc == 0 else payload.decode("utf-8", "replace")
    if enc == 1:
        if len(payload) < 2:
            raise UnsupportedError("bad_utf16")
        if payload[:2] == b"\xff\xfe":
            return payload[2:].decode("utf-16-le", "replace")
        if payload[:2] == b"\xfe\xff":
            return payload[2:].decode("utf-16-be", "replace")
        raise UnsupportedError("bad_utf16_bom")
    if enc == 2:
        if len(payload) % 2:
            raise UnsupportedError("bad_utf16_length")
        return payload.decode("utf-16-be", "replace")
    raise UnsupportedError("bad_id3_encoding")


def _strip_id3v1(data: bytes) -> tuple[bytes, bool]:
    size = len(data)
    pos = 0
    while pos < size:
        left = size - pos
        if left == 128 and pos > 0 and data[pos:pos + 3] == b"TAG":
            return data[:pos], True
        frame = mpeg1_layer3_frame_size(data[pos:pos + 4])
        if frame == 0 or frame > left:
            raise UnsupportedError("invalid_mpeg_frames")
        pos += frame
    return data, False


def clean_mp3(data: bytes) -> tuple[bytes, bool]:
    size = len(data)
    if size < 10 or data[:3] != b"ID3":
        return _strip_id3v1(data)
    h = data[:10]
    version = h[3]
    flags = h[5]
    if version not in (3, 4) or (flags & ~0x10) != 0 or (version == 3 and flags != 0):
        raise UnsupportedError("unsupported_id3_version")
    n = _syncsafe(h[6:10])
    if n > (16 << 20) or n + 10 > size:
        raise UnsupportedError("bad_id3_size")
    body = data[10:10 + n]
    kept = bytearray()
    changed = False
    pos = 0
    while pos < len(body):
        if body[pos] == 0:
            if any(v != 0 for v in body[pos:]):
                raise UnsupportedError("nonzero_id3_padding")
            break
        if len(body) - pos < 10:
            raise UnsupportedError("truncated_id3_frame")
        frame = body[pos:pos + 10]
        fid = frame[:4]
        if version == 4:
            length = _syncsafe(frame[4:8])
        else:
            length = int.from_bytes(frame[4:8], "big")
        if length > len(body) - pos - 10 or frame[9] != 0:
            raise UnsupportedError("bad_id3_frame_length")
        payload = body[pos + 10:pos + 10 + length]
        drop = False
        if fid == b"TXXX":
            text = _id3_text(payload)
            key, _, value = text.partition("\x00")
            drop = regional_key(key) or regional_date(key, value)
        elif fid == b"PRIV":
            owner = payload.split(b"\x00", 1)[0].decode("latin-1")
            drop = regional_key(owner)
        elif fid in (b"TDRC", b"TDRL", b"TDEN", b"TDTG"):
            drop = regional_date("date", _id3_text(payload))
        if drop:
            changed = True
        else:
            kept += body[pos:pos + 10 + length]
        pos += 10 + length
    if version == 4 and (flags & 0x10) != 0:
        raise UnsupportedError("id3v2_footer")
    if size >= 32 and b"APETAGEX" in data[-32:]:
        raise UnsupportedError("ape_tag")
    if n + 10 + 2 > size or data[n + 10] != 0xFF or (data[n + 11] & 0xE0) != 0xE0:
        raise UnsupportedError("no_mpeg_audio_after_id3")
    out = h + bytes(kept) + b"\x00" * (n - len(kept)) + data[10 + n:]
    return out, changed


def _clean_flac_picture(b: bytes) -> tuple[bytes, bool]:
    if len(b) < 8:
        raise UnsupportedError("bad_flac_picture")
    pos = 4

    def read_string() -> bytes:
        nonlocal pos
        if len(b) - pos < 4:
            raise UnsupportedError("bad_flac_picture_string")
        n = int.from_bytes(b[pos:pos + 4], "big")
        pos += 4
        if n > len(b) - pos:
            raise UnsupportedError("bad_flac_picture_string")
        s = b[pos:pos + n]
        pos += n
        return s

    mime = read_string()
    read_string()  # description
    if len(b) - pos < 20:
        raise UnsupportedError("bad_flac_picture")
    pos += 16
    n = int.from_bytes(b[pos:pos + 4], "big")
    pos += 4
    if n != len(b) - pos:
        raise UnsupportedError("bad_flac_picture_data")
    if mime == b"-->":
        return b, False
    ext = {b"image/jpeg": ".jpg", b"image/png": ".png", b"image/webp": ".webp"}.get(mime)
    if ext is None:
        raise UnsupportedError("flac_picture_mime")
    from .formats import sanitize_bytes
    try:
        clean, changed, _ = sanitize_bytes("cover" + ext, b[pos:], False)
    except (UnsupportedError, MalformedError):
        raise
    if not changed:
        return b, False
    if len(clean) + pos > 0xFFFFFF:
        raise UnsupportedError("flac_picture_too_large")
    out = bytearray(b[:pos - 4] + len(clean).to_bytes(4, "big") + clean)
    return bytes(out), True


def _clean_vorbis_comments(b: bytes) -> tuple[bytes, bool]:
    pos = 0

    def read() -> bytes:
        nonlocal pos
        if len(b) - pos < 4:
            raise UnsupportedError("bad_vorbis_comments")
        n = int.from_bytes(b[pos:pos + 4], "little")
        pos += 4
        if n > len(b) - pos:
            raise UnsupportedError("bad_vorbis_comments")
        v = b[pos:pos + n]
        pos += n
        return v

    vendor = read()
    if len(b) - pos < 4:
        raise UnsupportedError("bad_vorbis_comments")
    count = int.from_bytes(b[pos:pos + 4], "little")
    pos += 4
    if count > len(b) // 4:
        raise UnsupportedError("bad_vorbis_comments")
    entries = []
    changed = False
    for _ in range(count):
        v = read()
        key, sep, value = v.decode("utf-8", "replace").partition("=")
        if sep and (regional_key(key) or regional_date(key, value)):
            changed = True
            continue
        entries.append(v)
    if pos != len(b):
        raise UnsupportedError("vorbis_comment_trailing_data")

    def pack(v: bytes) -> bytes:
        return len(v).to_bytes(4, "little") + v

    out = pack(vendor) + len(entries).to_bytes(4, "little") + b"".join(pack(v) for v in entries)
    return out, changed


def clean_flac(data: bytes) -> tuple[bytes, bool]:
    if data[:4] != b"fLaC":
        raise UnsupportedError("not_flac")
    pos = 4
    blocks = []
    changed = False
    total = 0
    for index in range(4096):
        if pos + 4 > len(data):
            raise UnsupportedError("truncated_flac_metadata")
        h = data[pos:pos + 4]
        pos += 4
        typ = h[0] & 0x7F
        n = (h[1] << 16) | (h[2] << 8) | h[3]
        total += n
        if n > (8 << 20) or total > (64 << 20):
            raise UnsupportedError("flac_metadata_too_large")
        if (index == 0 and (typ != 0 or n != 34)) or (index > 0 and typ == 0) or typ == 127:
            raise UnsupportedError("bad_flac_block")
        if pos + n > len(data):
            raise UnsupportedError("truncated_flac_block")
        b = data[pos:pos + n]
        pos += n
        if typ == 4:
            b, c = _clean_vorbis_comments(b)
            changed = changed or c
        elif typ == 6:
            b, c = _clean_flac_picture(b)
            changed = changed or c
        elif typ == 2 or typ > 6:
            raise UnsupportedError("unknown_functional_flac_block")
        blocks.append((h[0], b))
        if h[0] & 0x80:
            break
        if index == 4095:
            raise UnsupportedError("too_many_flac_blocks")
    out = bytearray(b"fLaC")
    for i, (first, b) in enumerate(blocks):
        flag = (first & 0x80) | (0x80 if i == len(blocks) - 1 else 0)
        if i == len(blocks) - 1:
            flag = (first | 0x80)
        out.append(flag & 0x7F | (0x80 if i == len(blocks) - 1 else 0))
        out += len(b).to_bytes(3, "big") + b
    out += data[pos:]
    return bytes(out), changed


def clean_wav(data: bytes) -> tuple[bytes, bool]:
    size = len(data)
    if size < 12 or data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        raise MalformedError("not_wav")
    if int.from_bytes(data[4:8], "little") + 8 != size:
        raise MalformedError("bad_wav_size")
    chunks = []
    total = 4
    has_format = has_data = False
    pos = 12
    while pos < size:
        if pos + 8 > size:
            raise MalformedError("truncated_wav_chunk")
        tag = data[pos:pos + 4]
        n = int.from_bytes(data[pos + 4:pos + 8], "little")
        if n > size - pos - 8 or n + (n & 1) > size - pos - 8:
            raise MalformedError("truncated_wav_chunk")
        if tag == b"fmt ":
            if has_format or n not in (16, 18):
                raise UnsupportedError("unsupported_wav_format")
            fmt = data[pos + 8:pos + 8 + n]
            code = int.from_bytes(fmt[:2], "little")
            if code not in (1, 3) or (n == 18 and int.from_bytes(fmt[16:18], "little") != 0):
                raise UnsupportedError("unsupported_wav_codec")
            has_format = True
        elif tag == b"data":
            has_data = True
        keep = False
        if tag in (b"fmt ", b"data", b"fact", b"cue ", b"smpl", b"inst", b"plst"):
            keep = True
        elif tag == b"LIST":
            if n < 4:
                raise UnsupportedError("bad_wav_list")
            list_type = data[pos + 8:pos + 12]
            if list_type == b"INFO":
                keep = False
            elif list_type == b"adtl":
                keep = True
            else:
                raise UnsupportedError("unknown_wav_list")
        elif tag in (b"XMP ", b"JUNK", b"PAD "):
            keep = False
        else:
            raise UnsupportedError("unknown_wav_chunk")
        if keep:
            chunks.append((pos, n))
            total += 8 + n + (n & 1)
        pos += 8 + n + (n & 1)
    if not has_format or not has_data:
        raise MalformedError("wav_missing_fmt_or_data")
    out = bytearray(data[:12])
    out[4:8] = total.to_bytes(4, "little")
    for p, n in chunks:
        out += data[p:p + 8 + n]
        if n & 1:
            out.append(0)
    return bytes(out), True
