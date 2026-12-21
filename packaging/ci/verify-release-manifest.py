#!/usr/bin/env python3
"""Validate the release asset contract or check a staged application payload."""

import argparse
import json
from pathlib import Path, PurePosixPath, PureWindowsPath
import runpy


HERE = Path(__file__).resolve().parent
MANIFEST = HERE / "release-assets-manifest.json"
RIDS = {"win-x64", "linux-x64", "osx-arm64", "osx-x64"}


def paths(items, label, *, basenames=False):
    if not isinstance(items, list) or not items:
        raise ValueError(f"{label} must be a non-empty list")
    for value in items:
        if (not isinstance(value, str) or not value or "\\" in value or ":" in value
                or "\0" in value or PurePosixPath(value).is_absolute()
                or PureWindowsPath(value).anchor or any(part in {"", ".", ".."} for part in value.split("/"))
                or (basenames and "/" in value)):
            raise ValueError(f"{label} contains an invalid relative path: {value!r}")
    if len({value.casefold() for value in items}) != len(items):
        raise ValueError(f"{label} contains duplicate paths")
    return set(items)


def check_schema(manifest, staged_assets):
    if not isinstance(manifest, dict) or set(manifest) != {"common_required", "forbidden_basenames", "rids"}:
        raise ValueError("Manifest must define common_required, forbidden_basenames and rids")
    common = paths(manifest["common_required"], "common_required")
    forbidden = paths(manifest["forbidden_basenames"], "forbidden_basenames", basenames=True)
    forbidden = {name.casefold() for name in forbidden}
    rids = manifest["rids"]
    if not isinstance(rids, dict) or set(rids) != RIDS:
        raise ValueError(f"Manifest RIDs must be exactly: {', '.join(sorted(RIDS))}")
    if set(staged_assets) != RIDS:
        raise ValueError("stage-native.py ASSETS and manifest RIDs differ")
    for rid, entry in sorted(rids.items()):
        if not isinstance(entry, dict) or set(entry) != {"required", "any_of"}:
            raise ValueError(f"{rid} must define required and any_of")
        required = common | paths(entry["required"], f"{rid}.required")
        choices = entry["any_of"]
        if not isinstance(choices, list) or not choices:
            raise ValueError(f"{rid}.any_of must be a non-empty list of path lists")
        alternatives = set()
        for index, group in enumerate(choices):
            alternatives.update(paths(group, f"{rid}.any_of[{index}]"))
        conflicts = sorted(name for name in required | alternatives
                           if PurePosixPath(name).name.casefold() in forbidden)
        if conflicts:
            raise ValueError(f"{rid} includes forbidden assets: {', '.join(conflicts)}")
        staged = {path for group in staged_assets[rid] for path in group}
        if staged - required:
            raise ValueError(f"{rid} missing required stage-native.py assets: {', '.join(sorted(staged - required))}")


def nonempty_file(path):
    return path.is_file() and path.stat().st_size > 0


def verify_payload(payload, rid, manifest):
    if not payload.is_dir():
        raise ValueError(f"Missing application payload: {payload}")
    entry = manifest["rids"][rid]
    failures = []
    for relative in manifest["common_required"] + entry["required"]:
        if not nonempty_file(payload / relative):
            failures.append(f"Missing, empty or non-regular required file: {relative}")
    for group in entry["any_of"]:
        if not any(nonempty_file(payload / relative) for relative in group):
            failures.append(f"Missing non-empty file from any_of group: {' or '.join(group)}")
    forbidden = {name.casefold() for name in manifest["forbidden_basenames"]}
    for path in sorted(payload.rglob("*")):
        if path.name.casefold() in forbidden:
            failures.append(f"Forbidden payload entry: {path.relative_to(payload).as_posix()}")
    if failures:
        raise ValueError("\n".join(failures))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("payload", nargs="?", type=Path)
    parser.add_argument("--rid", choices=sorted(RIDS))
    parser.add_argument("--check-schema", action="store_true")
    args = parser.parse_args()
    if args.check_schema:
        if args.payload is not None or args.rid is not None:
            parser.error("--check-schema does not take a payload or RID")
    elif args.payload is None or args.rid is None:
        parser.error("pass --check-schema or a payload directory with --rid")

    try:
        manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
        staged_assets = runpy.run_path(str(HERE / "stage-native.py"))["ASSETS"]
        check_schema(manifest, staged_assets)
        if args.check_schema:
            print("Release manifest schema OK (4 RIDs, including all stage-native.py assets)")
        else:
            verify_payload(args.payload, args.rid, manifest)
            print(f"Release manifest OK ({args.rid}): {args.payload}")
    except (OSError, ValueError) as error:
        parser.exit(1, f"Release manifest check failed: {error}\n")


if __name__ == "__main__":
    main()
