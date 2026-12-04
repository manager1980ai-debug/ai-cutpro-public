"""Fetch the pinned plate-z diagnostic example (GPL-3.0); never vendor it."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/minilogique/plate-z/"
       "75221da43333062acf844cedb5279af57833e4c4/DXF/2x%20front%20carrier.dxf")
SHA256 = "043ab23742c452577ea62254e3f8d1457716ad4171b7d7e154752022a147a8fe"


if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(64 * 1024 + 1)
    if len(original) > 64 * 1024 or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("plate-z front carrier does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
