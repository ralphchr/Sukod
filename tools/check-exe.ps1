# Starts the released program twice from a new folder with spaces in its path, and closes its window again.
# Fails when no window shows up, when the program doesn't end by itself, or when it leaves files next to it.
# Usage: powershell -File tools/check-exe.ps1 <Sukod.exe>
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'

$folder = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) "Sukod check $([Guid]::NewGuid().ToString('N'))\a folder")
$copy = Join-Path $folder.FullName 'Sukod.exe'
Copy-Item $Exe $copy
# the native libraries are unpacked here at the first start, and normally in a folder of the user
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $folder.Parent.FullName 'unpacked'

foreach ($start in 'first', 'second') {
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
    $ready = $clock.ElapsedMilliseconds
    $title = $program.MainWindowTitle
    $null = $program.CloseMainWindow()
    if (-not $program.WaitForExit(20000)) { $program.Kill(); throw "The $start start didn't end after its window was closed." }
    if ($program.ExitCode -ne 0) { throw "The $start start ended with code $($program.ExitCode)." }
    "$start start: window '$title' after $shown ms, ready after $ready ms"
}

$left = @(Get-ChildItem $folder.FullName -Recurse -Force)
if ($left.Count -ne 1) { throw "Files were left next to the program: $($left.Name -join ', ')" }
Remove-Item -Recurse -Force $folder.Parent.FullName
