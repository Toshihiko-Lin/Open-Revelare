import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().with_name("check-complexity-watermarks.py")
GUARD = runpy.run_path(str(SCRIPT))


class ComplexityWatermarkTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.baseline = self.root / GUARD["BASELINE"]
        self.baseline.parent.mkdir(parents=True)
        self.script = self.baseline.with_name(SCRIPT.name)
        shutil.copyfile(SCRIPT, self.script)

    def write_source(self, path, source):
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(source, encoding="utf-8")
        return file

    def run_guard(self, *args, script=None):
        return subprocess.run([sys.executable, str(script or self.script), *args],
                              capture_output=True, text=True)

    def scan(self):
        return GUARD["scan"](self.root, GUARD["DEFAULTS"]["excluded_files"])

    def test_merges_partial_types_and_counts_member_fields(self):
        first = '''namespace Photo.Editor;
[System.Obsolete]
public partial class Frame
{
    [Example(1, 2)] private int _width, _height;
    private const int Limit = 1;
    private event System.Action First, Second;
    internal int Total => 0;
    private int Rating { get; } = 1;
    private void Render() { int local = 1; }
    private class Nested { internal int _other; }
    internal static (int, int) _origin = (1, 2), _center;
    private string _caption = $"{string.Join(",", new[] { "}", "{" })}";
    private string _raw = """ private int ignored; { """;
    private Box<int, int> _box = Create<int, int>(), _fallback;
}
partial struct Vector { private int x; }
partial record class Snapshot(int Width);
partial record struct Range { internal int Start; }
'''
        second = """namespace Photo { namespace Editor {
partial class Frame { internal static int _instances; }
partial struct Vector { internal int y; }
partial record Snapshot { private int _height; }
partial record struct Range { private int _end; }
} }
namespace Another { partial class Frame { private int _separate; } }"""
        paths = ["src/Editor/A.cs", "src/Editor/B.cs"]
        self.write_source(paths[0], first)
        self.write_source(paths[1], second)
        types, files = self.scan()
        self.assertEqual(dict(zip(paths, (len(first.splitlines()), len(second.splitlines())))), files)
        self.assertEqual({"files": paths, "lines": sum(files.values()), "shared_fields": 9},
                         types["Photo.Editor.Frame"])
        for name, fields in (("Vector", 2), ("Snapshot", 1), ("Range", 2)):
            self.assertEqual(paths, types[f"Photo.Editor.{name}"]["files"])
            self.assertEqual(fields, types[f"Photo.Editor.{name}"]["shared_fields"])
        self.assertNotIn("Photo.Editor.Frame+Nested", types)
        self.assertEqual([paths[1]], types["Another.Frame"]["files"])

    def test_excludes_generated_camera_matrix_tests_and_build_outputs(self):
        for path in [*GUARD["DEFAULTS"]["excluded_files"], "src/Photo.Tests/Hidden.cs",
                     "src/Photo/bin/Debug/Hidden.cs", "src/Photo/obj/Debug/Hidden.cs"]:
            self.write_source(path, "class Hidden {}\n" + "\n" * 1500)
        self.assertEqual(({}, {}), self.scan())

    def test_tracked_type_rejects_one_more_line_or_field(self):
        part = self.write_source("src/Editor/Frame.cs",
                                 "partial class Frame { private int " +
                                 ", ".join(f"_f{i}" for i in range(36)) + "; }\n")
        self.write_source("src/Editor/Frame.Other.cs", "partial class Frame {}\n")
        updated = self.run_guard("--update-baseline")
        self.assertEqual(0, updated.returncode, updated.stderr)
        tracked = json.loads(self.baseline.read_text(encoding="utf-8"))["types"]
        self.assertEqual({"files": 2, "lines": 2, "shared_fields": 36}, tracked["Frame"])
        original = part.read_text(encoding="utf-8")
        for changed, message in ((original + "\n", "3 lines exceeds 2"),
                                 (original.replace("; }", ", _extra; }"), "37 shared_fields exceeds 36")):
            with self.subTest(message=message):
                part.write_text(changed, encoding="utf-8")
                checked = self.run_guard("--check")
                self.assertEqual(1, checked.returncode)
                self.assertIn(message, checked.stderr)

    def test_new_oversized_file_fails(self):
        self.assertEqual(0, self.run_guard("--update-baseline").returncode)
        self.write_source("src/Editor/Large.cs", "\n" * 1001)
        checked = self.run_guard()
        self.assertEqual(1, checked.returncode)
        self.assertIn("src/Editor/Large.cs: 1001 lines exceeds 1000", checked.stderr)

    def test_new_partial_type_can_cross_type_ceiling_without_crossing_file_ceiling(self):
        self.assertEqual(0, self.run_guard("--update-baseline").returncode)
        self.write_source("src/Editor/Frame.cs", "partial class Frame {}\n" + "\n" * 599)
        self.write_source("src/Editor/Frame.Other.cs", "partial class Frame {}\n" + "\n" * 600)
        checked = self.run_guard()
        self.assertEqual(1, checked.returncode)
        self.assertIn("Frame: 1201 lines exceeds 1200", checked.stderr)

    def test_tracked_file_rejects_one_more_line(self):
        path = "src/Editor/Large.cs"
        self.write_source(path, "\n" * 1001)
        self.assertEqual(0, self.run_guard("--update-baseline").returncode)
        self.write_source(path, "\n" * 1002)
        checked = self.run_guard()
        self.assertEqual(1, checked.returncode)
        self.assertIn(f"{path}: 1002 lines exceeds 1001", checked.stderr)

    def test_real_repository_passes(self):
        checked = self.run_guard(script=SCRIPT)
        self.assertEqual(0, checked.returncode, checked.stderr)


if __name__ == "__main__":
    unittest.main()
