from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


HERE = Path(__file__).resolve().parent
DOC_GUARD = HERE / "check-doc-links.py"


class DocumentationLinkTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.script = self.root / "packaging/ci" / DOC_GUARD.name
        self.script.parent.mkdir(parents=True)
        shutil.copyfile(DOC_GUARD, self.script)

    def write(self, relative, text=""):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
        return path

    def check(self):
        return subprocess.run([sys.executable, str(self.script)], capture_output=True, text=True)

    def test_valid_relative_links_and_directories(self):
        self.write("docs/nested/guide.md", "[source](../../src/Core/File.cs)\n[directory](../nested/)\n")
        self.write("src/Core/File.cs")
        checked = self.check()
        self.assertEqual(0, checked.returncode, checked.stderr)
        self.assertIn("Documentation links OK (1 files, 2 links checked)", checked.stdout)

    def test_anchor_fragments_and_external_urls(self):
        self.write("docs/guide.md", "\n".join([
            "[section](#heading)", "[file](other.md#heading)",
            "[web](https://example.com/missing.md)", "[web](http://example.com/missing.md)",
            "[email](mailto:someone@example.com)",
        ]))
        self.write("docs/other.md")
        checked = self.check()
        self.assertEqual(0, checked.returncode, checked.stderr)
        self.assertIn("2 files, 1 links checked", checked.stdout)

    def test_encoded_angle_and_parenthesized_targets_with_titles(self):
        self.write("docs/guide.md", "\n".join([
            '[encoded](a%20file.md "Title")', "[angle](<a file.md>)",
            "[parentheses](sample(one).md)", r"[escaped](sample\(one\).md)",
        ]))
        self.write("docs/a file.md")
        self.write("docs/sample(one).md")
        checked = self.check()
        self.assertEqual(0, checked.returncode, checked.stderr)
        self.assertIn("3 files, 4 links checked", checked.stdout)

    def test_broken_relative_links_report_each_file_line_and_target(self):
        self.write("docs/nested/guide.md", "Heading\n[broken](missing.cs#method)\n[also broken](../gone.md)\n")
        checked = self.check()
        self.assertEqual(1, checked.returncode)
        self.assertIn("docs/nested/guide.md:2 -> missing.cs#method", checked.stderr)
        self.assertIn("docs/nested/guide.md:3 -> ../gone.md", checked.stderr)

    def test_root_documentation_is_checked(self):
        for name in ("README.md", "README.zh-CN.md", "CONTRIBUTING.md", "RELEASE.md", "SECURITY.md"):
            with self.subTest(name=name):
                path = self.write(name, "[broken](missing.md)")
                checked = self.check()
                self.assertEqual(1, checked.returncode)
                self.assertIn(f"{name}:1 -> missing.md", checked.stderr)
                path.unlink()

    def test_valid_notice_paths_include_quoted_filenames_with_spaces(self):
        self.write("THIRD_PARTY_NOTICES.txt", 'See src/Core/File.cs, and "src/Core/a file.cube".\n')
        self.write("src/Core/File.cs")
        self.write("src/Core/a file.cube")
        checked = self.check()
        self.assertEqual(0, checked.returncode, checked.stderr)
        self.assertIn("1 files, 2 links checked", checked.stdout)

    def test_broken_notice_source_paths_are_reported(self):
        self.write("THIRD_PARTY_NOTICES.txt", 'Sources\nsrc/Core/Missing.cs and "src/Core/missing file.cube"\n')
        checked = self.check()
        self.assertEqual(1, checked.returncode)
        self.assertIn("THIRD_PARTY_NOTICES.txt:2 -> src/Core/Missing.cs", checked.stderr)
        self.assertIn("THIRD_PARTY_NOTICES.txt:2 -> src/Core/missing file.cube", checked.stderr)

    def test_notice_source_path_must_be_a_file(self):
        self.write("THIRD_PARTY_NOTICES.txt", "src/Core\n")
        (self.root / "src/Core").mkdir(parents=True)
        checked = self.check()
        self.assertEqual(1, checked.returncode)
        self.assertIn("THIRD_PARTY_NOTICES.txt:1 -> src/Core", checked.stderr)

    def test_target_outside_repository_is_reported(self):
        self.write("docs/guide.md", "[outside](../../packaging/ci/check-doc-links.py)")
        checked = self.check()
        self.assertEqual(1, checked.returncode)
        self.assertIn("docs/guide.md:1 -> ../../packaging/ci/check-doc-links.py", checked.stderr)


if __name__ == "__main__":
    unittest.main()
