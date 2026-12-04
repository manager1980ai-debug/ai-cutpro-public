"""Fetch the upstream DXF byte-for-byte; never include it in release artifacts."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/LattePandaTeam/LattePanda-3D-Models/"
       "c93874329a17156a4c1616c4c20d4cc66350439c/stand.dxf")
SHA256 = "fd5be4252689db2af6fb8b34a0626426630f46ece09aece11ed3f6e71120cf12"

if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(100_001)
    if len(original) != 99_244 or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("LattePanda stand.dxf does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
