import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import warnings
import zipfile

from verify_stage2_manual_pair import EXE, INPUTS, ORIGINALS, SCENARIOS, verify


def sha(data):
    return hashlib.sha256(data).hexdigest()


def encode(value):
    return json.dumps(value).encode("utf-8")


class ManualPairTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.commit = "a" * 40
        self.exe = b"MZ only synthetic test data"
        self.data = {name: b"synthetic " + name.encode() for name in INPUTS}
        self.result = dict(candidate_sha=self.commit, reviewer=None, date=None, os=None, language=None,
                           scenarios={key: {"result": None, "observed": None} for key in SCENARIOS},
                           decision=None)
        self.data["manual-result.json"] = encode(self.result)
        self.manifest = dict(candidate_sha=self.commit, manual_acceptance="not_run",
                             preview=dict(artifact="AI-CutPro-Windows-Preview", file=EXE, sha256=sha(self.exe)),
                             synthetic_inputs_and_docs_sha256={k: sha(v) for k, v in self.data.items()},
                             external_originals_not_packaged=ORIGINALS)

    def archive(self, name, contents):
        path = self.root / name
        with zipfile.ZipFile(path, "w") as archive, warnings.catch_warnings():
            warnings.filterwarnings("ignore", message="Duplicate name:", category=UserWarning)
            for label, data in contents:
                archive.writestr(label, data)
        return path

    def check_pair(self, *, exe=None, extra=(), commit=None, kit_digest=None):
        items = [*self.data.items(), ("README_RU.md", b"test"), ("manifest.json", encode(self.manifest))]
        kit = self.archive("kit.zip", [*items, *extra])
        preview = self.archive("preview.zip", [(EXE, self.exe if exe is None else exe)])
        verify(kit, preview, commit or self.commit, kit_digest or sha(kit.read_bytes()), sha(preview.read_bytes()))

    def test_exact_pair(self):
        self.check_pair()

    def test_wrong_archive_sha(self):
        with self.assertRaisesRegex(ValueError, "manual ZIP: SHA-256 mismatch"):
            self.check_pair(kit_digest="0" * 64)

    def test_wrong_candidate(self):
        with self.assertRaisesRegex(ValueError, "different candidate"):
            self.check_pair(commit="b" * 40)

    def test_swapped_exe(self):
        with self.assertRaisesRegex(ValueError, "AICutPro.App.exe: SHA-256 mismatch"):
            self.check_pair(exe=b"MZ unrelated executable")

    def test_extra_or_duplicate_member(self):
        for name in ("other.dxf", "../escape", "manifest.json"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "unexpected or duplicate"):
                self.check_pair(extra=[(name, b"unexpected")])

    def test_changed_input(self):
        self.data["metadata-review.dxf"] = b"changed"
        with self.assertRaisesRegex(ValueError, "metadata-review.dxf: SHA-256 mismatch"):
            self.check_pair()

    def test_completed_template_rejected_even_with_updated_digest(self):
        self.result["decision"] = "pass"
        changed = encode(self.result)
        self.data["manual-result.json"] = changed
        self.manifest["synthetic_inputs_and_docs_sha256"]["manual-result.json"] = sha(changed)
        with self.assertRaisesRegex(ValueError, "untouched manual result template"):
            self.check_pair()

    def test_duplicate_json_key_rejected_even_with_updated_digest(self):
        changed = self.data["manual-result.json"][:-1] + b', "decision": null}'
        self.data["manual-result.json"] = changed
        self.manifest["synthetic_inputs_and_docs_sha256"]["manual-result.json"] = sha(changed)
        with self.assertRaisesRegex(ValueError, "duplicate JSON key"):
            self.check_pair()


if __name__ == "__main__":
    unittest.main()
