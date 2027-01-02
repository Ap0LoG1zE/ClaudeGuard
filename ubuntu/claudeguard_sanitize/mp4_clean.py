"""Selective metadata cleanup for ISO BMFF (MP4/MOV/M4A).

Only recognised optional metadata boxes/items are turned into `free` boxes in
place. Media samples, tracks, timing and language stay untouched.
"""
from __future__ import annotations

import struct

from .transfer_rules import MalformedError, UnsupportedError, regional_key, regional_date, scrub_regional_xml

_CONTAINERS = {b"moov", b"trak", b"mdia", b"minf", b"stbl", b"edts", b"udta", b"moof", b"traf", b"mfra"}
_FREE = {b"\xa9xyz", b"loci", b"gps ", b"gdat", b"gdir", b"gpri"}
_PROTECTED = {b"pssh", b"sinf", b"cmov", b"sign", b"sigi"}
_XMP_UUID = bytes([0xBE, 0x7A, 0xCF, 0xCB, 0x97, 0xA9, 0x42, 0xE8, 0x9C, 0x71, 0x99, 0x94, 0x91, 0xE3, 0xAF, 0xAC])


def _boxes(data: bytes, start: int, end: int):
    if start < 0 or end < start or end > len(data):
        raise UnsupportedError("bmff_bad_range")
    out = []
    count = 0
    while start < end:
        count += 1
        if count > 65536 or end - start < 8:
            raise UnsupportedError("bmff_box_limit")
        n = int.from_bytes(data[start:start + 4], "big")
        header = 8
        if n == 1:
            if start + 16 > end:
                raise UnsupportedError("bmff_extended_size")
            n = int.from_bytes(data[start + 8:start + 16], "big")
            header = 16
        if n == 0:
            n = end - start
        if n < header or n > end - start:
            raise UnsupportedError("bmff_bad_box_size")
        kind = data[start + 4:start + 8]
        out.append((start, start + header, start + n, kind))
        start += n
    return out


def _fit_xml(original: bytes, clean: bytes) -> bytes:
    if len(clean) > len(original):
        raise UnsupportedError("xmp_grew_beyond_box")
    return clean + b" " * (len(original) - len(clean))


class _State:
    def __init__(self):
        self.changed = False


def _free(buf: bytearray, box) -> None:
    start, payload, end, kind = box
    if end - payload > (8 << 20):
        raise UnsupportedError("bmff_metadata_box_too_large")
    buf[start + 4:start + 8] = b"free"
    buf[payload:end] = b"\x00" * (end - payload)


def _scrub_xmp(buf: bytearray, data: bytes, start: int, end: int, state: _State) -> None:
    v = data[start:end]
    clean, changed = scrub_regional_xml(v)
    if changed:
        buf[start:end] = _fit_xml(v, clean)
        state.changed = True


def _walk(data: bytes, buf: bytearray, start: int, end: int, depth: int, state: _State) -> None:
    if depth > 24:
        raise UnsupportedError("bmff_nesting")
    for box in _boxes(data, start, end):
        bstart, payload, bend, kind = box
        if kind in _CONTAINERS:
            _walk(data, buf, payload, bend, depth + 1, state)
        elif kind == b"meta":
            _meta(data, buf, box, depth + 1, state)
        elif kind in _FREE:
            _free(buf, box)
            state.changed = True
        elif kind == b"XMP_":
            _scrub_xmp(buf, data, payload, bend, state)
        elif kind == b"uuid":
            if payload + 16 > bend or data[payload:payload + 16] != _XMP_UUID:
                raise UnsupportedError("unknown_uuid_box")
            _scrub_xmp(buf, data, payload + 16, bend, state)
        elif kind in _PROTECTED:
            raise UnsupportedError("protected_bmff_structure")
        elif kind == b"hdlr":
            if payload + 12 > bend:
                raise UnsupportedError("bad_hdlr")
            if data[payload + 8:payload + 12] in (b"meta", b"mdta"):
                raise UnsupportedError("timed_metadata_track")


def _meta(data: bytes, buf: bytearray, box, depth: int, state: _State) -> None:
    if depth > 24:
        raise UnsupportedError("bmff_meta_depth")
    start, payload, end, kind = box
    if payload + 4 > end or data[payload] != 0:
        raise UnsupportedError("bmff_meta_flags")
    children = _boxes(data, payload + 4, end)
    keys = {}

    def key_of(i: int) -> bytes:
        return i.to_bytes(4, "big")

    has_info = has_loc = False
    for c in children:
        if c[3] == b"iinf":
            has_info = True
        elif c[3] == b"iloc":
            has_loc = True
        elif c[3] == b"keys":
            kd = data[c[1]:c[2]]
            if len(kd) < 8:
                raise UnsupportedError("bad_keys")
            count = int.from_bytes(kd[4:8], "big")
            pos = 8
            if count > 65536:
                raise UnsupportedError("bad_keys")
            for n in range(1, count + 1):
                if len(kd) - pos < 8:
                    raise UnsupportedError("bad_keys")
                size = int.from_bytes(kd[pos:pos + 4], "big")
                if size < 8 or size > len(kd) - pos:
                    raise UnsupportedError("bad_keys")
                keys[key_of(n)] = kd[pos + 8:pos + size].decode("latin-1")
                pos += size
            if pos != len(kd):
                raise UnsupportedError("bad_keys")
    if has_info or has_loc:
        raise UnsupportedError("heif_meta_layout")
    for c in children:
        if c[3] != b"ilst":
            continue
        for item in _boxes(data, c[1], c[2]):
            ikey = keys.get(item[3], "")
            if item[3] == b"----":
                try:
                    fields = _boxes(data, item[1], item[2])
                except UnsupportedError:
                    fields = []
                for f in fields:
                    if f[3] == b"name":
                        ikey = data[f[1] + 4:f[2]].decode("latin-1")
            drop = regional_key(ikey) or item[3] in (b"\xa9xyz", b"loci")
            if item[3] == b"\xa9day" or "date" in ikey.lower():
                v = data[item[1]:item[2]].decode("latin-1")
                drop = drop or regional_date("date", v)
            if drop:
                _free(buf, item)
                state.changed = True


def clean_bmff(data: bytes) -> tuple[bytes, bool]:
    size = len(data)
    try:
        top = _boxes(data, 0, size)
    except UnsupportedError as exc:
        raise MalformedError(str(exc)) from exc
    buf = bytearray(data)
    state = _State()
    _walk(data, buf, 0, size, 0, state)
    if not state.changed:
        return data, False
    return bytes(buf), True
