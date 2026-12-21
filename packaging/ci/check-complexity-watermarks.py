#!/usr/bin/env python3
"""Check physical C# file and merged-type complexity against review watermarks."""

import argparse
from collections import defaultdict
import json
import os
from pathlib import Path
import re
import sys


ROOT = Path(__file__).resolve().parents[2]
BASELINE = Path("packaging/ci/complexity-watermarks.json")
DEFAULTS = {
    "default_type_max_lines": 1200,
    "default_file_max_lines": 1000,
    "default_shared_fields_max": 35,
    "excluded_files": ["src/OpenRevelare.Core/Input/Raw/CameraMatrixFallback.cs"],
}
IDENTIFIER = r"@?[^\W\d]\w*"
TOKEN = re.compile(
    r'(?P<ignored>\s+|//[^\n]*|/\*[\s\S]*?\*/|(?m:^[ \t]*\#[^\n]*))'
    r'|(?P<literal>\$*(?P<quotes>"{3,})[\s\S]*?(?P=quotes)|@"(?:""|[^"])*"'
    r"""|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')"""
    r'|(?P<interpolation>\$@"|@\$"|\$")'
    rf'|{IDENTIFIER}|=>|==|::|[^\s]'
)
MODIFIERS = set("""
    public protected internal private file static abstract sealed partial
    readonly volatile unsafe new const fixed ref required virtual override
    async extern
""".split())
TYPE_KINDS = {"class", "struct", "record", "interface"}
GROUPS = {"(": ")", "[": "]", "{": "}"}


def tokens(source):
    def interpolation_end(start):
        verbatim = "@" in source[start.start():start.end()]
        cursor = start.end()
        depth = 0
        while cursor < len(source):
            char = source[cursor]
            if depth:
                match = TOKEN.match(source, cursor)
                cursor = interpolation_end(match) if match["interpolation"] else match.end()
                if match[0] == "{":
                    depth += 1
                elif match[0] == "}":
                    depth -= 1
            elif source.startswith(("{{", "}}"), cursor):
                cursor += 2
            elif char == "{":
                depth = 1
                cursor += 1
            elif (verbatim and source.startswith('""', cursor)) or (not verbatim and char == "\\"):
                cursor += 2
            elif char == '"':
                return cursor + 1
            else:
                cursor += 1
        return cursor

    cursor = 0
    while cursor < len(source):
        match = TOKEN.match(source, cursor)
        cursor = match.end()
        if match["interpolation"]:
            cursor = interpolation_end(match)
            yield '""'
        elif match["literal"]:
            yield '""'
        elif not match["ignored"]:
            yield match[0]


class Declarations:
    """Scan declaration scopes and treat method bodies and expressions as opaque."""

    def __init__(self, source):
        self.tokens = list(tokens(source))
        self.ends = {}
        stack = []
        for index, token in enumerate(self.tokens):
            if token in GROUPS:
                stack.append((index, GROUPS[token]))
            elif stack and token == stack[-1][1]:
                start, _ = stack.pop()
                self.ends[start] = index

    def member_end(self, start, end):
        initialized = False
        while start < end:
            token = self.tokens[start]
            if token == ";" or (token == "{" and not initialized):
                break
            if token in {"=", "=>"}:
                initialized = True
            start = self.ends.get(start, start) + 1
        return start

    def angle_end(self, start, end):
        depth = 0
        for index in range(start, end):
            token = self.tokens[index]
            if token == "<":
                depth += 1
            elif token == ">":
                depth -= 1
                if depth == 0:
                    return index + 1
            elif token in {"=", "=>", "{", ";"}:
                break
        return start

    def field_count(self, start, end):
        # Consume the field type before looking for declarator names. Tuple and
        # array ranks contain commas that are unrelated to field count.
        cursor = start
        if self.tokens[cursor:cursor + 2] == ["delegate", "*"]:
            cursor += 2
            if self.tokens[cursor] in {"managed", "unmanaged"}:
                cursor += 1
                if self.tokens[cursor] == "[":
                    cursor = self.ends.get(cursor, cursor) + 1
        elif self.tokens[cursor] == "(":
            cursor = self.ends.get(cursor, cursor) + 1
        elif re.fullmatch(IDENTIFIER, self.tokens[cursor]):
            cursor += 1
        else:
            return 0
        while cursor < end:
            token = self.tokens[cursor]
            if token == "<":
                after = self.angle_end(cursor, end)
                if after == cursor:
                    return 0
                cursor = after
            elif token in {".", "::"}:
                cursor += 2
            elif token == "[":
                cursor = self.ends.get(cursor, cursor) + 1
            elif token in {"?", "*"}:
                cursor += 1
            else:
                break
        if cursor >= end or not re.fullmatch(IDENTIFIER, self.tokens[cursor]):
            return 0
        cursor += 1
        if cursor < end and self.tokens[cursor] not in {"=", ",", "["}:
            return 0

        count = 1
        while cursor < end:
            token = self.tokens[cursor]
            if token == "<":
                after = self.angle_end(cursor, end)
                if after > cursor and self.tokens[after] in {"(", ")", ".", "[", "]", ",", ";", "?"}:
                    cursor = after
                    continue
            if token == ",":
                count += 1
            cursor = self.ends.get(cursor, cursor) + 1
        return count

    def scope(self, start, end, namespace="", parents=()):
        fields = 0
        nested = []
        while start < end:
            stop = self.member_end(start, end)
            after = self.ends.get(stop, stop) + 1
            head = start
            modifiers = set()
            while head < stop:
                token = self.tokens[head]
                if token == "[":
                    head = self.ends.get(head, head) + 1
                elif token in MODIFIERS:
                    modifiers.add(token)
                    head += 1
                else:
                    break
            if head < stop:
                kind = self.tokens[head]
                if kind == "namespace" and not parents and stop < end:
                    suffix = "".join(token.lstrip("@") for token in self.tokens[head + 1:stop])
                    name = f"{namespace}.{suffix}" if namespace else suffix
                    if self.tokens[stop] == ";":
                        namespace = name
                    elif after > stop + 1:
                        nested.extend(self.scope(stop + 1, after - 1, name)[1])
                elif kind in TYPE_KINDS:
                    name_at = head + 1
                    if kind == "record" and self.tokens[name_at] in {"class", "struct"}:
                        name_at += 1
                    if name_at < stop and re.fullmatch(IDENTIFIER, self.tokens[name_at]):
                        names = (*parents, self.tokens[name_at].lstrip("@"))
                        member_count, children = (0, [])
                        if after > stop + 1:
                            member_count, children = self.scope(stop + 1, after - 1, namespace, names)
                        if kind != "interface" and not parents:
                            nested.append(((namespace, names[0]), member_count))
                elif (parents and stop < end and self.tokens[stop] == ";"
                      and modifiers & {"private", "internal"}
                      and "const" not in modifiers and kind != "event"):
                    fields += self.field_count(head, stop)
            start = after
        return fields, nested


