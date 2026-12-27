# Fetches the files to publish from GitHub, signs the APK, and prints the size and the SHA-256 sum of both files.
# apksigner asks for the password itself, so it never gets into a command, a file or this script.
# Usage: powershell -ExecutionPolicy Bypass -File tools\sign-apk.ps1 <key file>
#
# The files come from a run on the newest commit of main that was started by hand, never from a pull request, which
# anyone can open. Start one like this, and this script once it is done:
#   gh workflow run release.yml --ref main
#
# The key is made once and then used for every version, because Android only updates an app with the same key.
# Keep it outside this folder, with a copy in a second safe place. The name in it can be seen by everyone.
#   keytool -genkeypair -keystore "$HOME\sukod-release.keystore" -alias sukod -keyalg RSA -keysize 4096 -validity 10000 -dname "CN=ralphchr"
param([Parameter(Mandatory)][string]$KeyFile)
$ErrorActionPreference = 'Stop'

function Invoke-Tool([string]$Name) {
    & $Name @args
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with code $LASTEXITCODE." }
}

$root = Split-Path $PSScriptRoot
$key = (Resolve-Path $KeyFile).Path
if ($key.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep the key file outside this folder, where it can never be published.' }
$tools = (Get-ChildItem "$env:LOCALAPPDATA\Android\Sdk\build-tools" | Sort-Object { [version]($_.Name -replace '-.*') } | Select-Object -Last 1).FullName
Set-Location $root

$run = (Invoke-Tool gh run list --workflow release.yml --branch main --event workflow_dispatch --status success --limit 1 --json 'databaseId,headSha,url' |
    ConvertFrom-Json) | Select-Object -First 1
if (-not $run) { throw 'No successful run on main was started by hand yet: gh workflow run release.yml --ref main' }
$newest = (Invoke-Tool git ls-remote origin refs/heads/main) -replace '\s.*'
if ($run.headSha -ne $newest) { throw "The newest run built $($run.headSha), but main is at $newest now. Start a new one: gh workflow run release.yml --ref main" }
"Run:    $($run.url)"
"Commit: $($run.headSha)"

# always a new one, so that nothing that was already there can be signed
$folder = (New-Item -ItemType Directory "$root\artifacts\release-$($run.databaseId)-$(Get-Date -Format yyyyMMdd-HHmmss)").FullName
foreach ($name in 'Sukod-windows', 'Sukod-android-unsigned') { Invoke-Tool gh run download $run.databaseId --name $name --dir $folder }

$apk = "$folder\Sukod.apk"
Invoke-Tool $tools\zipalign.exe -P 16 4 "$folder\Sukod-unsigned.apk" "$folder\Sukod-aligned.apk"
Invoke-Tool $tools\apksigner.bat sign --ks $key --v4-signing-enabled false --out $apk "$folder\Sukod-aligned.apk"
Remove-Item "$folder\Sukod-unsigned.apk", "$folder\Sukod-aligned.apk"
Invoke-Tool $tools\zipalign.exe -c -P 16 4 $apk
Invoke-Tool $tools\apksigner.bat verify --print-certs $apk

foreach ($file in Get-Item "$folder\Sukod.exe", $apk) {
    ''
    $file.FullName
    "$($file.Length) bytes, SHA-256 $((Get-FileHash $file.FullName).Hash.ToLower())"
}
