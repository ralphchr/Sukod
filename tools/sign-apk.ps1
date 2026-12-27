# Signs artifacts\Sukod-unsigned.apk and prints the SHA-256 sums of the files to publish.
# apksigner asks for the password itself, so it never gets into a command, a file or this script.
# Usage: powershell -ExecutionPolicy Bypass -File tools\sign-apk.ps1 <key file>
#
# The files come from a run on main that was started by hand, never from a pull request, which anyone can open:
#   gh workflow run release.yml --ref main
# and when it is done:
#   $run = gh run list --workflow release.yml --branch main --event workflow_dispatch --status success --limit 1 --json databaseId --jq '.[0].databaseId'
#   gh run download $run -n Sukod-windows -D artifacts
#   gh run download $run -n Sukod-android-unsigned -D artifacts
#
# The key is made once and then used for every version, because Android only updates an app with the same key.
# Keep it outside this folder, with a copy in a second safe place. The name in it can be seen by everyone.
#   keytool -genkeypair -keystore "$HOME\sukod-release.keystore" -alias sukod -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=ralphchr"
param([Parameter(Mandatory)][string]$KeyFile)
$ErrorActionPreference = 'Stop'

function Invoke-Tool([string]$Name) {
    & (Join-Path $tools.FullName $Name) @args
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with code $LASTEXITCODE." }
}

$root = Split-Path $PSScriptRoot
$key = (Resolve-Path $KeyFile).Path
if ($key.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep the key file outside this folder, where it can never be published.' }
$tools = Get-ChildItem "$env:LOCALAPPDATA\Android\Sdk\build-tools" | Sort-Object { [version]($_.Name -replace '-.*') } | Select-Object -Last 1
$aligned = "$root\artifacts\Sukod-aligned.apk"
$apk = "$root\artifacts\Sukod.apk"

Invoke-Tool zipalign.exe -P 16 -f 4 "$root\artifacts\Sukod-unsigned.apk" $aligned
try { Invoke-Tool apksigner.bat sign --ks $key --v4-signing-enabled false --out $apk $aligned }
finally { Remove-Item $aligned }
Invoke-Tool zipalign.exe -c -P 16 4 $apk
Invoke-Tool apksigner.bat verify --print-certs $apk

Get-Item "$root\artifacts\Sukod.exe", $apk -ErrorAction SilentlyContinue |
    ForEach-Object { "$((Get-FileHash $_.FullName).Hash.ToLower())  $($_.Name)" }
