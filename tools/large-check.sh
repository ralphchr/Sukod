#!/usr/bin/env bash
# Exact results, time, memory and cancel time on a million files: large-check.sh <folder> [files] [files for duplicates]
# Only reads files that LargeScanTests made there before. It never makes, changes or deletes any in that folder.
set -euo pipefail
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 AVALONIA_TELEMETRY_OPTOUT=1

folder=${1:?usage: large-check.sh <folder> [files] [files for duplicates]}
files=${2:-1000000}
duplicates=${3:-100001}
for count in "$files" "$duplicates"; do
    [ -f "$folder/files-$count.complete" ] || { echo "$folder has no complete files-$count, LargeScanTests.cs says how to make it"; exit 1; }
done
# another test run would slow this one down
lock=${TEMP:-/tmp}/sukod-tests.lock
mkdir "$lock" 2>/dev/null || { echo "another test run is going on, or was stopped and left $lock"; exit 1; }
trap 'rmdir "$lock"' EXIT

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
dotnet build "$(cygpath -w "$root/tests/Sukod.Tests")" -c Release -v quiet --disable-build-servers

# each check has its own process, because the peak of its memory counts from the start
check() {
    echo "== $2, $1 files"
    SUKOD_BENCH_DIR=$(cygpath -w "$folder") SUKOD_BENCH_FILES=$1 \
        "$root/tests/Sukod.Tests/bin/Release/net10.0-windows/Sukod.Tests.exe" --explicit only \
        --filter-method "Sukod.Tests.LargeScanTests.$2" --show-live-output on --no-progress --no-ansi |
        sed -E 's/^OUTPUT: \[[^]]*\] //; /^\s*$|^OUTPUT|^Test run summary|^  (total|failed|succeeded|skipped): |Files are in/d'
}
start=$SECONDS
check "$files" A_large_tree_is_scanned_exactly
check "$files" A_large_tree_is_exported_exactly
check "$duplicates" Duplicates_in_a_large_tree_are_found_exactly
echo "everything is exact, $((SECONDS - start)) s without the build"
