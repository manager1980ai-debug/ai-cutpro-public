"""Pair a manual QA kit with an already-built Windows preview from the same run."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess

from fetch_framedeck_dxf import SHA256 as FRAMEDECK_HASH, URL as FRAMEDECK_URL
from fetch_lattepanda_dxf import SHA256 as LATTEPANDA_HASH, URL as LATTEPANDA_URL
from fetch_ribbon_dxf import SHA256 as RIBBON_HASH, URL as RIBBON_URL

ROOT = Path(__file__).resolve().parents[1]
FIXTURES = ("embedded_gui_project.json", "embedded_gui_conflict.json")
SCENARIOS = ("framedeck-r14", "lattepanda-r2013", "ribbon-r2007-line-arc",
             "mixed-intervals", "dxf-metadata-review")
ORIGINALS = [
    {"name": "framedeck-case-j2.dxf", "url": FRAMEDECK_URL, "sha256": FRAMEDECK_HASH},
    {"name": "lattepanda-stand.dxf", "url": LATTEPANDA_URL, "sha256": LATTEPANDA_HASH},
    {"name": "ribbon-synth-r2007.dxf", "url": RIBBON_URL, "sha256": RIBBON_HASH},
]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_project(path):
    if not 0 < path.stat().st_size <= 100_000:
        raise ValueError(f"{path.name}: unexpected generated fixture size")
    return json.loads(path.read_text(encoding="utf-8-sig"))


def metadata_bytes():
    pairs = [
        "0", "SECTION", "2", "HEADER", "9", "$ACADVER", "1", "AC9999",
        "9", "$DWGCODEPAGE", "3", "ANSI_1251", "9", "$INSUNITS", "70", "4", "0", "ENDSEC",
        "0", "SECTION", "2", "ENTITIES", "0", "CIRCLE", "8", "Деталь", "10", "100", "20", "100",
        "40", "20", "0", "ENDSEC", "0", "EOF", "",
    ]
    return ("\ufeff" + "\n".join(pairs)).encode("utf-16-le")


def build(out, candidate, fixtures, preview):
    actual = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if candidate != actual:
        raise ValueError("The requested revision differs from this checkout")
    if subprocess.check_output(["git", "status", "--porcelain", "--untracked-files=no"],
                               cwd=ROOT, text=True).strip():
        raise ValueError("Edited tracked files cannot produce a revision-bound kit")
    with preview.open("rb") as stream:
        if stream.read(2) != b"MZ":
            raise ValueError("Pass the actual Windows Preview executable")
    preview_hash = digest(preview)
    good, conflict = [read_project(fixtures / name) for name in FIXTURES]
    good_workspace, conflict_workspace = [p["DxfWorkspace"] for p in (good, conflict)]
    if good_workspace["SourceAsciiDxf"] != conflict_workspace["SourceAsciiDxf"]:
        raise ValueError("Synthetic baseline and conflict do not share the same source")
    mixed = json.loads(good_workspace["MixedAnnotationsJson"])
    if (mixed["Version"] != 2 or len(mixed["Entries"]) != 1
            or mixed["Entries"][0]["SelectedShapeIndex"] != 1
            or mixed["Entries"][0]["DisplayPattern"] !=
               {"MarkMm": 17, "BlankMm": 11, "BeginWithBlank": True}):
        raise ValueError("The generated project does not match the reviewed mixed annotation")
    if (conflict["Name"] != "CONFLICT_MUST_NOT_BE_ADOPTED"
            or conflict_workspace["LineAnnotationsJson"] == good_workspace["LineAnnotationsJson"]):
        raise ValueError("The generated negative project does not contain the intended conflict")

    out.mkdir(parents=True, exist_ok=False)
    for name in FIXTURES:
        (out / name).write_bytes((fixtures / name).read_bytes())
    (out / "metadata-review.dxf").write_bytes(metadata_bytes())
    protocol = ROOT / "docs" / "STAGE2_MANUAL_PROTOCOL_RU.md"
    (out / protocol.name).write_bytes(protocol.read_bytes())
    (out / "STAGE2_ACCEPTANCE_RU.md").write_bytes((ROOT / "docs" / "STAGE2_ACCEPTANCE_RU.md").read_bytes())
    (out / "manual-result.json").write_text(json.dumps({
        "candidate_sha": candidate,
        "reviewer": None, "date": None, "os": None, "language": None,
        "scenarios": {key: {"result": None, "observed": None} for key in SCENARIOS},
        "decision": None,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    inputs = {path.name: digest(path) for path in out.iterdir()}
    (out / "manifest.json").write_text(json.dumps({
        "candidate_sha": candidate,
        "manual_acceptance": "not_run",
        "preview": {"artifact": "AI-CutPro-Windows-Preview", "file": preview.name, "sha256": preview_hash},
        "synthetic_inputs_and_docs_sha256": inputs,
        "external_originals_not_packaged": ORIGINALS,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    (out / "README_RU.md").write_text(
        "# AI CutPro: комплект ручной проверки этапа 2\n\n"
        f"Ревизия кандидата: `{candidate}`. Ручная приёмка не проводилась.\n\n"
        "1. В том же запуске GitHub Actions скачайте AI-CutPro-Windows-Preview. "
        f"Сверьте SHA-256 файла `{preview.name}`: `{preview_hash}`.\n"
        "2. Используйте вложенные синтетические проект и конфликт как отдельные файлы; "
        "отдельно откройте DXF для проверки метаданных. Работайте с копиями.\n"
        "3. Скачайте три неизменённых оригинала из указанных источников и сверьте хеши:\n"
        + "".join(f"   - [{o['name']}]({o['url']}), SHA-256 `{o['sha256']}`.\n" for o in ORIGINALS)
        + "4. Пройдите [протокол](STAGE2_MANUAL_PROTOCOL_RU.md) и заполните `manual-result.json`. "
          "Не включайте оборудование и не публикуйте частные пути или чертежи.\n",
        encoding="utf-8",
    )
    print("Stage 2 manual kit prepared: revision-bound inputs; manual acceptance not run")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--candidate", required=True)
    parser.add_argument("--fixtures", type=Path, required=True)
    parser.add_argument("--preview-exe", type=Path, required=True)
    args = parser.parse_args()
    build(args.out, args.candidate, args.fixtures, args.preview_exe)
