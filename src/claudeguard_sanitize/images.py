"""Byte-level metadata scrubbing for JPEG/PNG/GIF/WebP.

The image bitstream is copied, not re-encoded: pixels, colour profiles,
animation frames and loop settings stay as they were.
"""
from __future__ import annotations

from .transfer_rules import PNG_SIGNATURE, UnsupportedError, MalformedError


def _u16be(b: bytes) -> int:
    return int.from_bytes(b, "big")


def jpeg_metadata_marker(marker: int) -> bool:
    return marker == 0xFE or (0xE1 <= marker <= 0xEF and marker not in (0xE2, 0xEE))


def exif_orientation(data: bytes) -> int:
    if len(data) < 8:
        return 0
    order = "little" if data[:2] == b"II" else ("big" if data[:2] == b"MM" else None)
    if order is None or int.from_bytes(data[2:4], order) != 42:
        return 0
    offset = int.from_bytes(data[4:8], order)
    if offset + 2 > len(data):
        return 0
    count = int.from_bytes(data[offset:offset + 2], order)
    if offset + 2 + count * 12 + 4 > len(data):
        return 0
    for i in range(count):
        e = data[offset + 2 + i * 12: offset + 2 + (i + 1) * 12]
        if int.from_bytes(e[:2], order) == 0x112 and int.from_bytes(e[2:4], order) == 3 and int.from_bytes(e[4:8], order) == 1:
            v = int.from_bytes(e[8:10], order)
            if 1 <= v <= 8:
                return v
    return 0


def orientation_exif(v: int) -> bytes:
    data = bytearray(b"II*\x00\x08\x00\x00\x00\x01\x00\x12\x01\x03\x00\x01\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00")
    data[18:20] = v.to_bytes(2, "little")
    return bytes(data)


def _copy_jpeg_scan(data: bytes, i: int, out: bytearray) -> tuple[int, int]:
    """Copy entropy data; return (next marker, new index)."""
    n = len(data)
    while True:
        j = data.find(b"\xff", i)
        if j < 0:
            raise MalformedError("truncated_jpeg_scan")
        out += data[i:j]
        i = j
        while i < n and data[i] == 0xFF:
            i += 1
        if i >= n:
            raise MalformedError("truncated_jpeg_scan")
        marker = data[i]
        i += 1
        if marker == 0 or 0xD0 <= marker <= 0xD7:
            out += b"\xff" + bytes([marker])
            continue
        return marker, i


def clean_jpeg(data: bytes) -> tuple[bytes, bool]:
    if len(data) < 2 or data[:2] != b"\xff\xd8":
        raise MalformedError("not_jpeg")
    out = bytearray(b"\xff\xd8")
    i, n = 2, len(data)
    pending = None
    while True:
        if pending is None:
            if i >= n or data[i] != 0xFF:
                raise MalformedError("jpeg_bad_marker")
            while i < n and data[i] == 0xFF:
                i += 1
            if i >= n:
                raise MalformedError("jpeg_truncated_marker")
            marker = data[i]
            i += 1
        else:
            marker, pending = pending, None
        if marker == 0x00:
            raise MalformedError("jpeg_zero_marker")
        if marker == 0xD9:
            out += b"\xff\xd9"
            return bytes(out), True
        if marker == 0xD8:
            raise MalformedError("jpeg_nested_soi")
        if marker == 0x01 or 0xD0 <= marker <= 0xD7:
            out += bytes([0xFF, marker])
            continue
        if i + 2 > n:
            raise MalformedError("jpeg_truncated_length")
        length = int.from_bytes(data[i:i + 2], "big")
        i += 2
        if length < 2:
            raise MalformedError("jpeg_bad_length")
        payload = data[i:i + length - 2]
        if len(payload) != length - 2:
            raise MalformedError("jpeg_truncated_payload")
        i += length - 2
        if jpeg_metadata_marker(marker):
            if marker == 0xE1 and payload.startswith(b"Exif\x00\x00"):
                v = exif_orientation(payload[6:])
                if v:
                    seg = b"Exif\x00\x00" + orientation_exif(v)
                    out += b"\xff\xe1" + (len(seg) + 2).to_bytes(2, "big") + seg
            continue
        if (marker == 0xE0 and not payload.startswith(b"JFIF\x00")) or \
                (marker == 0xE2 and not payload.startswith(b"ICC_PROFILE\x00")) or \
                (marker == 0xEE and not payload.startswith(b"Adobe")):
            continue
        out += bytes([0xFF, marker]) + (length).to_bytes(2, "big") + payload
        if marker == 0xDA:
            pending, i = _copy_jpeg_scan(data, i, out)


def clean_png(data: bytes) -> tuple[bytes, bool]:
    if data[:8] != PNG_SIGNATURE:
        raise MalformedError("not_png")
    out = bytearray(PNG_SIGNATURE)
    i, n = 8, len(data)
    keep = {b"IHDR", b"PLTE", b"IDAT", b"IEND", b"cHRM", b"gAMA", b"iCCP", b"sRGB",
            b"pHYs", b"sBIT", b"bKGD", b"tRNS", b"hIST", b"acTL", b"fcTL", b"fdAT",
            b"cICP", b"mDCV", b"cLLI"}
    while True:
        if i + 8 > n:
            raise MalformedError("truncated_png")
        length = int.from_bytes(data[i:i + 4], "big")
        ctype = data[i + 4:i + 8]
        if (ctype == b"IEND" and length != 0) or (ctype == b"IHDR" and length != 13):
            raise MalformedError("bad_png_header")
        if length > (2 << 30):
            raise MalformedError("png_chunk_too_large")
        end = i + 12 + length
        if end > n:
            raise MalformedError("truncated_png")
        if ctype not in keep:
            i = end
            if ctype == b"IEND":
                return bytes(out), True
            continue
        out += data[i:end]
        i = end
        if ctype == b"IEND":
            return bytes(out), True


