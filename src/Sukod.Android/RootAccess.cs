using System.ComponentModel;
using System.Diagnostics;
using Android.Content;
using Android.OS;
using IO.Github.Ralphchr.Sukod;
using Sukod.Core;
using Sukod.Droid.Shell;
using Environment = System.Environment;
using Process = System.Diagnostics.Process;

namespace Sukod.Droid;

/// <summary>Starts the listing program as root, with the su command that the phone's root app provides.</summary>
internal sealed class RootAccess(Context context)
{
    /// <summary>
    /// Runs in the view of the system's first process. The su command can also start in the app's own view, in which
    /// Android hides the folders of other apps.
    /// </summary>
    private static readonly string Command =
        // MountTable needs to know which files the loop devices show
        "grep -sH '' /sys/block/loop*/loop/backing_file; ls -d /sys/block/dm-*/slaves/loop* 2>/dev/null\n"
        + $"p='{ListerService.Program.Replace("'", @"'\''")}'\n"
        + "nsenter -t 1 -m true 2>/dev/null && exec nsenter -t 1 -m -- /system/bin/sh -c \"$p\"\n"
        + "exec /system/bin/sh -c \"$p\"";

    // set once root has answered
    private MountTable? _mounts;

    /// <summary>The program and its first arguments. Only device tests change it.</summary>
    internal static string[] Su { get; set; } = ["su"];

    public AccessState State =>
        _mounts is not null ? AccessState.Granted
        : Su.Length > 1 || HasSu() ? AccessState.NeedsApproval
        : AccessState.Unavailable;

    public string Explanation =>
        "Scans the whole phone, with the system and the private files of all apps. You can look at them, but not delete them. "
        + (State switch
        {
            AccessState.Granted => "Your root app lets Sukod read them.",
            AccessState.NeedsApproval => "Your root app will ask you to allow it.",
            _ => "This phone doesn't seem to be rooted. If it is, allow Sukod in your root app first.",
        });

    public async Task<AccessRequestResult> RequestAsync()
    {
        try
        {
            using var session = await Task.Run(Open);
            var mounts = Task.Run(session.ReadMounts);
            await ReturnToApp.OrAsync(context, mounts);
            if (!mounts.IsCompleted)
                return AccessRequestResult.Declined;
            _mounts = new MountTable(await mounts);
            return AccessRequestResult.Granted;
        }
        catch (IOException)
        {
            return AccessRequestResult.Declined;
        }
    }

    public ShellSession Open()
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo(Su[0], [.. Su[1..], "-c", Command])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            })!;
            return new ShellSession(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, process);
        }
        catch (Win32Exception e)
        {
            throw new IOException("Root access was refused.", e);
        }
    }

    /// <summary>All file systems that a scan of the whole device covers, added up.</summary>
    public DriveUsage? GetUsage()
    {
        if (_mounts is null)
            return null;
        var (total, free) = (0L, 0L);
        foreach (var path in _mounts.Scanned)
        {
            try
            {
                // apps only see a memory card in its public place
                var usage = new StatFs(path.Replace("/mnt/media_rw/", "/storage/"));
                total += usage.TotalBytes;
                free += usage.FreeBytes;
            }
            catch (Java.Lang.IllegalArgumentException)
            {
                // Android tells apps nothing about some small system partitions
            }
        }

        return new DriveUsage(total, free);
    }

    /// <summary>Emulators have a su that apps can't start, so being there isn't enough.</summary>
    private static bool HasSu() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Append("/sbin").Select(folder => folder + "/su").Any(
            path => File.Exists(path) && (File.GetUnixFileMode(path) & UnixFileMode.OtherExecute) != 0);
}
