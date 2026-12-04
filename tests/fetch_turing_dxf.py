"""Fetch the pinned MIT Turing Pi 2 enclosure back plate for verification only."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/michaelriedl/Turing-Pi-2-Case/"
       "aad5b58a2f69bca1fe3eee488f90a176fc2fba66/dxf/Back%20Plate.dxf")
SHA256 = "e84173ff915c9d196993c14aa592fa80c3d0c13ebdb62e7bd36bd11bea722542"
SIZE = 81319

if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(SIZE + 1)
    if len(original) != SIZE or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("Turing Pi 2 plate does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
