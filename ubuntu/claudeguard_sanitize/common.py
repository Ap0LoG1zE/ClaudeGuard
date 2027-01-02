from __future__ import annotations
import os
from pathlib import Path

MAX_INPUT_BYTES = 512 * 1024 * 1024
MAX_ZIP_ENTRIES = 8000
MAX_ZIP_UNCOMPRESSED = 1024 * 1024 * 1024

IMAGE_FORMATS = {
    ".jpg": "JPEG", ".jpeg": "JPEG", ".png": "PNG", ".webp": "WEBP",
    ".tif": "TIFF", ".tiff": "TIFF", ".bmp": "BMP", ".gif": "GIF",
}
TEXT_EXTS = {
    ".txt", ".md", ".markdown", ".rst", ".csv", ".tsv", ".json", ".jsonl", ".ndjson",
    ".py", ".pyi", ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".go", ".rs", ".java",
    ".c", ".h", ".cc", ".cpp", ".hpp", ".cs", ".php", ".rb", ".swift", ".kt", ".kts",
    ".scala", ".sh", ".bash", ".zsh", ".ps1", ".bat", ".cmd", ".sql", ".yaml", ".yml",
    ".toml", ".ini", ".cfg", ".conf", ".xml", ".svg", ".html", ".htm", ".css", ".scss",
    ".less", ".vue", ".svelte", ".tex", ".log", ".env", ".gitignore", ".dockerignore",
}

def unique_dest(directory: Path, name: str) -> Path:
    directory.mkdir(parents=True, exist_ok=True)
    candidate = directory / name
    if not candidate.exists():
        return candidate
    stem, suffix = os.path.splitext(name)
    for i in range(1, 10000):
        c = directory / ("%s-safed-%d%s" % (stem, i, suffix))
        if not c.exists():
            return c
    raise RuntimeError("too many duplicate files")
