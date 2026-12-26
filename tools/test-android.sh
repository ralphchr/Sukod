#!/usr/bin/env bash
# Runs the on-device checks on an emulator: test-android.sh <serial>
# Only touches the app's own test folder in shared storage and Android's virtual SD card.
set -euo pipefail
export MSYS_NO_PATHCONV=1

serial=${1:?usage: test-android.sh <serial, for example emulator-5556>}
[[ $serial == emulator-* ]] || { echo "only for emulators, because this formats a memory card"; exit 1; }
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

# creates the test files in a folder, runs the checks there and compares the totals with find and stat
check() {
    run shell "mkdir -p $1/.hidden/deep $1/plain $1/empty && cd $1 && touch .nomedia .hidden/.nomedia \
        && echo one > .dotfile && echo two > 'plain/with space ' && echo three > .hidden/deep/日本語 \
        && head -c 1000000 /dev/zero > plain/big"
    local result expected apps
    result=$(run shell am instrument -w -e folder $1 $app/$app.DeviceTests)
    expected=$(run shell "cd $1 && echo files=\$(find . -type f -print0 | tr -dc '\\0' | wc -c) \
        folders=\$(find . -mindepth 1 -type d -print0 | tr -dc '\\0' | wc -c) \
        hidden=\$(find . -mindepth 1 -name '.*' -print0 | tr -dc '\\0' | wc -c) \
        size=\$(find . -type f -exec stat -c %s {} + | awk '{s+=\$1} END {print s}') \
        allocated=\$(find . -type f -exec stat -c %b {} + | awk '{s+=\$1} END {print s*512}')")
    apps=$(run shell pm list packages | wc -l)
    echo "$result"
    echo "expected: $expected, apps=$apps missing=0"
    [[ $result == *"passed=yes"* && $result == *"walk=$expected links=0 failed=0 blocked=0 otherissues=0 "* \
        && $result == *"apps=$apps missing=0"* ]]
}

# Android's own virtual SD card. It is the only disk with the number 7, so no other one can get formatted. Its file system is exFAT where the emulator lets us format it, or else FAT.
insert_card() {
    run shell sm set-virtual-disk true
    disk=$(run shell 'until sm list-disks | grep disk:7,; do sleep 1; done' | tr -d '\r')
    run shell sm partition $disk public
    wait_for_card
    if run shell su 0 which mkfs.exfat > /dev/null 2>&1; then
        run shell sm unmount $volume
        run shell su 0 mkfs.exfat /dev/block/vold/$volume > /dev/null
        run shell sm mount $volume
        wait_for_card
    fi
}
wait_for_card() {
    read -r volume _ card <<< "$(run shell 'until sm list-volumes public | grep "public:7,.* mounted "; do sleep 1; done' | tr -d '\r')"
    run shell "until [ -d /storage/$card ]; do sleep 1; done"
}
numbers() { run shell "cd /storage/$card/SukodDeviceTest && stat -c '%i' plain plain/big" | tr '\r\n' '  '; }

trap 'run shell rm -rf $folder; run shell sm set-virtual-disk false' EXIT
failed=0
check $folder || failed=1

permissions deny
refused=$(run shell am instrument -w -e folder $folder -e permissions refused $app/$app.DeviceTests)
permissions allow
echo "without permissions: $refused"
[[ $refused == *"passed=yes"* ]] || failed=1

insert_card
echo "SD card: $(run shell su 0 grep media_rw/$card /proc/mounts | cut -d' ' -f3)"
check /storage/$card/SukodDeviceTest || failed=1
before=$(numbers)
run shell sm unmount $volume
run shell sm mount $volume
wait_for_card
echo "numbers of a folder and a file on the card: $before, after it was taken out and put back: $(numbers)"

[ $failed = 0 ] && echo passed || echo failed
exit $failed
