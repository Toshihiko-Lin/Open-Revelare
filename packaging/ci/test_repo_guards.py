import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


HERE = Path(__file__).resolve().parent
ASSET_GUARD = HERE / "check-repo-assets.py"
RELEASE_GUARD = HERE / "verify-release-manifest.py"
MANIFEST = HERE / "release-assets-manifest.json"
THRESHOLD = 512 * 1024


def run_script(script, *args):
    return subprocess.run([sys.executable, str(script), *args], capture_output=True, text=True)


class RepositoryAssetTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.git("init", "-q")
        self.script = self.root / "packaging/ci" / ASSET_GUARD.name
        self.script.parent.mkdir(parents=True)
        shutil.copyfile(ASSET_GUARD, self.script)

    def git(self, *args):
        subprocess.run(["git", "-c", "core.autocrlf=false", *args],
                       cwd=self.root, check=True, capture_output=True)

    def add_asset(self, relative, data):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        self.git("add", "--", relative)
        return path

    def update(self):
        updated = run_script(self.script, "--update-baseline")
        self.assertEqual(0, updated.returncode, updated.stderr)

    def test_real_repository_passes(self):
        checked = run_script(ASSET_GUARD)
        self.assertEqual(0, checked.returncode, checked.stderr)

    def test_unlisted_asset_at_threshold_fails_once_tracked(self):
        self.update()
        relative = "assets/new sample.bin"
        self.add_asset(relative, bytes(THRESHOLD - 1))
        checked = run_script(self.script)
        self.assertEqual(0, checked.returncode, checked.stderr)
        self.add_asset(relative, bytes(THRESHOLD))
        (self.root / "untracked.bin").write_bytes(bytes(THRESHOLD))
        checked = run_script(self.script)
        self.assertEqual(1, checked.returncode)
        self.assertIn(relative, checked.stderr)
        self.assertNotIn("untracked.bin", checked.stderr)

    def test_allowlisted_asset_growth_fails(self):
        relative = "assets/allowed.bin"
        path = self.add_asset(relative, bytes(THRESHOLD))
        self.update()
        checked = run_script(self.script)
        self.assertEqual(0, checked.returncode, checked.stderr)
        path.write_bytes(bytes(THRESHOLD + 1))
        checked = run_script(self.script)
        self.assertEqual(1, checked.returncode)
        self.assertIn(f"{relative}: {THRESHOLD + 1} bytes exceeds", checked.stderr)

    def test_normalized_text_ceiling_survives_crlf_checkout(self):
        relative = "assets/large.txt"
        self.add_asset(".gitattributes", b"*.txt text\n")
        data = b"x\n" * (THRESHOLD // 2)
        path = self.add_asset(relative, data)
        self.update()
        path.write_bytes(data.replace(b"\n", b"\r\n"))
        checked = run_script(self.script)
        self.assertEqual(0, checked.returncode, checked.stderr)


class ReleaseManifestTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))

    def populate(self, rid, *, nested_runtime=False):
        payload = self.root / rid
        entry = self.manifest["rids"][rid]
        files = self.manifest["common_required"] + entry["required"]
        files += [group[-1 if nested_runtime else 0] for group in entry["any_of"]]
        for relative in files:
            path = payload / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"asset")
        return payload

    def check_schema(self, script=RELEASE_GUARD):
        return run_script(script, "--check-schema")

    def verify(self, payload, rid):
        return run_script(RELEASE_GUARD, str(payload), "--rid", rid)

    def test_real_schema_covers_staged_assets(self):
        checked = self.check_schema()
        self.assertEqual(0, checked.returncode, checked.stderr)

    def test_schema_rejects_missing_staged_asset(self):
        shutil.copyfile(HERE / "stage-native.py", self.root / "stage-native.py")
        script = self.root / RELEASE_GUARD.name
        shutil.copyfile(RELEASE_GUARD, script)
        missing = "OpenRevelare.Presentation.Win32.Native.manifest.json"
        self.manifest["rids"]["win-x64"]["required"].remove(missing)
        (self.root / MANIFEST.name).write_text(json.dumps(self.manifest), encoding="utf-8")
        checked = self.check_schema(script)
        self.assertEqual(1, checked.returncode)
        self.assertIn(f"missing required stage-native.py assets: {missing}", checked.stderr)

    def test_all_four_payloads_pass(self):
        for rid in ("win-x64", "linux-x64", "osx-arm64", "osx-x64"):
            with self.subTest(rid=rid):
                payload = self.populate(rid, nested_runtime=rid.startswith("osx-"))
                checked = self.verify(payload, rid)
                self.assertEqual(0, checked.returncode, checked.stderr)

    def test_missing_and_empty_required_files_fail(self):
        rid = "linux-x64"
        payload = self.populate(rid)
        (payload / "OpenRevelare.dll").unlink()
        (payload / "libhostfxr.so").write_bytes(b"")
        checked = self.verify(payload, rid)
        self.assertEqual(1, checked.returncode)
        for name in ("OpenRevelare.dll", "libhostfxr.so"):
            self.assertIn(f"required file: {name}", checked.stderr)

    def test_missing_onnx_runtime_fails(self):
        rid = "win-x64"
        payload = self.populate(rid)
        (payload / "onnxruntime.dll").unlink()
        checked = self.verify(payload, rid)
        self.assertEqual(1, checked.returncode)
        self.assertIn("onnxruntime.dll or runtimes/win-x64/native/onnxruntime.dll", checked.stderr)

    def test_forbidden_model_fails_at_any_depth(self):
        rid = "osx-arm64"
        payload = self.populate(rid)
        forbidden = payload / "models/nested/NET_AWB.onnx"
        forbidden.parent.mkdir()
        forbidden.write_bytes(b"")
        checked = self.verify(payload, rid)
        self.assertEqual(1, checked.returncode)
        self.assertIn("Forbidden payload entry: models/nested/NET_AWB.onnx", checked.stderr)


if __name__ == "__main__":
    unittest.main()
