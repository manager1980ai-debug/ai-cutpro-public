"""Reproduce headless DXF gates on one revision; never grants Stage 2 acceptance."""
import argparse
import hashlib
from importlib.metadata import version
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys

from fetch_platez_dxf import SHA256 as PLATEZ_SHA256
from fetch_keycool_dxf import SHA256 as KEYCOOL_SHA256
from fetch_turing_dxf import SHA256 as TURING_SHA256
from fetch_ribbon_dxf import SHA256 as RIBBON_SHA256
from fetch_m5_base_dxf import SHA256 as M5_BASE_SHA256

ROOT = Path(__file__).resolve().parents[1]
PINNED = {
    "AI_CUTPRO_LATTEPANDA_DXF": "fd5be4252689db2af6fb8b34a0626426630f46ece09aece11ed3f6e71120cf12",
    "AI_CUTPRO_FRAMEDECK_DXF": "8e72f681e41135822d6205796ee2198ca961098832675ad400cbaab7cd255eb9",
}
CORE_MARKERS = (
    "DXF metadata review PASS", "DXF units metadata PASS", "DXF foreign signature PASS", "DXF confirmed prefix PASS",
    "DXF omitted entity location PASS", "DXF diagnostic search PASS",
    "DXF bilingual diagnostic help PASS", "DXF offline catalogue contract PASS",
    "DXF single LINE crossing location PASS",
    "DXF duplicate repair export PASS", "DXF circular edit diagnostics PASS",
    "DXF embedded assignment conflict PASS", "DXF mixed display intervals PASS", "LattePanda original R2013 PASS",
    "Framedeck original R14 PASS", "DXF display copies PASS", "Framedeck display copies PASS",
    "DXF display batch PASS", "External DXF display batch PASS", "DXF reflected flat CIRCLE OCS PASS",
    "DXF explicit +Z LINE/LWPOLYLINE PASS", "DXF display quarter turn PASS", "DXF display height rows PASS",
    "DXF screen sheet metrics PASS", "DXF screen layout report PASS",
    "Local project archive PASS",
    "DXF screen part inspection PASS",
    "DXF screen cutout diameters PASS",
    "DXF display free rectangles PASS",
    "DXF screen source orientation PASS",
    "DXF screen cutout centers PASS",
    "DXF screen cutout outline gap PASS",
    "DXF screen mixed quantities PASS",
)


