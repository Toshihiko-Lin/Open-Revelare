#!/usr/bin/env python3
"""Flag tracked files that cross the repository's large-asset review limits."""

import argparse
import json
from pathlib import Path
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[2]
BASELINE = Path("packaging/ci/large-assets-baseline.json")
MAX_UNLISTED_BYTES = 512 * 1024


def tracked_sizes(root, minimum_unlisted, allowlisted):
    listing = subprocess.check_output(["git", "ls-files", "--deduplicate", "--eol", "-z"], cwd=root)
    for entry in listing.decode("utf-8", errors="surrogateescape").split("\0"):
        if not entry:
            continue
        info, _, relative = entry.partition("\t")
        path = root / relative
        if path.is_symlink() or not path.is_file():
            continue
        size = path.stat().st_size
        if size < minimum_unlisted and relative not in allowlisted:
            continue
        # Compare Git-normalized text byte sizes so Windows CRLF checkouts use
        # the same ceilings as LF checkouts. Binary files retain exact sizes.
        index, worktree, attributes = info.split(maxsplit=2)
        if (index == "i/lf" and worktree in {"w/crlf", "w/mixed"}
                and attributes.strip() != "attr/-text"):
            size -= path.read_bytes().count(b"\r\n")
        yield relative, size


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Check tracked asset sizes (default)")
    mode.add_argument("--update-baseline", action="store_true", help="Regenerate asset ceilings for review")
    args = parser.parse_args()

    path = ROOT / BASELINE
    try:
        if args.update_baseline:
            baseline = {
                "max_unlisted_bytes": MAX_UNLISTED_BYTES,
                "files": {
                    name: {"max_bytes": size}
                    for name, size in tracked_sizes(ROOT, MAX_UNLISTED_BYTES, {})
                    if size >= MAX_UNLISTED_BYTES
                },
            }
            path.write_text(json.dumps(baseline, indent=2, sort_keys=True) + "\n",
                            encoding="utf-8", newline="\n")
            print(f"Updated {BASELINE.as_posix()}")
            return
        baseline = json.loads(path.read_text(encoding="utf-8"))
        threshold = baseline["max_unlisted_bytes"]
        allowlisted = baseline["files"]
        failures = []
        for name, size in tracked_sizes(ROOT, threshold, allowlisted):
            if name in allowlisted:
                ceiling = allowlisted[name]["max_bytes"]
                if size > ceiling:
                    failures.append(f"{name}: {size} bytes exceeds its {ceiling}-byte ceiling")
            elif size >= threshold:
                failures.append(f"{name}: {size} bytes meets or exceeds the {threshold}-byte review threshold")
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Could not check repository assets: {error}\n")

    if failures:
        for failure in sorted(failures):
            print(f"Large asset review required: {failure}", file=sys.stderr)
        parser.exit(1, "Reduce the asset size or regenerate the baseline with --update-baseline for review.\n")
    print(f"Repository asset sizes OK ({len(allowlisted)} allowlisted files)")


if __name__ == "__main__":
    main()
