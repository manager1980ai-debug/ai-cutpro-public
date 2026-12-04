"""Portable archive contract; uses a synthetic PE header and does not launch a program."""
from pathlib import Path
import tempfile
import zipfile

from windows_portable_preview import EXE, GUIDE, MANIFEST, PACKAGE, build, sha, verify

CANDIDATE = "1" * 40


def reject(action):
    try:
        action()
    except (ValueError, zipfile.BadZipFile):
        return
    raise AssertionError("Invalid archive or candidate was accepted")


def main():
    with tempfile.TemporaryDirectory() as work:
        root = Path(work)
        exe = root / EXE
        pe = bytearray(128)
        pe[:2] = b"MZ"
        pe[60:64] = (64).to_bytes(4, "little")
        pe[64:70] = b"PE\0\0\x64\x86"
        pe[88:90] = b"\x0b\x02"
        exe.write_bytes(pe)
        guide = root / GUIDE
        guide.write_text("Первый запуск\n", encoding="utf-8")
        first = build(exe, guide, root / "first", CANDIDATE)
        second = build(exe, guide, root / "second", CANDIDATE)
        assert first.read_bytes() == second.read_bytes()
        dest = root / "Первый запуск тест"
        verify(first, exe, CANDIDATE, dest)
        assert {p.name for p in dest.iterdir()} == {EXE, GUIDE, MANIFEST}
        assert (dest / EXE).read_bytes() == exe.read_bytes()
        reject(lambda: verify(first, exe, "2" * 40))
        exe.write_bytes(pe + b"different")
        reject(lambda: verify(first, exe, CANDIDATE))
        exe.write_bytes(pe)
        changed = root / "changed" / PACKAGE
        changed.parent.mkdir()
        changed.write_bytes(first.read_bytes())
        with zipfile.ZipFile(changed, "a") as z:
            z.writestr("extra.txt", "unexpected")
        changed.with_name(PACKAGE + ".sha256").write_text(
            f"{sha(changed.read_bytes())}  {PACKAGE}\n", encoding="ascii")
        reject(lambda: verify(changed, exe, CANDIDATE))
        first.with_name(PACKAGE + ".sha256").write_text(f"{'0' * 64}  {PACKAGE}\n", encoding="ascii")
        reject(lambda: verify(first, exe, CANDIDATE))
        pe[68:70] = (0x14c).to_bytes(2, "little")
        exe.write_bytes(pe)
        reject(lambda: build(exe, guide, root / "wrong-architecture", CANDIDATE))
    print("Portable preview archive contract PASS: reproducible bytes, exact payload, architecture and fail-closed verification")


if __name__ == "__main__":
    main()
