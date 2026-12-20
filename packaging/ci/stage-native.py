"""Stage app-owned native assets and verify a publish directory."""

import argparse
import hashlib
import os
from pathlib import Path
import shutil
import stat


LCMS_MANIFEST = "lcms2.manifest.json"
MACOS = (
    ("OpenRevelare", "libOpenRevelare.Raw.Native.dylib"),
    (LCMS_MANIFEST,),
    # MSBuild must publish these dylibs. Check their hashes without staging them.
    ("liblcms2.2.dylib", "liblcms2.dylib", "libOpenRevelare.Presentation.MacOS.Native.dylib"),
)

# Each RID specifies publish outputs, files to stage and additional files to hash.
# Staged files are also checked for hash parity.
ASSETS = {
    "win-x64": (
        ("OpenRevelare.exe", "OpenRevelare.Raw.Native.dll"),
        ("lcms2.dll", LCMS_MANIFEST, "OpenRevelare.Presentation.Win32.Native.dll",
         "OpenRevelare.Presentation.Win32.Native.manifest.json"),
        (),
    ),
    "linux-x64": (
        ("OpenRevelare", "libOpenRevelare.Raw.Native.so"),
        ("liblcms2.so.2", "liblcms2.so", LCMS_MANIFEST),
        (),
    ),
    "osx-arm64": MACOS,
    "osx-x64": MACOS,
}


def require_file(path):
    try:
        info = path.stat()
    except FileNotFoundError:
        raise ValueError(f"Missing file: {path}") from None
    if not stat.S_ISREG(info.st_mode):
        raise ValueError(f"Expected a regular file: {path}")
    if info.st_size == 0:
        raise ValueError(f"Empty file: {path}")


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as file:
        for chunk in iter(lambda: file.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def stage_native(publish_dir, rid, native_root, verify_only, skip_hash):
    outputs, staged, additional_hashes = ASSETS[rid]
    source_dir = native_root / rid
    for name in outputs + additional_hashes:
        require_file(publish_dir / name)

    for name in staged:
        destination = publish_dir / name
        if not verify_only:
            source = source_dir / name
            require_file(source)
            shutil.copyfile(source, destination)
            if rid == "linux-x64" and os.name == "posix":
                destination.chmod(0o644 if name.endswith(".json") else 0o755)
        require_file(destination)

    if not skip_hash:
        for name in staged + additional_hashes:
            source = source_dir / name
            destination = publish_dir / name
            require_file(source)
            if sha256(destination) != sha256(source):
                raise ValueError(f"SHA-256 mismatch: {destination} differs from {source}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish_dir", type=Path)
    parser.add_argument("--rid", choices=ASSETS, required=True)
    parser.add_argument("--native-root", type=Path, default=Path("native"))
    parser.add_argument("--verify-only", action="store_true", help="Check files without copying")
    parser.add_argument("--skip-hash", action="store_true", help="Check presence and size only")
    args = parser.parse_args()

    try:
        stage_native(args.publish_dir, args.rid, args.native_root, args.verify_only, args.skip_hash)
    except (OSError, ValueError) as error:
        parser.exit(1, f"stage-native ({args.rid}): {error}\n")

    action = "verified" if args.verify_only else "staged and verified"
    checks = "presence and size" if args.skip_hash else "presence, size and SHA-256"
    print(f"OK: {args.rid} native assets {action} ({checks}) in {args.publish_dir}")


if __name__ == "__main__":
    main()