def capture(*cmd):
    return subprocess.check_output(cmd, cwd=ROOT, text=True, encoding="utf-8").strip()


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def revision():
    if capture("git", "status", "--porcelain", "--untracked-files=no"):
        raise ValueError("Tracked files differ from the candidate revision")
    return capture("git", "rev-parse", "HEAD")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lattepanda", required=True, type=Path)
    parser.add_argument("--framedeck", required=True, type=Path)
    parser.add_argument("--platez", type=Path, help="Pinned plate-z R14 diagnostic input (no redistribution)")
    parser.add_argument("--keycool", type=Path, help="Pinned Keycool R2007 plate (no redistribution)")
    parser.add_argument("--turing", type=Path, help="Pinned Turing Pi 2 R2018 enclosure plate (no redistribution)")
    parser.add_argument("--ribbon", type=Path, help="Pinned Ribbon Synth R2007 drawing (no redistribution)")
    parser.add_argument("--m5-base", type=Path, help="Pinned M5Stack BaseX R2004 drawing (no redistribution)")
    parser.add_argument("--out", required=True, type=Path, help="New directory outside the checkout")
    parser.add_argument("--dotnet", default="dotnet")
    args = parser.parse_args()
    out = args.out.resolve()
    if out == ROOT or ROOT in out.parents:
        parser.error("--out must be outside the checkout")
    dotnet = shutil.which(args.dotnet)
    if not dotnet:
        parser.error(".NET SDK executable not found")
    dotnet = str(Path(dotnet).resolve())
    sources = dict(zip(PINNED, (args.lattepanda.resolve(), args.framedeck.resolve())))
    pinned = PINNED.copy()
    if args.platez:
        sources["AI_CUTPRO_PLATEZ_DXF"] = args.platez.resolve()
        pinned["AI_CUTPRO_PLATEZ_DXF"] = PLATEZ_SHA256
    if args.keycool:
        sources["AI_CUTPRO_KEYCOOL_DXF"] = args.keycool.resolve()
        pinned["AI_CUTPRO_KEYCOOL_DXF"] = KEYCOOL_SHA256
    if args.turing:
        sources["AI_CUTPRO_TURING_DXF"] = args.turing.resolve()
        pinned["AI_CUTPRO_TURING_DXF"] = TURING_SHA256
    if args.ribbon:
        sources["AI_CUTPRO_RIBBON_DXF"] = args.ribbon.resolve()
        pinned["AI_CUTPRO_RIBBON_DXF"] = RIBBON_SHA256
    if args.m5_base:
        sources["AI_CUTPRO_M5_BASE_DXF"] = args.m5_base.resolve()
        pinned["AI_CUTPRO_M5_BASE_DXF"] = M5_BASE_SHA256
    out.mkdir(parents=True, exist_ok=False)
    report = {"schema": 1, "scope": "headless only; no native Windows, manual or equipment acceptance",
              "result": "failed", "steps": {}}
    fixtures = str(out / "generated")
    env = dict(os.environ, AI_CUTPRO_CI_DXF_DIR=fixtures, PYTHONIOENCODING="utf-8", PYTHONUTF8="1")
    env.pop("AI_CUTPRO_PLATEZ_DXF", None)
    env.pop("AI_CUTPRO_KEYCOOL_DXF", None)
    env.pop("AI_CUTPRO_TURING_DXF", None)
    env.pop("AI_CUTPRO_RIBBON_DXF", None)
    env.pop("AI_CUTPRO_M5_BASE_DXF", None)
    env.update({key: str(path) for key, path in sources.items()})

    def run(label, cmd, markers=()):
        log = out / (label + ".log")
        with log.open("wb") as stream:
            result = subprocess.run(cmd, cwd=ROOT, env=env, stdout=stream, stderr=subprocess.STDOUT)
        output = log.read_text(encoding="utf-8", errors="replace")
        missing = [marker for marker in markers if marker not in output]
        report["steps"][label] = {"exit_code": result.returncode, "log": log.name,
                                  "sha256": sha256(log), "missing_markers": missing}
        if result.returncode or missing:
            raise ValueError(f"{label} failed; see {log} (missing markers: {missing})")
        print(f"{label}: PASS", flush=True)

    try:
        report["sha"] = revision()
        report["environment"] = {"platform": platform.platform(), "python": platform.python_version(),
                                 "dotnet": capture(dotnet, "--version"), "ezdxf": version("ezdxf"),
                                 "shapely": version("shapely")}
        report["original_sha256"] = before = {key: sha256(path) for key, path in sources.items()}
        if before != pinned:
            raise ValueError("External originals do not match the pinned SHA-256")
        run("release", [dotnet, "build", "src/AICutPro.App/AICutPro.App.csproj", "-c", "Release"])
        run("core", [dotnet, "run", "--project", "tests/AICutPro.Core.Checks/AICutPro.Core.Checks.csproj",
                     "-c", "Release"], CORE_MARKERS + (("plate-z diagnostic DXF PASS",) if args.platez else ()) +
            (("Keycool original R2007 PASS", "Keycool verified translation PASS") if args.keycool else ()) +
            (("Turing Pi 2 original R2018 PASS",) if args.turing else ()) +
            (("Ribbon Synth original R2007 LINE/ARC PASS",) if args.ribbon else ()) +
            (("M5Stack BaseX original R2004 PASS",) if args.m5_base else ()) +
            (("External DXF free rectangles PASS",) if args.turing and args.ribbon else ()))
        external = [sys.executable, "tests/external_dxf_check.py", fixtures]
        run("external-default", external, ("independent ezdxf PASS",))
        run("external-tolerances", external + ["--join-mm", "0.00002", "--intersection-mm",
                                              "0.0000002", "--containment-mm", "0.00002"], ("independent ezdxf PASS",))
        run("external-geos", [sys.executable, "tests/external_geos_check.py", fixtures],
            ("GEOS/Shapely independent preview PASS",))
        run("external-corpus", [sys.executable, "tests/external_corpus_audit.py"],
            ("LattePanda independent topology PASS", "Framedeck independent topology PASS",
             "External screen arrangement GEOS PASS") +
            (("plate-z independent XY reference PASS",) if args.platez else ()) +
            (("Keycool independent R2007 topology PASS",) if args.keycool else ()) +
            (("Turing Pi 2 independent R2018 topology PASS",) if args.turing else ()) +
            (("Ribbon Synth independent R2007 LINE/ARC topology PASS",) if args.ribbon else ()) +
            (("M5Stack BaseX independent R2004 topology PASS",) if args.m5_base else ()) +
            (("External free rectangles GEOS PASS",) if args.turing and args.ribbon else ()))
        if revision() != report["sha"]:
            raise ValueError("Candidate revision changed during verification")
        report["originals_unchanged"] = before == {key: sha256(path) for key, path in sources.items()}
        if not report["originals_unchanged"]:
            raise ValueError("An external original changed during verification")
        report["result"] = "passed-headless"
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        report["error"] = str(error)
        print(error, file=sys.stderr)
    finally:
        (out / "evidence.json").write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return 0 if report["result"] == "passed-headless" else 1


if __name__ == "__main__":
    sys.exit(main())
