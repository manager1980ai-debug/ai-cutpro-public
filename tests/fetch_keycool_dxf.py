"""Fetch the pinned MIT Keycool plate for independent tests, not distribution."""
import hashlib
from pathlib import Path
import sys
import urllib.request

URL = ("https://raw.githubusercontent.com/overlordpro-sys/keycool84keyboard/"
       "c505d7653902419f2b7ee0ff40b025c08966ea5a/production_files/plate.dxf")
SHA256 = "25ee6c2165462a1b09ea46be347079cfadf2dfbbfce75250dc7e2dbccfe06f4d"

if __name__ == "__main__":
    with urllib.request.urlopen(URL, timeout=30) as source:
        original = source.read(95390)
    if len(original) != 95389 or hashlib.sha256(original).hexdigest() != SHA256:
        raise ValueError("Keycool plate does not match the pinned original bytes")
    path = Path(sys.argv[1])
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(original)
