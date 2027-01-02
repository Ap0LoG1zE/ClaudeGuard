"""Dispatch metadata scrubbing by detected content format.

Unknown ordinary files pass through unchanged. Media formats that cannot be
cleaned safely are refused unless the user explicitly allows pass-through.
"""
from __future__ import annotations

from .transfer_rules import (
    detect_format, UnsupportedError, MalformedError,
)


def sanitize_bytes(name: str, data: bytes, allow_unclean: bool = False) -> tuple[bytes, bool, bool]:
    """Return (bytes, changed, unclean). Raises on unsupported/malformed."""
    kind = detect_format(name, data[:1024])
    if kind == "unknown":
        return data, False, False
    if kind == "blocked":
        if allow_unclean:
            return data, False, True
        raise UnsupportedError("unsupported_media_format")
    try:
        if kind in ("jpeg", "png", "gif", "webp"):
            from . import images
            fn = {"jpeg": images.clean_jpeg, "png": images.clean_png,
                  "gif": images.clean_gif, "webp": images.clean_webp}[kind]
            out, changed = fn(data)
            return out, changed, False
        if kind in ("ooxml", "odf"):
            from .ooxml_clean import clean_ooxml
            return clean_ooxml(data, kind, allow_unclean)
        if kind == "pdf":
            from .pdf_clean import clean_pdf
            out, changed = clean_pdf(data)
            return out, changed, False
        if kind == "mp3":
            from .audio_clean import clean_mp3
            out, changed = clean_mp3(data)
            return out, changed, False
        if kind == "flac":
            from .audio_clean import clean_flac
            out, changed = clean_flac(data)
            return out, changed, False
        if kind == "wav":
            from .audio_clean import clean_wav
            out, changed = clean_wav(data)
            return out, changed, False
        if kind == "bmff":
            from .mp4_clean import clean_bmff
            out, changed = clean_bmff(data)
            return out, changed, False
        if kind == "tiff":
            from .tiff_clean import clean_tiff
            out, changed = clean_tiff(data)
            return out, changed, False
        raise UnsupportedError("unsupported_format")
    except (UnsupportedError, MalformedError):
        if allow_unclean:
            return data, False, True
        raise
