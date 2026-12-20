import os
from pathlib import Path
import stat
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


SCRIPT = Path(__file__).with_name("stage-native.py").resolve()
MAC_DYLIBS = (
    "liblcms2.2.dylib",
    "liblcms2.dylib",
    "libOpenRevelare.Presentation.MacOS.Native.dylib",
)


class StageNativeTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def make_layout(self, rid, outputs, staged, msbuild_native=()):
        source = self.root / "native assets" / rid
        publish = self.root / rid
        source.mkdir(parents=True)
        publish.mkdir()
        for name in outputs:
            (publish / name).write_bytes(name.encode())
        for name in staged + msbuild_native:
            (source / name).write_bytes(name.encode())
        for name in msbuild_native:
            (publish / name).write_bytes((source / name).read_bytes())
        return source, publish

    def run_cli(self, publish, *options):
        return subprocess.run(
            [sys.executable, str(SCRIPT), str(publish), "--rid", publish.name,
             "--native-root", str(self.root / "native assets"), *options],
            capture_output=True, text=True, check=False,
        )

    def test_stage_and_verify_all_rids(self):
        windows = (
            ("OpenRevelare.exe", "OpenRevelare.Raw.Native.dll"),
            ("lcms2.dll", "lcms2.manifest.json", "OpenRevelare.Presentation.Win32.Native.dll",
             "OpenRevelare.Presentation.Win32.Native.manifest.json"),
            (),
        )
        linux = (
            ("OpenRevelare", "libOpenRevelare.Raw.Native.so"),
            ("liblcms2.so.2", "liblcms2.so", "lcms2.manifest.json"),
            (),
        )
        macos = (
            ("OpenRevelare", "libOpenRevelare.Raw.Native.dylib"),
            ("lcms2.manifest.json",),
            MAC_DYLIBS,
        )
        for rid, layout in (("win-x64", windows), ("linux-x64", linux),
                            ("osx-arm64", macos), ("osx-x64", macos)):
            with self.subTest(rid=rid):
                outputs, staged, msbuild_native = layout
                source, publish = self.make_layout(rid, *layout)
                result = self.run_cli(publish)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn(f"OK: {rid}", result.stdout)
                self.assertEqual({path.name for path in publish.iterdir()},
                                 set(outputs + staged + msbuild_native))
                for name in staged + msbuild_native:
                    self.assertEqual((publish / name).read_bytes(), (source / name).read_bytes())
                if rid == "linux-x64" and os.name == "posix":
                    for name in staged:
                        mode = 0o644 if name.endswith(".json") else 0o755
                        self.assertEqual(stat.S_IMODE((publish / name).stat().st_mode), mode)
                result = self.run_cli(publish, "--verify-only")
                self.assertEqual(result.returncode, 0, result.stderr)

    def test_verify_only_leaves_missing_files_absent(self):
        _, publish = self.make_layout(
            "linux-x64", ("OpenRevelare", "libOpenRevelare.Raw.Native.so"),
            ("liblcms2.so.2", "liblcms2.so", "lcms2.manifest.json"),
        )
        before = set(publish.iterdir())
        result = self.run_cli(publish, "--verify-only")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Missing file", result.stderr)
        self.assertIn("liblcms2.so.2", result.stderr)
        self.assertEqual(set(publish.iterdir()), before)

    def test_verify_only_detects_hash_mismatch_and_accepts_resigned_dylib_with_skip_hash(self):
        source, publish = self.make_layout(
            "osx-arm64", ("OpenRevelare", "libOpenRevelare.Raw.Native.dylib"),
            ("lcms2.manifest.json",), MAC_DYLIBS,
        )
        (publish / "lcms2.manifest.json").write_bytes((source / "lcms2.manifest.json").read_bytes())
        signed = publish / MAC_DYLIBS[-1]
        signed.write_bytes(b"ad-hoc signed")
        result = self.run_cli(publish, "--verify-only")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("SHA-256 mismatch", result.stderr)
        self.assertIn(signed.name, result.stderr)

        (source / signed.name).unlink()
        result = self.run_cli(publish, "--verify-only", "--skip-hash")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(signed.read_bytes(), b"ad-hoc signed")

    def test_macos_stage_requires_dylibs_from_msbuild(self):
        source, publish = self.make_layout(
            "osx-x64", ("OpenRevelare", "libOpenRevelare.Raw.Native.dylib"),
            ("lcms2.manifest.json",), MAC_DYLIBS,
        )
        for name in MAC_DYLIBS:
            with self.subTest(missing=name):
                destination = publish / name
                destination.unlink()
                result = self.run_cli(publish)
                self.assertNotEqual(result.returncode, 0)
                self.assertIn(f"Missing file: {destination}", result.stderr)
                self.assertFalse(destination.exists())
                destination.write_bytes((source / name).read_bytes())

    def test_skip_hash_still_rejects_empty_files(self):
        _, publish = self.make_layout("win-x64", ("OpenRevelare.exe",), ())
        empty = publish / "OpenRevelare.Raw.Native.dll"
        empty.touch()
        result = self.run_cli(publish, "--verify-only", "--skip-hash")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn(f"Empty file: {empty}", result.stderr)


if __name__ == "__main__":
    unittest.main()
