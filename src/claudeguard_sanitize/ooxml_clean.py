"""OOXML/ODF document-property cleanup that leaves document content intact.

Only the property documents are emptied. Styles, body text, tables, embedded
fonts and document language/settings are not rewritten.
"""
from __future__ import annotations

import io
import zipfile
import xml.etree.ElementTree as ET

from .transfer_rules import MalformedError, UnsupportedError, detect_format

CORE_NS = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties"
OFFICE_NS = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"
CUSTOM_NS = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties"
ODF_NS = "urn:oasis:names:tc:opendocument:xmlns:office:1.0"


def _local(qname: str) -> str:
    return qname.rsplit("}", 1)[-1] if "}" in qname else qname


def clear_xml_root(data: bytes, local_name: str) -> bytes:
    try:
        root = ET.fromstring(data)
    except Exception as exc:
        raise MalformedError("bad_property_xml") from exc
    if _local(root.tag) != local_name:
        raise MalformedError("unexpected_property_root")
    if local_name == "coreProperties":
        return ('<cp:coreProperties xmlns:cp="' + CORE_NS + '"/>').encode("utf-8")
    if local_name == "Properties":
        xmlns = CUSTOM_NS if root.tag.startswith("{" + CUSTOM_NS + "}") else OFFICE_NS
        return ('<Properties xmlns="' + xmlns + '"/>').encode("utf-8")
    if local_name == "document-meta":
        return ('<office:document-meta xmlns:office="' + ODF_NS +
                '"><office:meta/></office:document-meta>').encode("utf-8")
    raise MalformedError("unknown_property_root")


def clean_ooxml(data: bytes, kind: str, allow_unclean: bool) -> tuple[bytes, bool, bool]:
    """Return (bytes, changed, unclean). kind is 'ooxml' or 'odf'."""
    try:
        zin = zipfile.ZipFile(io.BytesIO(data))
    except Exception as exc:
        raise MalformedError("not_zip") from exc
    infos = zin.infolist()
    if len(infos) > 4096:
        raise UnsupportedError("too_many_zip_entries")
    total = 0
    unclean = False
    out = io.BytesIO()
    try:
        with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as zout:
            for info in infos:
                if info.file_size > (64 << 20):
                    raise UnsupportedError("zip_entry_too_large")
                if total > (256 << 20) - info.file_size:
                    raise UnsupportedError("zip_total_too_large")
                total += info.file_size
                try:
                    content = zin.read(info)
                except Exception as exc:
                    raise MalformedError("bad_zip_entry") from exc
                name = info.filename
                if kind == "ooxml" and name in ("docProps/core.xml", "docProps/app.xml", "docProps/custom.xml"):
                    local = "coreProperties" if name.endswith("core.xml") else "Properties"
                    content = clear_xml_root(content, local)
                elif kind == "odf" and name == "meta.xml":
                    content = clear_xml_root(content, "document-meta")

                nested = detect_format(name, content[:1024])
                if nested in ("ooxml", "odf"):
                    if not allow_unclean:
                        raise UnsupportedError("nested_document_container")
                    unclean = True
                    nested = "unknown"
                if nested != "unknown":
                    from .formats import sanitize_bytes
                    try:
                        content, changed, nested_unclean = sanitize_bytes(name, content, allow_unclean)
                        unclean = unclean or nested_unclean
                    except (UnsupportedError, MalformedError):
                        raise
                zi = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
                zi.compress_type = zipfile.ZIP_DEFLATED
                zi.external_attr = info.external_attr
                zi.comment = b""
                zout.writestr(zi, content)
    finally:
        zin.close()
    return out.getvalue(), True, unclean
