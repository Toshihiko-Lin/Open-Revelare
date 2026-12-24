#!/usr/bin/env python3
"""Check repository-relative documentation links and third-party source paths."""

import argparse
from pathlib import Path
import re
import sys
from urllib.parse import unquote, urlsplit


ROOT = Path(__file__).resolve().parents[2]
MARKDOWN_LINK = re.compile(
    r'\[[^\]\n]*\]\(\s*'
    r'(?:<(?P<angle>[^>\n]*)>|(?P<bare>(?:\\.|[^()\s\\]|\([^()\n]*\))*))'
    r'''(?:\s+(?:"[^"\n]*"|'[^'\n]*'|\([^\n)]*\)))?\s*\)'''
)
SOURCE_PATH = re.compile(
    r'["`](?P<quoted>src/[^"`\n]+)["`]|(?<![\w/])(?P<bare>src/[\w./-]+)'
)


def documentation_files(root):
    paths = set((root / "docs").rglob("*.md"))
    paths.update(root.glob("README*.md"))
    paths.update(root / name for name in ("CONTRIBUTING.md", "RELEASE.md", "SECURITY.md")
                 if (root / name).is_file())
    return sorted(paths)


def check_links(root):
    failures = []
    checked = 0
    paths = documentation_files(root)
    notices = root / "THIRD_PARTY_NOTICES.txt"
    if notices.is_file():
        paths.append(notices)
    for path in paths:
        source_paths = path == notices
        pattern = SOURCE_PATH if source_paths else MARKDOWN_LINK
        text = path.read_text(encoding="utf-8-sig")
        for match in pattern.finditer(text):
            if source_paths:
                target = (match["quoted"] or match["bare"]).rstrip(".,")
                destination = root / target
            else:
                target = match["angle"] or match["bare"] or ""
                url = urlsplit(target)
                if url.scheme or url.netloc or not url.path:
                    continue
                relative = re.sub(r"\\(.)", r"\1", unquote(url.path))
                destination = path.parent / relative
            checked += 1
            destination = destination.resolve()
            exists = destination.is_file() if source_paths else destination.exists()
            if not destination.is_relative_to(root) or not exists:
                line = text.count("\n", 0, match.start()) + 1
                failures.append(f"{path.relative_to(root).as_posix()}:{line} -> {target}")
    return len(paths), checked, failures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Check documentation links (default)")
    parser.parse_args()
    try:
        files, checked, failures = check_links(ROOT)
    except (OSError, ValueError) as error:
        parser.exit(1, f"Could not check documentation links: {error}\n")
    if failures:
        for failure in sorted(failures):
            print(failure, file=sys.stderr)
        parser.exit(1, "Documentation link check failed.\n")
    print(f"Documentation links OK ({files} files, {checked} links checked)")


if __name__ == "__main__":
    main()
