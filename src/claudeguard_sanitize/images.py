from pathlib import Path
from PIL import Image, ImageOps
from .common import IMAGE_FORMATS

def clean_image(src: Path, tmp: Path) -> str:
    fmt = IMAGE_FORMATS[src.suffix.lower()]
    with Image.open(src) as im:
        if getattr(im, "is_animated", False):
            raise ValueError("animated_image_quarantined")
        fixed = ImageOps.exif_transpose(im)
        clean = Image.new(fixed.mode, fixed.size)
        clean.paste(fixed)
        kw = {}
        if fmt == "JPEG":
            kw = {"quality": 95, "optimize": True}
        elif fmt == "PNG":
            kw = {"optimize": True}
        elif fmt == "WEBP":
            kw = {"quality": 95, "method": 4}
        elif fmt == "TIFF":
            kw = {"compression": "tiff_adobe_deflate"}
        clean.save(tmp, format=fmt, **kw)
        clean.close()
    with Image.open(tmp) as check:
        check.verify()
    with Image.open(tmp) as check:
        for key in check.info:
            low = key.lower()
            if low in ("exif", "xmp", "icc_profile", "comment", "photoshop") or "exif" in low:
                raise ValueError("metadata_survived_image_reencode:" + key)
    return "pixels re-encoded without EXIF/GPS/XMP/ICC/comments; EXIF orientation applied"
