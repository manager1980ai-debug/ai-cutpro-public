"""Fetch the pinned M5Stack BaseX DB9 drawing (MIT, copyright 2021 M5Stack)."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/m5stack/M5_Hardware/99e69e112c7a01adad03a2b63edadb4ef439b10d/"
       "Products/K037_BaseX/Structures/BaseX_DB9_01.dxf")
SHA256 = "a060de7fcae050a20add211bd4e5d863afaceb8badb7782d8e3d61ee3b248d7d"
SIZE = 17591

if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(SIZE + 1)
    if len(original) != SIZE or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("M5Stack BaseX drawing does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
