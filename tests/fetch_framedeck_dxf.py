"""Fetch the original Framedeck case J2 DXF for tests, not distribution."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/brickbots/framedeck/"
       "2bcefecc659123285309a61942164fce27050417/case/framedeck_case_J2.dxf")
SHA256 = "8e72f681e41135822d6205796ee2198ca961098832675ad400cbaab7cd255eb9"

if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(2869)
    if len(original) != 2868 or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("Framedeck case J2 does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
