import struct
from pathlib import Path

def strip_id3v2(data: bytes) -> bytes:
    while len(data) >= 10 and data[:3] == b"ID3":
        flags = data[5]
        size = ((data[6] & 0x7F) << 21) | ((data[7] & 0x7F) << 14) | ((data[8] & 0x7F) << 7) | (data[9] & 0x7F)
        total = 10 + size + (10 if flags & 0x10 else 0)
        if total <= 10 or total > len(data):
            raise ValueError("invalid_id3v2_size")
        data = data[total:]
    return data

def clean_mp3(src: Path, tmp: Path) -> str:
    data = strip_id3v2(src.read_bytes())
    if len(data) >= 128 and data[-128:-125] == b"TAG":
        data = data[:-128]
    if len(data) >= 32 and data[-32:-24] == b"APETAGEX":
        size = struct.unpack("<I", data[-20:-16])[0]
        flags = struct.unpack("<I", data[-12:-8])[0]
        total = size + 32 + (32 if flags & 0x80000000 else 0)
        if 32 <= total <= len(data):
            data = data[:-total]
    if len(data) < 32:
        raise ValueError("invalid_mp3_after_tag_strip")
    tmp.write_bytes(data)
    return "removed ID3v2/ID3v1/APEv2 tags; MPEG frames copied bit-exact"

def clean_flac(src: Path, tmp: Path) -> str:
    data = strip_id3v2(src.read_bytes())
    if data[:4] != b"fLaC":
        raise ValueError("not_flac")
    pos, info, blocks = 4, None, 0
    while True:
        if pos + 4 > len(data):
            raise ValueError("truncated_flac_metadata")
        hdr = data[pos]
        last, kind = bool(hdr & 0x80), hdr & 0x7F
        length = int.from_bytes(data[pos + 1:pos + 4], "big")
        if pos + 4 + length > len(data):
            raise ValueError("truncated_flac_block")
        payload = data[pos + 4:pos + 4 + length]
        if kind == 0 and info is None:
            info = payload
        blocks += 1
        pos += 4 + length
        if last:
            break
    if info is None or len(info) != 34:
        raise ValueError("flac_streaminfo_missing")
    out = bytearray(b"fLaC")
    out.append(0x80)
    out += len(info).to_bytes(3, "big")
    out += info + data[pos:]
    tmp.write_bytes(out)
    return "kept only STREAMINFO; dropped %d tag/picture/cuesheet/application blocks; FLAC frames bit-exact" % (blocks - 1)

def clean_wav(src: Path, tmp: Path) -> str:
    data = src.read_bytes()
    if len(data) < 12 or data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        raise ValueError("not_riff_wav")
    pos, keep, dropped = 12, {b"fmt ", b"data", b"fact"}, []
    chunks = []
    while pos + 8 <= len(data):
        cid = data[pos:pos + 4]
        size = struct.unpack("<I", data[pos + 4:pos + 8])[0]
        payload = data[pos + 8:pos + 8 + size]
        if len(payload) != size:
            raise ValueError("truncated_wav_chunk")
        if cid in keep:
            chunks.append((cid, payload))
        else:
            dropped.append(cid.decode("latin1", "replace"))
        pos += 8 + size + (size & 1)
    if not any(c == b"fmt " for c, _ in chunks) or not any(c == b"data" for c, _ in chunks):
        raise ValueError("wav_fmt_or_data_missing")
    body = bytearray()
    for cid, payload in chunks:
        body += cid + struct.pack("<I", len(payload)) + payload
        if len(payload) & 1:
            body += b"\x00"
    out = b"RIFF" + struct.pack("<I", 4 + len(body)) + b"WAVE" + bytes(body)
    tmp.write_bytes(out)
    return "kept fmt/data/fact; dropped RIFF metadata chunks: " + (", ".join(sorted(set(dropped))) or "none")
