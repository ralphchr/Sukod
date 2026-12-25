#!/usr/bin/env bash
# Runs the on-device checks on an emulator: test-android.sh <serial>
# Only touches the app's own test folder in shared storage.
set -euo pipefail
export MSYS_NO_PATHCONV=1

serial=${1:?usage: test-android.sh <serial, for example emulator-5556>}
adb=${ADB:-${LOCALAPPDATA:-$HOME}/Android/Sdk/platform-tools/adb.exe}
app=io.github.ralphchr.sukod
folder=/storage/emulated/0/SukodDeviceTest
root=$(dirname "${BASH_SOURCE[0]}")/..
run() { "$adb" -s "$serial" "$@"; }

dotnet build "$root/src/Sukod.Android" -c Debug -p:EmbedAssembliesIntoApk=true
run install -r -g "$(cygpath -w "$root/src/Sukod.Android/bin/Debug/net10.0-android/$app-Signed.apk" 2>/dev/null \
    || echo "$root/src/Sukod.Android/bin/Debug/net10.0-android/$app-Signed.apk")" > /dev/null
run shell appops set $app MANAGE_EXTERNAL_STORAGE allow

trap 'run shell rm -rf $folder' EXIT
run shell "mkdir -p $folder/.hidden/deep $folder/plain $folder/empty && cd $folder && touch .nomedia .hidden/.nomedia \
    && echo one > .dotfile && echo two > 'plain/with space ' && echo three > .hidden/deep/日本語 \
    && head -c 1000000 /dev/zero > plain/big"

result=$(run shell am instrument -w -e folder $folder $app/$app.DeviceTests)
expected=$(run shell "cd $folder && echo files=\$(find . -type f -print0 | tr -dc '\\0' | wc -c) \
    folders=\$(find . -mindepth 1 -type d -print0 | tr -dc '\\0' | wc -c) \
    hidden=\$(find . -mindepth 1 -name '.*' -print0 | tr -dc '\\0' | wc -c) \
    size=\$(find . -type f -exec stat -c %s {} + | awk '{s+=\$1} END {print s}') \
    allocated=\$(find . -type f -exec stat -c %b {} + | awk '{s+=\$1} END {print s*512}')")
echo "$result"
echo "expected: $expected"
if [[ $result == *"passed=yes"* && $result == *"walk=$expected links=0 failed=0 blocked=0 otherissues=0 "* ]]; then
    echo passed
else
    echo failed
    exit 1
fi
