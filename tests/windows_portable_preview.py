"""Pack or verify the exact, fixed-file Windows x64 preview, never an installer."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import struct
import zipfile

EXE = "AICutPro.App.exe"
GUIDE = "WINDOWS_PREVIEW_START_RU.md"
MANIFEST = "preview-manifest.json"
PACKAGE = "AI-CutPro-Windows-x64.zip"
SCOPE = "Windows x64 portable preview; no machine control; no manual acceptance"
EXPECTED = {EXE: 150_000_000, GUIDE: 65_536, MANIFEST: 16_384}
OCR = {"ocr/tesseract.exe": 30_000_000, "ocr/tessdata/eng.traineddata": 10_000_000,
       "ocr/NOTICE.txt": 1_000_000, "ocr/provenance.json": 65_536}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def exact_candidate(value):
    if not re.fullmatch(r"[a-f0-9]{40}", value):
        raise ValueError("Expected the full lowercase Git commit SHA")


def require_x64_pe(data):
    if len(data) < 64 or data[:2] != b"MZ":
        raise ValueError("Windows PE header missing")
    offset = struct.unpack_from("<I", data, 60)[0]
    if (offset > len(data) - 26 or offset < 64 or data[offset:offset + 6] != b"PE\0\0\x64\x86" or
            data[offset + 24:offset + 26] != b"\x0b\x02"):
        raise ValueError("Expected a Windows AMD64 PE32+ binary")


def bounded_file(path, limit):
    if not path.is_file() or path.stat().st_size > limit:
        raise ValueError(f"Missing or too large: {path.name}")
    return path.read_bytes()


def build(executable, guide, output, candidate, ocr_dir=None):
    exact_candidate(candidate)
    exe_data = bounded_file(executable, EXPECTED[EXE])
    require_x64_pe(exe_data)
    guide_data = bounded_file(guide, EXPECTED[GUIDE])
    if not guide_data.decode("utf-8").strip():
        raise ValueError("Windows quick-start documentation missing")
    contents = {EXE: exe_data, GUIDE: guide_data}
    if ocr_dir is not None:
        for name, limit in OCR.items():
            contents[name] = bounded_file(ocr_dir / name.removeprefix("ocr/"), limit)
        require_x64_pe(contents["ocr/tesseract.exe"])
    manifest = {"schema": 2 if ocr_dir is not None else 1, "candidate": candidate, "runtime": "win-x64", "self_contained": True,
                "scope": SCOPE, "files": {name: {"bytes": len(data), "sha256": sha(data)}
                                         for name, data in contents.items()}}
    contents[MANIFEST] = (json.dumps(manifest, indent=2, sort_keys=True) + "\n").encode()
    output.mkdir(parents=True, exist_ok=False)
    archive = output / PACKAGE
    with zipfile.ZipFile(archive, "x") as z:
        for name, data in contents.items():
            entry = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
            entry.create_system = 0
            z.writestr(entry, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=6)
    (output / (PACKAGE + ".sha256")).write_bytes(f"{sha(archive.read_bytes())}  {PACKAGE}\n".encode())
    return archive


def verify(archive, executable, candidate, destination=None):
    exact_candidate(candidate)
    raw = bounded_file(archive, sum(EXPECTED.values()) + sum(OCR.values()) + 500_000)
    sidecar = bounded_file(archive.with_name(archive.name + ".sha256"), 512)
    if sidecar.decode("ascii").strip() != f"{sha(raw)}  {archive.name}":
        raise ValueError("Archive SHA-256 mismatch")
    from io import BytesIO
    with zipfile.ZipFile(BytesIO(raw), "r") as z:
        infos = z.infolist()
        limits = {**EXPECTED, **OCR} if any(i.filename in OCR for i in infos) else EXPECTED
        if (len(infos) != len(limits) or {i.filename for i in infos} != set(limits) or
                any(not 0 < i.file_size <= limits[i.filename] for i in infos)):
            raise ValueError("Unexpected ZIP entry names, duplicates or sizes")
        contents = {i.filename: z.read(i) for i in infos}
    packed_exe = contents[EXE]
    require_x64_pe(packed_exe)
    manifest = json.loads(contents[MANIFEST])
    if limits is not EXPECTED:
        require_x64_pe(contents["ocr/tesseract.exe"])
    expected_files = {n: {"bytes": len(contents[n]), "sha256": sha(contents[n])}
                      for n in limits if n != MANIFEST}
    if manifest != {"schema": 1 if limits is EXPECTED else 2, "candidate": candidate, "runtime": "win-x64", "self_contained": True,
                    "scope": SCOPE, "files": expected_files}:
        raise ValueError("Manifest revision, package scope or file checksums mismatch")
    if sha(packed_exe) != sha(bounded_file(executable, EXPECTED[EXE])):
        raise ValueError("Packaged executable differs from the tested publish directory")
    if destination is not None:
        destination.mkdir(parents=True, exist_ok=False)
        # Exact fixed names above; no generic extraction of archive entry paths.
        for name, data in contents.items():
            target = destination / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidate", required=True)
    parser.add_argument("--executable", required=True, type=Path)
    sub = parser.add_subparsers(dest="action", required=True)
    pack = sub.add_parser("pack")
    pack.add_argument("--guide", required=True, type=Path)
    pack.add_argument("--output", required=True, type=Path)
    pack.add_argument("--ocr-dir", type=Path)
    check = sub.add_parser("verify")
    check.add_argument("--archive", required=True, type=Path)
    check.add_argument("--extract", type=Path)
    args = parser.parse_args()
    if args.action == "pack":
        build(args.executable, args.guide, args.output, args.candidate, args.ocr_dir)
    else:
        verify(args.archive, args.executable, args.candidate, args.extract)
        print("Windows portable preview archive PASS: exact x64 EXE, revision, archive and entry SHA-256")


if __name__ == "__main__":
    main()
