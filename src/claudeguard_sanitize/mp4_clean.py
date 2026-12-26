import struct
from pathlib import Path

def boxes(data: bytes, start: int, end: int):
    pos = start
    while pos + 8 <= end:
        size = struct.unpack(">I", data[pos:pos + 4])[0]
        typ = data[pos + 4:pos + 8]
        header = 8
        if size == 1:
            if pos + 16 > end:
                raise ValueError("truncated_box64")
            size = struct.unpack(">Q", data[pos + 8:pos + 16])[0]
            header = 16
        elif size == 0:
            size = end - pos
        if size < header or pos + size > end:
            raise ValueError("invalid_mp4_box_size")
        yield typ, pos, header, size
        pos += size

def patch_times(data: bytes, typ: bytes, pos: int, header: int, size: int) -> bytes:
    chunk = bytearray(data[pos:pos + size])
    if typ in (b"mvhd", b"tkhd", b"mdhd"):
        version = chunk[header]
        if version == 1 and len(chunk) >= header + 20:
            chunk[header + 4:header + 20] = b"\x00" * 16
        elif version == 0 and len(chunk) >= header + 12:
            chunk[header + 4:header + 12] = b"\x00" * 8
    return bytes(chunk)

def rebuild(data: bytes, start: int, end: int, containers, skip) -> bytes:
    out = bytearray()
    for typ, pos, header, size in boxes(data, start, end):
        if typ in skip:
            continue
        if typ in containers:
            payload = rebuild(data, pos + header, pos + size, containers, skip)
            out += struct.pack(">I", 8 + len(payload)) + typ + payload
        else:
            out += patch_times(data, typ, pos, header, size)
    return bytes(out)

def clean_mp4(src: Path, tmp: Path) -> str:
    data = src.read_bytes()
    top = list(boxes(data, 0, len(data)))
    if not top or top[0][0] not in (b"ftyp", b"styp", b"moov", b"mdat"):
        raise ValueError("not_isobmff")
    containers = {b"moov", b"trak", b"mdia"}
    skip = {b"udta", b"meta", b"uuid", b"XMP_", b"xml "}
    out = bytearray()
    for typ, pos, header, size in top:
        if typ in skip or typ in (b"free", b"skip"):
            continue
        if typ == b"moov":
            payload = rebuild(data, pos + header, pos + size, containers, skip)
            out += struct.pack(">I", 8 + len(payload)) + typ + payload
        else:
            out += data[pos:pos + size]
    tmp.write_bytes(out)
    out_types = [b[0] for b in boxes(bytes(out), 0, len(out))]
    if out_types[0] != top[0][0] or (b"moov" in [t[0] for t in top] and b"moov" not in out_types):
        raise ValueError("mp4_structure_validation_failed")
    return "removed moov/udta/meta/uuid/XMP boxes; zeroed mvhd/tkhd/mdhd creation+modification timestamps; mdat payload untouched (experimental)"
