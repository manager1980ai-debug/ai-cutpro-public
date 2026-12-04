"""Fetch the pinned MIT Ribbon Synth enclosure drawing for verification only."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/ideocentric/ribbon-synth/"
       "324c9899d95e610cddfdddb6cba7b5e17f7334fd/hardware/enclosure/%23internal-drill-holes.dxf")
SHA256 = "c143b6bf136a8f06c6591e1f76a33e2b69d144d3072cc8299089861a3af6fabb"
SIZE = 19679

if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(SIZE + 1)
    if len(original) != SIZE or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("Ribbon Synth drawing does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