def scan(root, excluded_files):
    file_lines = {}
    type_fields = defaultdict(dict)
    excluded = set(excluded_files)
    for directory, subdirs, filenames in os.walk(root / "src"):
        folder = Path(directory)
        subdirs[:] = [
            name for name in subdirs
            if name not in {"bin", "obj"} and not (folder == root / "src" and name.endswith("Tests"))
        ]
        for filename in filenames:
            path = folder / filename
            relative = path.relative_to(root).as_posix()
            if path.suffix != ".cs" or relative in excluded:
                continue
            source = path.read_text(encoding="utf-8-sig")
            file_lines[relative] = source.count("\n") + bool(source and not source.endswith("\n"))
            declarations = Declarations(source)
            for (namespace, name), fields in declarations.scope(0, len(declarations.tokens))[1]:
                qualified = f"{namespace}.{name}" if namespace else name
                parts = type_fields[qualified]
                parts[relative] = parts.get(relative, 0) + fields
    return {
        name: {
            "files": sorted(parts),
            "lines": sum(file_lines[path] for path in parts),
            "shared_fields": sum(parts.values()),
        }
        for name, parts in type_fields.items()
    }, file_lines


def make_baseline(types, files):
    return {
        **DEFAULTS,
        "types": {
            name: {**metrics, "files": len(metrics["files"])}
            for name, metrics in types.items()
            if metrics["lines"] > DEFAULTS["default_type_max_lines"]
            or metrics["shared_fields"] > DEFAULTS["default_shared_fields_max"]
        },
        "files": {
            path: lines for path, lines in files.items() if lines > DEFAULTS["default_file_max_lines"]
        },
    }


def violations(types, files, baseline):
    for name, metrics in sorted(types.items()):
        ceilings = baseline["types"].get(name, {
            "lines": baseline["default_type_max_lines"],
            "shared_fields": baseline["default_shared_fields_max"],
        })
        for metric in ("lines", "shared_fields"):
            if metrics[metric] > ceilings[metric]:
                paths = ", ".join(metrics["files"])
                yield f"{name}: {metrics[metric]} {metric} exceeds {ceilings[metric]} ({paths})"
    for path, lines in sorted(files.items()):
        ceiling = baseline["files"].get(path, baseline["default_file_max_lines"])
        if lines > ceiling:
            yield f"{path}: {lines} lines exceeds {ceiling}"


def report(types, files):
    print(f"{'LINES':>6} {'FILES':>5} {'FIELDS':>6}  TYPE")
    for name, metrics in sorted(types.items(), key=lambda item: (-item[1]["lines"], item[0]))[:15]:
        print(f"{metrics['lines']:6} {len(metrics['files']):5} {metrics['shared_fields']:6}  {name}")
    print(f"\n{'LINES':>6}  FILE")
    for path, lines in sorted(files.items(), key=lambda item: (-item[1], item[0]))[:10]:
        print(f"{lines:6}  {path}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Check current watermarks (default)")
    mode.add_argument("--report", action="store_true", help="Show the largest types and files")
    mode.add_argument("--update-baseline", action="store_true", help="Regenerate watermarks for review")
    args = parser.parse_args()

    path = ROOT / BASELINE
    baseline = DEFAULTS if args.update_baseline else json.loads(path.read_text(encoding="utf-8"))
    types, files = scan(ROOT, baseline["excluded_files"])
    if args.update_baseline:
        path.write_text(json.dumps(make_baseline(types, files), indent=2, sort_keys=True) + "\n",
                        encoding="utf-8", newline="\n")
        print(f"Updated {BASELINE.as_posix()}")
    elif args.report:
        report(types, files)
    else:
        failures = list(violations(types, files, baseline))
        if failures:
            for failure in failures:
                print(f"Complexity watermark exceeded: {failure}", file=sys.stderr)
            parser.exit(1, "Reduce complexity or regenerate the baseline with --update-baseline for review.\n")
        print(f"Complexity watermarks OK ({len(types)} types, {len(files)} files)")


if __name__ == "__main__":
    main()
