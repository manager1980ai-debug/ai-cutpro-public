"""Verify a downloaded full-corpus headless ZIP; never accept Stage 2 from this alone."""
import argparse
import hashlib
from io import BytesIO
import json
from pathlib import Path
import re
import sys
import zipfile
import zlib

from stage2_evidence import (CORE_MARKERS, PINNED, KEYCOOL_SHA256, M5_BASE_SHA256,
                             PLATEZ_SHA256, RIBBON_SHA256, TURING_SHA256)

ORIGINALS = PINNED | {
    "AI_CUTPRO_PLATEZ_DXF": PLATEZ_SHA256,
    "AI_CUTPRO_KEYCOOL_DXF": KEYCOOL_SHA256,
    "AI_CUTPRO_TURING_DXF": TURING_SHA256,
    "AI_CUTPRO_RIBBON_DXF": RIBBON_SHA256,
    "AI_CUTPRO_M5_BASE_DXF": M5_BASE_SHA256,
}
STEP_MARKERS = {
    "release": (),
    "core": CORE_MARKERS + (
        "plate-z diagnostic DXF PASS", "Keycool original R2007 PASS",
        "Keycool verified translation PASS", "Turing Pi 2 original R2018 PASS",
        "Ribbon Synth original R2007 LINE/ARC PASS", "M5Stack BaseX original R2004 PASS",
        "External DXF free rectangles PASS",
    ),
    "external-default": ("independent ezdxf PASS",),
    "external-tolerances": ("independent ezdxf PASS",),
    "external-geos": ("GEOS/Shapely independent preview PASS",),
    "external-corpus": (
        "LattePanda independent topology PASS", "Framedeck independent topology PASS",
        "External screen arrangement GEOS PASS", "plate-z independent XY reference PASS",
        "Keycool independent R2007 topology PASS", "Turing Pi 2 independent R2018 topology PASS",
        "Ribbon Synth independent R2007 LINE/ARC topology PASS",
        "M5Stack BaseX independent R2004 topology PASS", "External free rectangles GEOS PASS",
    ),
}
MAX_ARCHIVE = 8 * 1024 * 1024
MAX_MEMBER = 4 * 1024 * 1024
ARCHIVE_NAMES = {"evidence.json"} | {label + ".log" for label in STEP_MARKERS}


def unique_json(fields):
    result = {}
    for key, value in fields:
        if key in result:
            raise ValueError(f"duplicate JSON key: {key}")
        result[key] = value
    return result


def verify(file, expected_sha, digest):
    if not re.fullmatch(r"[a-fA-F0-9]{40}", expected_sha):
        raise ValueError("provide a full expected Git commit SHA")
    if not re.fullmatch(r"[a-fA-F0-9]{64}", digest):
        raise ValueError("provide the expected ZIP SHA-256 from the trusted run")
    with file.open("rb") as stream:
        raw = stream.read(MAX_ARCHIVE + 1)
    if len(raw) > MAX_ARCHIVE or hashlib.sha256(raw).hexdigest() != digest.lower():
        raise ValueError("ZIP length limit or SHA-256 mismatch")
    with zipfile.ZipFile(BytesIO(raw)) as archive:
        members = archive.infolist()
        if (len(members) != len(ARCHIVE_NAMES) or
                {info.orig_filename for info in members} != ARCHIVE_NAMES or
                any(info.file_size > MAX_MEMBER or info.flag_bits & 1 for info in members)):
            raise ValueError("unexpected, duplicate, encrypted, or oversized ZIP members")
        data = json.loads(archive.read("evidence.json").decode("utf-8"), object_pairs_hook=unique_json)
        if (not isinstance(data, dict) or type(data.get("schema")) is not int or data["schema"] != 1 or
                data.get("scope") != "headless only; no native Windows, manual or equipment acceptance" or
                data.get("result") != "passed-headless" or data.get("sha") != expected_sha.lower() or
                data.get("originals_unchanged") is not True or data.get("original_sha256") != ORIGINALS):
            raise ValueError("incorrect revision, scope, result, or pinned original hashes")
        steps = data.get("steps")
        if not isinstance(steps, dict) or set(steps) != set(STEP_MARKERS):
            raise ValueError("incorrect step set")
        for label, markers in STEP_MARKERS.items():
            step, name = steps[label], label + ".log"
            if (not isinstance(step, dict) or type(step.get("exit_code")) is not int or
                    step["exit_code"] != 0 or step.get("missing_markers") != [] or step.get("log") != name):
                raise ValueError(f"invalid result or log name for {label}")
            log = archive.read(name)
            if not log or hashlib.sha256(log).hexdigest() != step.get("sha256"):
                raise ValueError(f"empty or mismatched log for {label}")
            if any(marker.encode("utf-8") not in log for marker in markers):
                raise ValueError(f"missing test markers for {label}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--commit", required=True, help="Full expected Git commit from the trusted CI run")
    parser.add_argument("--sha256", required=True, help="Expected ZIP SHA-256 from the trusted run, without 'sha256:'")
    args = parser.parse_args()
    try:
        verify(args.archive, args.commit, args.sha256)
    except (OSError, ValueError, EOFError, RuntimeError, zipfile.BadZipFile, zlib.error) as error:
        print(f"Evidence rejected: {error}", file=sys.stderr)
        return 1
    print(f"Headless evidence verified for {args.commit.lower()}: seven pinned originals and six logs.")
    print("No Windows UI, manual Stage 2, or equipment acceptance is implied.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
