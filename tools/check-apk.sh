#!/bin/sh
# Fails when an apk asks for anything new, or opens itself to other apps more than it has to.
# Usage: sh tools/check-apk.sh <file.apk>
set -eu
apk=$1
sdk=${ANDROID_HOME:-${LOCALAPPDATA:-}/Android/Sdk}
aapt2=$(ls -d "$sdk"/build-tools/*/aapt2* | sort -V | tail -1)
manifest=$("$aapt2" dump xmltree --file AndroidManifest.xml "$apk")

# one line for each permission that is asked for, and for each part that other apps can start
found=$(printf '%s\n' "$manifest" | awk '
    function value(line) { sub(/^[^=]*=/, "", line); sub(/ \(Raw: .*/, "", line); gsub(/"/, "", line); return line }
    function done_with() {
        sub(/^crc[0-9a-f]+\./, "", name)
        if (part ~ /^uses-permission/) print part, name
        if (part ~ /^(activity|activity-alias|service|receiver|provider)$/ && exported ~ /true|0xffffffff/)
            print "exported", part, name, permission
        part = ""
    }
    / E: / { done_with(); part = $2; name = exported = permission = "" }
    / A: / && part != "" {
        attribute = $2
        sub(/^http:\/\/schemas.android.com\/apk\/res\/android:/, "", attribute); sub(/[(=].*/, "", attribute)
        line = $0; sub(/^ *A: http:\/\/schemas.android.com\/apk\/res\/android:/, "", line)
        if (attribute == "name" && name == "") name = value(line)
        if (attribute == "exported") exported = value(line)
        if (attribute == "permission") permission = value(line)
    }
    END { done_with() }' | sed 's/ *$//' | LC_ALL=C sort)

expected='exported activity MainActivity
exported provider rikka.shizuku.ShizukuProvider android.permission.INTERACT_ACROSS_USERS_FULL
uses-permission android.permission.MANAGE_EXTERNAL_STORAGE
uses-permission android.permission.PACKAGE_USAGE_STATS
uses-permission android.permission.QUERY_ALL_PACKAGES
uses-permission io.github.ralphchr.sukod.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION
uses-permission moe.shizuku.manager.permission.API_V23'

if [ "$found" != "$expected" ]; then
    printf 'The apk differs from what is allowed.\n\nallowed:\n%s\n\nfound:\n%s\n' "$expected" "$found"
    exit 1
fi
if printf '%s\n' "$manifest" | grep -iE 'E: instrumentation|debuggable'; then
    echo "The apk contains test code or can be debugged."
    exit 1
fi
echo "The apk only asks for what it needs."
