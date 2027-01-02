"""Structure-aware TIFF metadata cleanup (classic TIFF only).

Removes the GPS IFD, EXIF timezone tags and regional XMP fields in place,
without re-encoding pixels or changing page/IFD offsets.
"""
from __future__ import annotations

from .transfer_rules import UnsupportedError, scrub_regional_xml


def _fit(original: bytes, clean: bytes) -> bytes:
    if len(clean) > len(original):
        raise UnsupportedError("xmp_grew_beyond_tiff_tag")
    return clean + b" " * (len(original) - len(clean))


class _Tiff:
    def __init__(self, data: bytes):
        self.data = data
        self.size = len(data)
        self.order = "little" if data[:2] == b"II" else "big"
        self.seen = set()
        self.kept = []          # entries to keep (12-byte slices)
        self.values = {}
        self.patches = []
        self.wipes = []
        self.protected = []

    def u16(self, b: bytes) -> int:
        return int.from_bytes(b[:2], self.order)

    def u32(self, b: bytes) -> int:
        return int.from_bytes(b[:4], self.order)

    def read(self, off: int, n: int) -> bytes:
        if off < 0 or n < 0 or n > (8 << 20) or off > self.size - n:
            raise UnsupportedError("tiff_out_of_bounds")
        return self.data[off:off + n]

    def erase(self, off: int, n: int) -> None:
        self.read(off, n)
        self.wipes.append((off, off + n))
        self.patches.append((off, b"\x00" * n))

    def entry_data(self, e: bytes, entry_off: int):
        typ = self.u16(e[2:4])
        sizes = [0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8, 4]
        if typ <= 0 or typ >= len(sizes):
            raise UnsupportedError("tiff_bad_entry_type")
        n = self.u32(e[4:8]) * sizes[typ]
        if n <= 4:
            return e[8:8 + n], entry_off + 8
        return self.read(self.u32(e[8:12]), n), self.u32(e[8:12])

    def integers(self, e: bytes, data: bytes):
        typ = self.u16(e[2:4])
        out = []
        if typ == 3:
            out = [self.u16(data[i:i + 2]) for i in range(0, len(data), 2)]
        elif typ in (4, 13):
            out = [self.u32(data[i:i + 4]) for i in range(0, len(data), 4)]
        else:
            raise UnsupportedError("tiff_integer_type")
        return out

    def ifd(self, off: int, gps: bool, depth: int) -> None:
        if off == 0:
            return
        if depth > 32 or len(self.seen) > 4096 or off in self.seen:
            raise UnsupportedError("tiff_ifd_loop")
        self.seen.add(off)
        count = self.u16(self.read(off, 2))
        dir_data = self.read(off, 2 + 12 * count + 4)
        nxt = self.u32(dir_data[len(dir_data) - 4:])
        kept = []
        values = {}
        for i in range(count):
            e = dir_data[2 + i * 12:2 + (i + 1) * 12]
            entry_off = off + 2 + i * 12
            tag = self.u16(e[:2])
            data, data_off = self.entry_data(e, entry_off)
            if not gps and tag in (34735, 34736, 34737):
                raise UnsupportedError("geotiff_not_supported")
            drop = gps or tag == 0x8825 or 0x9010 <= tag <= 0x9012 or tag == 0x882A
            if tag == 0x8825 and not gps:
                for p in self.integers(e, data):
                    self.ifd(p, True, depth + 1)
            if not drop and tag in (0x8769, 0xA005, 330):
                for p in self.integers(e, data):
                    self.ifd(p, False, depth + 1)
            if drop:
                if len(data) > 4:
                    self.erase(data_off, len(data))
                continue
            if tag == 700:
                try:
                    clean, changed = scrub_regional_xml(data)
                except Exception as exc:
                    raise UnsupportedError("tiff_xmp_failed") from exc
                if changed:
                    self.patches.append((data_off, _fit(data, clean)))
                    self.wipes.append((data_off, data_off + len(data)))
                elif len(data) > 4:
                    self.protected.append((data_off, data_off + len(data)))
            elif len(data) > 4:
                self.protected.append((data_off, data_off + len(data)))
            if tag in (273, 279, 324, 325, 513, 514):
                values[tag] = self.integers(e, data)
            kept.append(e)
        if gps:
            self.erase(off, len(dir_data))
        else:
            self.protected.append((off, off + len(dir_data)))
            kept_bytes = b"".join(kept)
            if len(kept_bytes) != 12 * count:
                out = bytearray(len(dir_data))
                out[0:2] = (len(kept_bytes) // 12).to_bytes(2, self.order)
                out[2:2 + len(kept_bytes)] = kept_bytes
                p = 2 + len(kept_bytes)
                out[p:p + 4] = nxt.to_bytes(4, self.order)
                self.patches.append((off, bytes(out)))
            for pair in ((273, 279), (324, 325), (513, 514)):
                offsets, counts = values.get(pair[0], []), values.get(pair[1], [])
                if len(offsets) != len(counts):
                    raise UnsupportedError("tiff_strip_counts")
                for p, c in zip(offsets, counts):
                    if p < 0 or c < 0 or p > self.size - c:
                        raise UnsupportedError("tiff_strip_bounds")
                    self.protected.append((p, p + c))
        self.ifd(nxt, gps, depth + 1)


def clean_tiff(data: bytes) -> tuple[bytes, bool]:
    if len(data) < 8 or data[:2] not in (b"II", b"MM"):
        raise UnsupportedError("not_classic_tiff")
    t = _Tiff(data)
    if t.u16(data[2:4]) != 42:
        raise UnsupportedError("bigtiff_not_supported")
    t.protected.append((0, 8))
    first = t.u32(data[4:8])
    if first == 0:
        raise UnsupportedError("tiff_no_ifd")
    t.ifd(first, False, 0)
    for w in t.wipes:
        for k in t.protected:
            if w[0] < k[1] and k[0] < w[1]:
                raise UnsupportedError("tiff_wipe_overlaps_protected")
    patches = sorted(t.patches, key=lambda p: p[0])
    out = bytearray(data)
    pos = 0
    for off, val in patches:
        if off < pos:
            raise UnsupportedError("tiff_patch_overlap")
        out[off:off + len(val)] = val
        pos = off + len(val)
    return bytes(out), len(patches) > 0
