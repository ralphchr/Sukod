#!/bin/sh
# Builds what is released into the artifacts folder, here and on GitHub in the same way.
# The apk has no release signature yet: tools/sign-apk.ps1 adds it.
# Usage: sh tools/build-release.sh windows|android
set -eu
cd "$(dirname "$0")/.."

publish() {
    # without the last two options, the folder that it was built in would be written into the files. A folder of its own,
    # because parts of an earlier build would be used again without these options.
    dotnet publish "src/Sukod.$1" -c Release -r "$2" --artifacts-path artifacts/build -o "artifacts/$1" \
        -p:ContinuousIntegrationBuild=true -p:DebugType=none
}

case ${1:-} in
windows)
    publish Windows win-x64
    mv artifacts/Windows/Sukod.exe artifacts/Sukod.exe
    ;;
android)
    # GitHub also has newer versions of Java, which .NET for Android doesn't support yet
    [ -z "${JAVA_HOME_21_X64:-}" ] || export JavaSdkDirectory="$JAVA_HOME_21_X64"
    publish Android android-arm64
    mv artifacts/Android/io.github.ralphchr.sukod.apk artifacts/Sukod-unsigned.apk
    # signed with the debug key, and must never be published
    rm artifacts/Android/io.github.ralphchr.sukod-Signed.apk
    sh tools/check-apk.sh artifacts/Sukod-unsigned.apk
    ;;
*) sed -n '2,4s/^# //p' "$0" && exit 2 ;;
esac
