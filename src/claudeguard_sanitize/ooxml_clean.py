import zipfile
from pathlib import Path
from lxml import etree
from .common import MAX_ZIP_ENTRIES, MAX_ZIP_UNCOMPRESSED

CORE_XML = (
    '<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties"'
    ' xmlns:dc="http://purl.org/dc/elements/1.1/"'
    ' xmlns:dcterms="http://purl.org/dc/terms/"'
    ' xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"/>'
).encode("utf-8")

APP_XML = (
    '<Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties">'
    '<Application>Microsoft Office</Application><DocSecurity>0</DocSecurity>'
    '<ScaleCrop>false</ScaleCrop><LinksUpToDate>false</LinksUpToDate>'
    '<SharedDoc>false</SharedDoc><HyperlinksChanged>false</HyperlinksChanged>'
    '</Properties>'
).encode("utf-8")

DROP = {
    "docProps/custom.xml", "docProps/thumbnail.jpeg", "docProps/thumbnail.jpg",
    "docProps/thumbnail.png", "docProps/thumbnail.wmf", "docProps/thumbnail.emf",
}
ATTRS = {
    "author", "initials", "lastmodifiedby", "lastmodified", "userid",
    "providerid", "email", "company", "manager",
}

def ln(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]

def _parse(data: bytes):
    parser = etree.XMLParser(resolve_entities=False, no_network=True)
    return etree.fromstring(data, parser=parser)

def _dump(root) -> bytes:
    return etree.tostring(root, xml_declaration=True, encoding="UTF-8", standalone=True)

def _clean_rels(root):
    for rel in list(root):
        if ln(rel.tag) != "Relationship":
            continue
        target = (rel.get("Target") or "").lstrip("/")
        if target in DROP:
            root.remove(rel)

def _clean_types(root):
    for node in list(root):
        if ln(node.tag) != "Override":
            continue
        part = (node.get("PartName") or "").lstrip("/")
        if part in DROP:
            root.remove(node)

def _scrub_part(root) -> bool:
    changed = False
    for el in root.iter():
        if not isinstance(el.tag, str):
            continue
        for key in list(el.attrib):
            low = ln(key).lower()
            if low in ATTRS or low.startswith("rsid"):
                del el.attrib[key]
                changed = True
        if ln(el.tag) in ("CustomProperties", "CustomDocumentProperties"):
            el.clear()
            changed = True
    return changed

def clean_ooxml(src: Path, tmp: Path) -> str:
    with zipfile.ZipFile(src) as zin:
        infos = zin.infolist()
        if len(infos) > MAX_ZIP_ENTRIES:
            raise ValueError("ooxml_too_many_entries")
        if sum(i.file_size for i in infos) > MAX_ZIP_UNCOMPRESSED:
            raise ValueError("ooxml_uncompressed_too_large")
        names = {i.filename for i in infos}
        if "[Content_Types].xml" not in names:
            raise ValueError("not_ooxml")
        if any("vbaproject.bin" in n.lower() for n in names):
            raise ValueError("macro_enabled_office_quarantined")
        with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED) as zout:
            for info in infos:
                name = info.filename.replace("\\", "/")
                if name in DROP:
                    continue
                data = zin.read(info)
                if name == "docProps/core.xml":
                    data = CORE_XML
                elif name == "docProps/app.xml":
                    data = APP_XML
                elif name == "_rels/.rels":
                    root = _parse(data)
                    _clean_rels(root)
                    data = _dump(root)
                elif name == "[Content_Types].xml":
                    root = _parse(data)
                    _clean_types(root)
                    data = _dump(root)
                elif name.endswith(".xml") and name.startswith(("word/", "xl/", "ppt/")):
                    root = _parse(data)
                    if _scrub_part(root):
                        data = _dump(root)
                zi = zipfile.ZipInfo(name, date_time=(2000, 1, 1, 0, 0, 0))
                zi.compress_type = zipfile.ZIP_DEFLATED
                zi.external_attr = 0o600 << 16
                zout.writestr(zi, data)
    with zipfile.ZipFile(tmp) as z:
        if z.testzip() is not None:
            raise ValueError("ooxml_crc_error")
        if "docProps/custom.xml" in z.namelist():
            raise ValueError("ooxml_custom_props_survived")
        if b"<dc:creator>" in z.read("docProps/core.xml"):
            raise ValueError("ooxml_core_author_survived")
    return "rebuilt OOXML without core/app identity props, custom props, thumbnails, reviewer author/initials/date attrs or rsid session IDs"
