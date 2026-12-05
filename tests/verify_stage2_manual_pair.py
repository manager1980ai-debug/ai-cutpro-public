"""Verify matching downloaded manual-kit and Windows Preview ZIPs without extracting."""
import argparse
import hashlib
import hmac
import json
from pathlib import Path
import re
import sys
import zipfile
import zlib

from stage2_manual_kit import FIXTURES, ORIGINALS, SCENARIOS

EXE = "AICutPro.App.exe"
INPUTS = {*FIXTURES, "metadata-review.dxf", "STAGE2_MANUAL_PROTOCOL_RU.md",
          "STAGE2_ACCEPTANCE_RU.md", "manual-result.json"}
KIT = INPUTS | {"manifest.json", "README_RU.md"}
KIT_LIMIT = 1024 * 1024
PREVIEW_LIMIT = 128 * 1024 * 1024
HASH = re.compile(r"[a-f0-9]{64}")


def unique_pairs(items):
    result = {}
    for key, value in items:
        if key in result:
            raise ValueError(f"duplicate JSON key: {key}")
        result[key] = value
    return result


def read_json(archive, name):
    return json.loads(archive.read(name).decode("utf-8"), object_pairs_hook=unique_pairs)


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify_hash(actual, expected, label):
    require(isinstance(expected, str) and HASH.fullmatch(expected) is not None
            and hmac.compare_digest(actual, expected), f"{label}: SHA-256 mismatch")


def verify_members(archive, expected, limit):
    members = archive.infolist()
    require(len(members) == len(expected) and {m.filename for m in members} == expected,
            "ZIP contains missing, unexpected or duplicate names")
    require(all(0 < m.file_size <= limit for m in members)
            and sum(m.file_size for m in members) <= limit, "ZIP member sizes out of range")


def verify(kit_path, preview_path, commit, kit_sha256, preview_sha256):
    require(re.fullmatch(r"[a-f0-9]{40}", commit) is not None, "pass the exact 40-character commit")
    with kit_path.open("rb") as kit_file, preview_path.open("rb") as preview_file:
        for stream, expected, limit, label in (
                (kit_file, kit_sha256, KIT_LIMIT, "manual ZIP"),
                (preview_file, preview_sha256, PREVIEW_LIMIT, "preview ZIP")):
            require(0 < stream.seek(0, 2) <= limit, f"{label}: archive size out of range")
            stream.seek(0)
            verify_hash(hashlib.file_digest(stream, "sha256").hexdigest(), expected, label)
            stream.seek(0)
        with zipfile.ZipFile(kit_file) as kit, zipfile.ZipFile(preview_file) as preview:
            verify_members(kit, KIT, KIT_LIMIT)
            verify_members(preview, {EXE}, PREVIEW_LIMIT)
            manifest = read_json(kit, "manifest.json")
            require(isinstance(manifest, dict) and set(manifest) == {
                "candidate_sha", "manual_acceptance", "preview",
                "synthetic_inputs_and_docs_sha256", "external_originals_not_packaged"},
                "unexpected kit manifest")
            require(manifest["candidate_sha"] == commit and manifest["manual_acceptance"] == "not_run",
                    "different candidate or manual status is not 'not_run'")
            require(manifest["external_originals_not_packaged"] == ORIGINALS,
                    "external source pins differ from the verifier")
            sources = manifest["synthetic_inputs_and_docs_sha256"]
            require(isinstance(sources, dict) and set(sources) == INPUTS, "unexpected kit inputs")
            for name, expected in sources.items():
                verify_hash(hashlib.sha256(kit.read(name)).hexdigest(), expected, name)
            expected_result = dict(candidate_sha=commit, reviewer=None, date=None, os=None, language=None,
                                   scenarios={key: {"result": None, "observed": None} for key in SCENARIOS},
                                   decision=None)
            require(read_json(kit, "manual-result.json") == expected_result,
                    "expected an untouched manual result template")
            executable = manifest["preview"]
            require(isinstance(executable, dict) and set(executable) == {"artifact", "file", "sha256"}
                    and executable["artifact"] == "AI-CutPro-Windows-Preview" and executable["file"] == EXE,
                    "unexpected preview manifest")
            with preview.open(EXE) as stream:
                header = stream.read(2)
                require(header == b"MZ", "preview is not a Windows executable")
                digest = hashlib.sha256(header)
                for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                    digest.update(chunk)
                verify_hash(digest.hexdigest(), executable["sha256"], EXE)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manual_zip", type=Path)
    parser.add_argument("preview_zip", type=Path)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--manual-sha256", required=True)
    parser.add_argument("--preview-sha256", required=True)
    args = parser.parse_args()
    try:
        verify(args.manual_zip, args.preview_zip, args.commit, args.manual_sha256, args.preview_sha256)
    except (OSError, ValueError, RuntimeError, NotImplementedError, zipfile.BadZipFile, zlib.error) as error:
        print(f"Manual pair rejected: {error}", file=sys.stderr)
        return 1
    print(f"Stage 2 manual pair verified for {args.commit}: archive digests, pinned inputs and exact EXE.")
    print("Manual acceptance not run. No Windows execution or equipment acceptance is implied.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
