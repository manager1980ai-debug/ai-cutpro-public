"""Contract checks use synthetic ZIPs, not test or acceptance evidence."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from warnings import catch_warnings, simplefilter
from zipfile import ZipFile

from verify_stage2_evidence import ORIGINALS, STEP_MARKERS, verify

COMMIT = "a" * 40


class VerifyEvidenceTests(unittest.TestCase):
    def setUp(self):
        directory = TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.zip = Path(directory.name) / "evidence.zip"
        self.logs = {label + ".log": ("test fixture\n" + "\n".join(markers)).encode()
                     for label, markers in STEP_MARKERS.items()}
        self.data = {
            "schema": 1, "scope": "headless only; no native Windows, manual or equipment acceptance",
            "result": "passed-headless", "sha": COMMIT, "originals_unchanged": True,
            "original_sha256": dict(ORIGINALS),
            "steps": {label: {"exit_code": 0, "missing_markers": [], "log": label + ".log",
                              "sha256": sha256(self.logs[label + ".log"]).hexdigest()}
                      for label in STEP_MARKERS},
        }

    def pack(self, extra=None, evidence=None):
        with ZipFile(self.zip, "w") as archive:
            archive.writestr("evidence.json", evidence if evidence is not None else json.dumps(self.data))
            for name, log in self.logs.items():
                archive.writestr(name, log)
            if extra:
                archive.writestr(extra, b"extra")
        return sha256(self.zip.read_bytes()).hexdigest()

    def test_exact_package_only(self):
        digest = self.pack()
        verify(self.zip, COMMIT.upper(), digest.upper())
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            verify(self.zip, COMMIT, "b" * 64)
        with self.assertRaisesRegex(ValueError, "incorrect revision"):
            verify(self.zip, "c" * 40, digest)

    def test_changed_log_rejected_even_with_matching_zip_hash(self):
        self.logs["core.log"] += b"modified"
        with self.assertRaisesRegex(ValueError, "mismatched log for core"):
            verify(self.zip, COMMIT, self.pack())

    def test_m5_missing_rejected_even_with_matching_log_and_zip_hashes(self):
        log = self.logs["external-corpus.log"].replace(b"M5Stack BaseX independent R2004 topology PASS", b"")
        self.logs["external-corpus.log"] = log
        self.data["steps"]["external-corpus"]["sha256"] = sha256(log).hexdigest()
        with self.assertRaisesRegex(ValueError, "missing test markers"):
            verify(self.zip, COMMIT, self.pack())

    def test_partial_corpus_or_failed_step_rejected(self):
        original = self.data["original_sha256"].pop("AI_CUTPRO_M5_BASE_DXF")
        with self.assertRaisesRegex(ValueError, "pinned original hashes"):
            verify(self.zip, COMMIT, self.pack())
        self.data["original_sha256"]["AI_CUTPRO_M5_BASE_DXF"] = original
        self.data["steps"]["release"]["exit_code"] = 1
        with self.assertRaisesRegex(ValueError, "invalid result"):
            verify(self.zip, COMMIT, self.pack())

    def test_extra_or_duplicate_rejected(self):
        with self.assertRaisesRegex(ValueError, "ZIP members"):
            verify(self.zip, COMMIT, self.pack(extra="../source.dxf"))
        with catch_warnings():
            simplefilter("ignore", UserWarning)
            digest = self.pack(extra="core.log")
        with self.assertRaisesRegex(ValueError, "ZIP members"):
            verify(self.zip, COMMIT, digest)

    def test_duplicate_manifest_key_rejected(self):
        with self.assertRaisesRegex(ValueError, "duplicate JSON key"):
            verify(self.zip, COMMIT, self.pack(evidence='{"schema": 1, "schema": 1}'))


if __name__ == "__main__":
    unittest.main()
