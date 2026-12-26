using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Sukod.Core;
using static Sukod.Windows.Native;

namespace Sukod.Windows;

public sealed class WindowsPlatform(string? startupScanPath) : IPlatform
{
    private const string ScanArgument = "--scan";

    /// <summary>Tests must not open the real approval prompt.</summary>
    internal Func<ProcessStartInfo, Process?> Start { get; init; } = Process.Start;

    public string? StartupScanPath { get; } = startupScanPath;

    public IFileRemover Remover { get; } = new WindowsRemover();

    public ProtectedPaths ProtectedPaths { get; } = FindProtectedPaths();

    public IReadOnlyList<string> SyncedFolders =>
        FindSyncedFolders(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");

    public AccessState? AppUsageState => null;

    public string DataFolder => Directory.CreateDirectory(Path.Join(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sukod")).FullName;

    public static WindowsPlatform FromArguments(string[] args) => new(args is [ScanArgument, var path] ? path : null);

    public IReadOnlyList<AccessModeInfo> GetAccessModes()
    {
        var (state, explanation) =
            !Environment.IsPrivilegedProcess
                ? (AccessState.NeedsApproval,
                    "Restarts Sukod as administrator to read every folder, including system ones. Permissions are not changed.")
            : SetBackupPrivilege(true)
                ? (AccessState.Granted, "Reads every folder, including system ones. Permissions are not changed.")
                : (AccessState.Unavailable, "This administrator account may not read all folders.");
        return
        [
            new(AccessMode.Standard, "Limited", AccessState.Granted,
                "Finds everything your Windows account can read. Some system folders stay closed."),
            new(AccessMode.Full, "Full access", state, explanation),
        ];
    }

    public Task<AccessRequestResult> RequestAccessAsync(AccessMode mode, string? scanPath)
    {
        if (GetAccessModes().Any(known => known.Mode == mode && known.State == AccessState.Granted))
            return Task.FromResult(AccessRequestResult.Granted);
        // Windows shows its approval prompt inside this call, so it must not hold up the interface
        return Task.Run(() =>
        {
            try
            {
                using var elevated = Start(RestartInfo(scanPath));
                return AccessRequestResult.Restarting;
            }
            catch (Win32Exception)
            {
                // the user said no, or a policy did; either way the app goes on with what it can read
                return AccessRequestResult.Declined;
            }
        });
    }

    internal static ProcessStartInfo RestartInfo(string? scanPath) =>
        new(Environment.ProcessPath!, scanPath is null ? [] : [ScanArgument, scanPath])
        {
            UseShellExecute = true,
            Verb = "runas",
        };

    public IReadOnlyList<ScanLocation> GetLocations(AccessMode mode)
    {
        var locations = new List<ScanLocation>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.TrimEnd('\\');
            // asking an unreachable network drive for more would block for a long time
            if (drive.DriveType == DriveType.Network)
                locations.Add(new ScanLocation(drive.Name, $"Network drive ({letter})", LocationKind.Drive, null));
            else if (drive.IsReady)
                locations.Add(new ScanLocation(
                    drive.Name,
                    $"{(LabelOf(drive) is { Length: > 0 } label ? label : "Local disk")} ({letter})",
                    drive.DriveType == DriveType.Removable ? LocationKind.RemovableDrive : LocationKind.Drive,
                    GetUsage(drive.Name)));
        }

        return locations;
    }

    private static string? LabelOf(DriveInfo drive)
    {
        try
        {
            return drive.VolumeLabel;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // a drive can be unplugged at any moment
        }
    }

    public unsafe DriveUsage? GetUsage(string path)
    {
        var root = path.TrimEnd('\\') + '\\';
        var volume = stackalloc char[64];
        // this fails for anything but the root of a local volume, also for network and "subst" drives
        return GetVolumeNameForVolumeMountPoint(root, volume, 64) && GetDiskFreeSpaceEx(root, 0, out var total, out var free)
            ? new DriveUsage(total, free)
            : null;
    }

    public IFileLister CreateLister(AccessMode mode)
    {
        if (mode == AccessMode.Full && !(Environment.IsPrivilegedProcess && SetBackupPrivilege(true)))
            throw new InvalidOperationException("Full access was not granted.");
        return new WindowsLister();
    }

    public Task<AccessRequestResult> RequestAppUsageAsync() => throw new NotSupportedException();

    public Task<AppUsageList> GetAppUsageAsync(CancellationToken cancel) => throw new NotSupportedException();

    /// <summary>Lets this process read past folder permissions. False when the account doesn't have that right.</summary>
    internal static bool SetBackupPrivilege(bool enabled)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES, out var token))
            return false;
        using (token)
        {
            var change = new TOKEN_PRIVILEGES { Count = 1, Attributes = enabled ? SE_PRIVILEGE_ENABLED : 0 };
            // the second call also "succeeds" when nothing was changed, which only the last error tells
            return LookupPrivilegeValue(null, "SeBackupPrivilege", out change.Luid)
                && AdjustTokenPrivileges(token, false, change, 0, 0, 0)
                && Marshal.GetLastPInvokeError() != ERROR_NOT_ALL_ASSIGNED;
        }
    }

    /// <summary>
    /// The folders of all accounts on this PC, as each cloud service registered them with Windows. A service that doesn't
    /// register is not found.
    /// </summary>
    internal static IReadOnlyList<string> FindSyncedFolders(RegistryKey hive, string path)
    {
        var folders = new List<string>();
        Try(() =>
        {
            using var services = hive.OpenSubKey(path);
            foreach (var service in services?.GetSubKeyNames() ?? [])
            {
                // one unreadable service must not hide the others
                Try(() =>
                {
                    using var accounts = services!.OpenSubKey(service + @"\UserSyncRoots");
                    foreach (var account in accounts?.GetValueNames() ?? [])
                    {
                        if (accounts!.GetValue(account) is string { Length: > 0 } folder)
                            folders.Add(Path.TrimEndingDirectorySeparator(folder));
                    }
                });
            }
        });
        return folders;

        static void Try(Action read)
        {
            try
            {
                read();
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
            {
                // what was found so far still counts
            }
        }
    }

    private static ProtectedPaths FindProtectedPaths()
    {
        var windows = Path.GetDirectoryName(Environment.SystemDirectory)!;
        var systemDrive = Path.GetPathRoot(windows)!;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        List<string> folders = [windows, Path.Join(programs, "WindowsApps")];
        List<string> files = [];
        foreach (var root in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed).Select(drive => drive.Name))
        {
            folders.Add(root + "System Volume Information");
            files.AddRange([root + "pagefile.sys", root + "hiberfil.sys", root + "swapfile.sys"]);
            // the partition Windows starts from can have its own drive letter
            if (root != systemDrive && !File.Exists(root + "bootmgr") && !Directory.Exists(root + @"EFI\Microsoft\Boot"))
                continue;
            folders.AddRange([root + "Boot", root + "EFI", root + "Recovery", root + "$WinREAgent"]);
            files.AddRange([root + "bootmgr", root + "BOOTNXT"]);
        }

        return new ProtectedPaths(folders, files)
        {
            ProgramFolders =
            [
                systemDrive + "Program Files", systemDrive + "Program Files (x86)", systemDrive + "ProgramData",
                systemDrive + @"Users\*\AppData",
            ],
        };
    }
}
