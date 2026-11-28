"""Release proof must reject stale tests and unexpected archive payloads."""
import contextlib
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

spec = importlib.util.spec_from_file_location("proof_under_test", Path(__file__).resolve().parents[1] / ".tools/release_proof.py")
proof = importlib.util.module_from_spec(spec)
spec.loader.exec_module(proof)
current_identity = proof.current_identity


class ReleaseProofTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.manifest = self.root / "proof.json"
        self.payload = b"only the tested mod"
        self.identity = {"pluginSha256": hashlib.sha256(self.payload).hexdigest(), "inputsSha256": "inputs",
                         "gameSha256": "game", "metadataSha256": "metadata", "gameRuntimeSha256": "runtime",
                         "loaderSha256": "loader", "interopSha256": "interop"}
        self.good = {**self.identity, "passed": True,
                     "results": {name: {"passed": True} for name in ("single", "targeted", "native", "restart")}}
        self.manifest.write_text(json.dumps(self.good))
        for context in (patch.object(proof, "ROOT", self.root), patch.object(proof, "MANIFEST", self.manifest),
                        patch.object(proof, "current_identity", return_value=self.identity)):
            context.start()
            self.addCleanup(context.stop)

    def test_exact_identity_required(self):
        self.assertTrue(proof.verify()["passed"])
        self.identity["inputsSha256"] = "changed"
        with self.assertRaises(RuntimeError):
            proof.verify()

    def test_actual_runtime_identity_tracks_every_core_and_interop_dll(self):
        game = self.root / "game"
        interop = self.root / "interop"
        files = [game / name for name in ("ZEDZONE.exe", "UnityPlayer.dll", "GameAssembly.dll",
                 "ZEDZONE_Data/il2cpp_data/Metadata/global-metadata.dat", "BepInEx/core/0Harmony.dll")]
        files.extend([interop / "UnityEngine.dll", self.root / "bin/Release/AdvancedMedicine.dll"])
        for file in files:
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(b"initial")
        props = self.root / ".tools/interop.local.props"
        props.parent.mkdir()
        props.write_text(f"<Project><PropertyGroup><VerifiedInteropPath>{interop}</VerifiedInteropPath>"
                         "</PropertyGroup></Project>", encoding="utf-8")
        with patch.dict(os.environ, ZEDZONE_DIR=str(game)), patch.object(proof, "inputs_digest", return_value="inputs"):
            before = current_identity()
            (game / "BepInEx/core/0Harmony.dll").write_bytes(b"changed")
            (interop / "UnityEngine.dll").write_bytes(b"changed")
            (game / "UnityPlayer.dll").write_bytes(b"changed")
            after = current_identity()
        self.assertEqual({key for key in before if before[key] != after[key]},
                         {"loaderSha256", "interopSha256", "gameRuntimeSha256"})

    def test_missing_and_incomplete_evidence_rejected(self):
        self.good["results"].pop("native")
        self.manifest.write_text(json.dumps(self.good))
        with self.assertRaises(RuntimeError):
            proof.verify()
        self.manifest.unlink()
        with self.assertRaises(RuntimeError):
            proof.verify()

    def package_files(self, *, extra=False, wrong=False):
        stage = self.root / "workshop/content"
        stage.mkdir(parents=True)
        (stage / "AdvancedMedicine.dll").write_bytes(self.payload)
        with zipfile.ZipFile(self.root / "workshop/AdvancedMedicine.zedmod", "w") as archive:
            archive.writestr("AdvancedMedicine.dll", b"changed DLL" if wrong else self.payload)
            if extra:
                archive.writestr("Assembly-CSharp.dll", b"unexpected dependency")

    def test_archive_contains_only_exact_dll(self):
        self.package_files()
        with contextlib.redirect_stdout(io.StringIO()):
            proof.package()
        result = json.loads((self.root / "workshop/release-manifest.json").read_text())
        self.assertEqual(result["pluginSha256"], self.identity["pluginSha256"])

    def test_extra_payload_rejected(self):
        self.package_files(extra=True)
        with self.assertRaises(RuntimeError):
            proof.package()

    def test_changed_archive_dll_rejected(self):
        self.package_files(wrong=True)
        with self.assertRaises(RuntimeError):
            proof.package()

    def write_vdf(self, content):
        content = str(content).replace("\\", "\\\\")
        (self.root / "workshop/workshop.vdf").write_text('"workshopitem"\n{\n'
            f'"appid" "1211600"\n"description" "Some \\"quoted\\" text\ncontinued"\n'
            f'"contentfolder" "{content}"\n}}\n', encoding="utf-8-sig")

    def test_upload_checks_vdf_staging_and_manifest(self):
        self.package_files()
        stage = self.root / "workshop/content"
        manifest = self.root / "workshop/release-manifest.json"
        self.write_vdf(stage)
        with contextlib.redirect_stdout(io.StringIO()):
            proof.package()
            proof.check_upload()
        self.write_vdf(self.root / "other/content")
        with self.assertRaisesRegex(RuntimeError, "VDF"):
            proof.check_upload()
        self.write_vdf(stage)
        dll = stage / "AdvancedMedicine.dll"
        dll.write_bytes(b"stale payload")
        with self.assertRaisesRegex(RuntimeError, "Staging"):
            proof.check_upload()
        dll.write_bytes(self.payload)
        manifest.write_text("{}", encoding="utf-8")
        with self.assertRaisesRegex(RuntimeError, "manifest"):
            proof.check_upload()
