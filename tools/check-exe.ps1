# Starts the released program from a new folder with spaces in its path, and closes its window again, three times.
# Before the last start it changes one of the libraries that Sukod unpacked, which must not be loaded then.
# Fails when no window shows up, when the program doesn't end by itself, when .NET unpacks anything, when a library
# comes from the wrong folder, or when files are left next to the program.
# Usage: powershell -File tools/check-exe.ps1 <Sukod.exe>
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'

$folder = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "Sukod check $([Guid]::NewGuid().ToString('N'))\a folder")
$copy = Join-Path $folder.FullName 'Sukod.exe'
Copy-Item $Exe $copy
# where .NET would unpack libraries, which any other program could change there
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $folder.Parent.FullName 'unpacked'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')
$expected = Join-Path $(if ($isAdmin) { $env:ProgramFiles } else { $env:LOCALAPPDATA }) 'Sukod'
$names = 'av_libglesv2.dll', 'libHarfBuzzSharp.dll', 'libSkiaSharp.dll'

foreach ($start in 'first', 'second', 'third') {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $program = Start-Process $copy -WorkingDirectory $folder.FullName -PassThru
    # without this, the exit code is never known
    $null = $program.Handle
    while ($program.MainWindowHandle -eq 0) {
        if ($program.HasExited) { throw "The $start start ended with code $($program.ExitCode) and no window." }
        if ($clock.Elapsed.TotalSeconds -gt 90) { $program.Kill(); throw "The $start start showed no window for 90 seconds." }
        Start-Sleep -Milliseconds 20
        $program.Refresh()
    }
    $shown = $clock.ElapsedMilliseconds
    # true once the window handles its first messages, so its content is there
    if (-not $program.WaitForInputIdle(30000)) { $program.Kill(); throw "The $start start showed a window that doesn't answer." }
    $title = $program.MainWindowTitle
    $loaded = @($program.Modules | Where-Object { $names -contains $_.ModuleName })
    $null = $program.CloseMainWindow()
    if (-not $program.WaitForExit(20000)) { $program.Kill(); throw "The $start start didn't end after its window was closed." }
    if ($program.ExitCode -ne 0) { throw "The $start start ended with code $($program.ExitCode)." }
    if ($loaded.Count -ne 3 -or @($loaded | Where-Object { $_.FileName -notlike "$expected\*" })) {
        throw "The $start start loaded: $($loaded.FileName -join ', ')"
    }
    "$start start: window '$title' after $shown ms, libraries from $(if ($isAdmin) { 'Program Files' } else { 'the data folder' })"

    $skia = ($loaded | Where-Object ModuleName -eq 'libSkiaSharp.dll').FileName
    $hash = (Get-FileHash $skia).Hash
    if ($start -eq 'first') { $right = $hash }
    # this one is written new by the next start
    if ($start -eq 'second') { [IO.File]::WriteAllBytes($skia, [IO.File]::ReadAllBytes($skia) + [byte]0) }
    if ($hash -ne $right) { throw "The $start start loaded a library that was changed." }
}

if (Test-Path $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR) { throw '.NET unpacked files.' }
$left = @(Get-ChildItem $folder.FullName -Recurse -Force)
if ($left.Count -ne 1) { throw "Files were left next to the program: $($left.Name -join ', ')" }
Remove-Item -Recurse -Force $folder.Parent.FullName
