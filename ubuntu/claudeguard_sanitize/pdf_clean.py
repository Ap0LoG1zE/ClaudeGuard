"""PDF metadata cleanup limited to recognised regional/date fields.

Keeps page content, fonts, encodings and Catalog /Lang. Encrypted or signed
PDFs are not rewritten (explicit original-file consent is required instead).
"""
from __future__ import annotations

import io
import re

from pypdf import PdfReader, PdfWriter

from .transfer_rules import (
    MalformedError, UnsupportedError, regional_date, regional_key,
    REGION_LANGUAGE_RE, scrub_regional_xml,
)

_SIGNED_RE = re.compile(rb"/ByteRange\s*\[|/Type\s*/Sig\b")


def clean_pdf(data: bytes) -> tuple[bytes, bool]:
    if len(data) > (256 << 20):
        raise UnsupportedError("pdf_too_large")
    if _SIGNED_RE.search(data):
        raise UnsupportedError("signed_or_encrypted_pdf")
    try:
        reader = PdfReader(io.BytesIO(data), strict=False)
    except Exception as exc:
        raise MalformedError("bad_pdf") from exc
    if reader.is_encrypted:
        raise UnsupportedError("signed_or_encrypted_pdf")
    try:
        writer = PdfWriter(clone_from=reader)
    except Exception as exc:
        raise UnsupportedError("pdf_clone_failed") from exc
    changed = False

    try:
        xmp = writer.xmp_metadata
    except Exception:
        xmp = None
    if xmp is not None:
        try:
            stream = xmp.stream
            raw = stream.get_data()
            clean, was_changed = scrub_regional_xml(raw)
            if was_changed:
                stream.set_data(clean)
                changed = True
        except UnsupportedError:
            raise
        except Exception as exc:
            raise UnsupportedError("pdf_xmp_rewrite_failed") from exc

    try:
        info = getattr(writer, "_info", None)
    except Exception:
        info = None
    if info is not None:
        for key in list(info.keys()):
            try:
                value = str(info.get(key, ""))
            except Exception:
                value = ""
            plain = str(key).lstrip("/")
            if regional_key(str(key)) or regional_date(str(key), value) or \
                    (plain.lower() == "language" and REGION_LANGUAGE_RE.match(value.strip())):
                try:
                    del info[key]
                    changed = True
                except Exception as exc:
                    raise UnsupportedError("pdf_info_rewrite_failed") from exc
    if not changed:
        return data, False
    try:
        out = io.BytesIO()
        writer.write(out)
    except Exception as exc:
        raise UnsupportedError("pdf_write_failed") from exc
    return out.getvalue(), True