def _copy_gif_subblocks(data: bytes, i: int, out: bytearray | None) -> int:
    n = len(data)
    while True:
        if i >= n:
            raise MalformedError("truncated_gif_subblock")
        size = data[i]
        i += 1
        if size == 0:
            if out is not None:
                out.append(0)
            return i
        if i + size > n:
            raise MalformedError("truncated_gif_subblock")
        if out is not None:
            out.append(size)
            out += data[i:i + size]
        i += size


def clean_gif(data: bytes) -> tuple[bytes, bool]:
    if data[:6] not in (b"GIF87a", b"GIF89a"):
        raise MalformedError("not_gif")
    out = bytearray(data[:6])
    i, n = 6, len(data)
    if i + 7 > n:
        raise MalformedError("truncated_gif")
    screen = data[i:i + 7]
    out += screen
    i += 7
    if screen[4] & 0x80:
        size = 3 << ((screen[4] & 7) + 1)
        if i + size > n:
            raise MalformedError("truncated_gif_table")
        out += data[i:i + size]
        i += size
    while True:
        if i >= n:
            raise MalformedError("truncated_gif")
        intro = data[i]
        i += 1
        if intro == 0x3B:
            out.append(0x3B)
            return bytes(out), True
        if intro == 0x2C:
            if i + 9 > n:
                raise MalformedError("truncated_gif_descriptor")
            desc = data[i:i + 9]
            out.append(0x2C)
            out += desc
            i += 9
            if desc[8] & 0x80:
                size = 3 << ((desc[8] & 7) + 1)
                if i + size > n:
                    raise MalformedError("truncated_gif_table")
                out += data[i:i + size]
                i += size
            if i >= n:
                raise MalformedError("truncated_gif")
            out.append(data[i])
            i += 1
            i = _copy_gif_subblocks(data, i, out)
        elif intro == 0x21:
            if i >= n:
                raise MalformedError("truncated_gif_extension")
            label = data[i]
            i += 1
            if label == 0xFE:
                i = _copy_gif_subblocks(data, i, None)
            elif label == 0xFF:
                if i >= n:
                    raise MalformedError("truncated_gif_appext")
                block_size = data[i]
                i += 1
                if block_size != 11 or i + 11 > n:
                    raise MalformedError("bad_gif_appext")
                ident = data[i:i + 11]
                i += 11
                if ident not in (b"NETSCAPE2.0", b"ANIMEXTS1.0"):
                    i = _copy_gif_subblocks(data, i, None)
                    continue
                if i + 5 > n:
                    raise MalformedError("truncated_gif_loop")
                loop = data[i:i + 5]
                i += 5
                if loop[0] != 3 or loop[1] != 1 or loop[4] != 0:
                    raise MalformedError("bad_gif_loop")
                out += b"\x21\xff\x0b" + ident + loop
            elif label not in (0xF9, 0x01):
                i = _copy_gif_subblocks(data, i, None)
            else:
                out += bytes([0x21, label])
                i = _copy_gif_subblocks(data, i, out)
        else:
            raise MalformedError("bad_gif_block")


def clean_webp(data: bytes) -> tuple[bytes, bool]:
    if len(data) < 12 or data[:4] != b"RIFF" or data[8:12] != b"WEBP":
        raise MalformedError("not_webp")
    riff_size = int.from_bytes(data[4:8], "little")
    end = 8 + riff_size
    if end != len(data) or riff_size < 4:
        raise MalformedError("bad_webp_size")
    keep = {b"VP8X", b"VP8 ", b"VP8L", b"ALPH", b"ANIM", b"ANMF", b"ICCP"}
    pos, removed, changed = 12, 0, False
    chunks = []
    while pos < end:
        if pos + 8 > end:
            raise MalformedError("truncated_webp")
        typ = data[pos:pos + 4]
        length = int.from_bytes(data[pos + 4:pos + 8], "little")
        pad = length & 1
        total = 8 + length + pad
        if pos + total > end:
            raise MalformedError("truncated_webp_chunk")
        if typ not in keep:
            removed += total
            changed = True
            pos += total
            continue
        chunks.append((typ, pos, length, pad))
        pos += total
    if not changed:
        return data, False
    out = bytearray(b"RIFF" + (riff_size - removed).to_bytes(4, "little") + b"WEBP")
    for typ, p, length, pad in chunks:
        out += typ + data[p + 4:p + 8]
        payload = data[p + 8:p + 8 + length]
        if typ == b"VP8X" and length == 10:
            payload = bytearray(payload)
            payload[0] &= ~0x0C
            payload = bytes(payload)
        out += payload
        if pad:
            out += data[p + 8 + length:p + 8 + length + 1]
    return bytes(out), True
