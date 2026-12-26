from pathlib import Path
from pypdf import PdfReader, PdfWriter

def clean_pdf(src: Path, tmp: Path) -> str:
    reader = PdfReader(str(src), strict=False)
    if reader.is_encrypted:
        try:
            dec = reader.decrypt("")
        except Exception:
            dec = 0
        if not dec:
            raise ValueError("encrypted_pdf_quarantined")
    pages = len(reader.pages)
    writer = PdfWriter()
    for page in reader.pages:
        if "/Annots" in page:
            del page["/Annots"]
        writer.add_page(page)
    writer.add_metadata({"/Creator": "ClaudeGuard Sanitizer", "/Producer": "ClaudeGuard Sanitizer"})
    root = writer._root_object
    for key in ("/Metadata", "/PieceInfo", "/StructTreeRoot", "/MarkInfo", "/Lang"):
        if key in root:
            del root[key]
    with open(tmp, "wb") as fh:
        writer.write(fh)
    check = PdfReader(str(tmp), strict=False)
    if len(check.pages) != pages:
        raise ValueError("pdf_page_count_changed")
    for key, value in (check.metadata or {}).items():
        if key not in ("/Creator", "/Producer") and str(value).strip():
            raise ValueError("pdf_metadata_survived:" + str(key))
    if "/Metadata" in check.trailer["/Root"]:
        raise ValueError("pdf_xmp_survived")
    check.close()
    return "pages rewritten; removed Info title/author/subject/keywords/dates, XMP, annotations and structure metadata"
