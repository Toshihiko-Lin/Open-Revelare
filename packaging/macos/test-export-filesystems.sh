#!/usr/bin/env bash
set -euo pipefail

if [[ "$(uname -s)" != Darwin ]]; then
    echo "Export filesystem tests require macOS." >&2
    exit 1
fi

cd "$(dirname "${BASH_SOURCE[0]}")/../.."

run_on_filesystem() (
    local label="$1" filesystem="$2" case_sensitive="$3"
    shift 3
    local workspace mount image dev="" mounted=false actual_case_sensitive=yes
    workspace="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/revelare-export.XXXXXXXX")"
    mount="$workspace/Export Destination"
    image="$workspace/test.dmg"
    trap 'if "$mounted"; then hdiutil detach "$mount" || exit 1; elif [[ -n "$dev" ]]; then hdiutil detach "$dev" || true; fi
          rm -f "$image"
          rmdir "$mount" "$workspace"' EXIT
    mkdir "$mount"

    echo "Testing exports on $label"
    if [[ "$filesystem" == "ExFAT" ]]; then
        # macOS 15 runners reject `hdiutil create -fs ExFAT` with EPERM; format a raw UDIF image directly
        # with an <=11-char ASCII volume label required by newfs_exfat.
        hdiutil create -size 256m -type UDIF -layout NONE "$@" "$image"
        dev="$(hdiutil attach -readwrite -nobrowse -nomount "$image" | awk 'NR==1 {print $1}')"
        /sbin/newfs_exfat -v REVELARE "$dev"
        hdiutil detach "$dev"
        dev=""
    else
        hdiutil create -size 256m -type UDIF -fs "$filesystem" -volname RevelareExportTest "$@" "$image"
    fi
    hdiutil attach -readwrite -nobrowse -noautoopen -mountpoint "$mount" "$image"
    mounted=true

    if ! /sbin/mount | /usr/bin/grep -F " on $(cd "$mount" && pwd -P) (" >/dev/null; then
        echo "Image is not mounted at $mount" >&2
        exit 1
    fi
    touch "$mount/CaseProbe"
    if [[ -e "$mount/caseprobe" ]]; then
        actual_case_sensitive=no
    fi
    if [[ "$actual_case_sensitive" != "$case_sensitive" ]]; then
        echo "Unexpected case sensitivity on $label" >&2
        exit 1
    fi

    OPENREVELARE_EXPORT_TEST_DIRECTORY="$mount" dotnet test src/OpenRevelare.Core.Tests/OpenRevelare.Core.Tests.csproj \
        -c Release --no-build --nologo --filter 'FullyQualifiedName~ExportFileTests|FullyQualifiedName~LinearDngTests'
)

run_on_filesystem APFS APFS no
run_on_filesystem "Case-sensitive APFS" "Case-sensitive APFS" yes
run_on_filesystem ExFAT ExFAT no
