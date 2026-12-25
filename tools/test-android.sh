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

cpu=$(run shell getprop ro.product.cpu.abi | tr -d '\r')
[ "$cpu" = x86_64 ] && cpu=android-x64 || cpu=android-arm64
dotnet build "$root/src/Sukod.Android" -c Debug -r $cpu -p:EmbedAssembliesIntoApk=true
run install -r -g "$(cygpath -w "$root/src/Sukod.Android/bin/Debug/net10.0-android/$cpu/$app-Signed.apk" 2>/dev/null \
    || echo "$root/src/Sukod.Android/bin/Debug/net10.0-android/$cpu/$app-Signed.apk")" > /dev/null
permissions() { run shell "appops set $app MANAGE_EXTERNAL_STORAGE $1 && appops set $app GET_USAGE_STATS $1"; }
permissions allow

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
apps=$(run shell pm list packages | wc -l)
permissions deny
refused=$(run shell am instrument -w -e folder $folder -e permissions refused $app/$app.DeviceTests)
permissions allow
echo "$result"
echo "expected: $expected, apps=$apps"
echo "without permissions: $refused"
if [[ $result == *"passed=yes"* && $result == *"walk=$expected links=0 failed=0 blocked=0 otherissues=0 "* \
    && $result == *"apps=$apps"* && $refused == *"passed=yes"* ]]; then
    echo passed
else
    echo failed
    exit 1
fi
