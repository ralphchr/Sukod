#if DEBUG
using System.Diagnostics;
using System.Runtime.InteropServices;
using Android.App;
using Android.OS;
using Android.Runtime;
using Sukod.Core;

namespace Sukod.Droid;

/// <summary>Checks that need a real Android system. Debug builds only; tools/test-android.sh runs them.</summary>
[Instrumentation(Name = "io.github.ralphchr.sukod.DeviceTests")]
public partial class DeviceTests(nint reference, JniHandleOwnership transfer) : Instrumentation(reference, transfer)
{
    private string _folder = "";

    public override void OnCreate(Bundle? arguments)
    {
        base.OnCreate(arguments);
        _folder = arguments?.GetString("folder") ?? "";
        Start();
    }

    public override void OnStart()
    {
        base.OnStart();
        var results = new Bundle();
        try
        {
            results.PutString("walk", Walk(new AndroidLister(), _folder));
            Old_kernels_give_the_same_result(_folder);
            Odd_names_and_unreadable_entries_are_kept();
            results.PutString("passed", "yes");
        }
        catch (Exception e)
        {
            results.PutString("passed", "no");
            results.PutString("error", e.ToString());
        }

        Finish(Result.Ok, results);
    }

    private static List<NewEntry> List(string folder, List<ScanIssue>? issues = null)
    {
        var entries = new List<NewEntry>();
        new AndroidLister().List(folder, entries, issues ?? [], CancellationToken.None);
        return entries;
    }

    private static void Old_kernels_give_the_same_result(string root)
    {
        // app storage has a different file system than shared storage; /system has links, and dates in 2009
        foreach (var folder in (string[])[root, root + "/plain", Application.Context.FilesDir!.Path, "/system", "/system/lib64"])
        {
            Libc.HasStatx = true;
            var expected = List(folder);
            Check(Libc.HasStatx && expected.Count > 0, $"nothing to compare in {folder}");
            Libc.HasStatx = false;
            try
            {
                Check(expected.SequenceEqual(List(folder)), $"the results for {folder} differ");
            }
            finally
            {
                Libc.HasStatx = true;
            }
        }
    }

    private static unsafe void Odd_names_and_unreadable_entries_are_kept()
    {
        var root = $"{Application.Context.FilesDir!.Path}/device-test";
        var locked = root + "/locked";
        string[] folders = [root, locked, locked + "/folder", root + "/line\nbreak", root + "/invalid \uDCFF"];
        foreach (var folder in folders)
            fixed (byte* path = Libc.PathBytes(folder))
                Check(mkdir(path, 0x1C0) == 0, $"creating a folder failed with {Marshal.GetLastPInvokeError()}");
        File.WriteAllText(locked + "/file", "x");
        File.CreateSymbolicLink(locked + "/link", root);
        try
        {
            Check(List(root).Select(entry => entry.Name).Order(StringComparer.Ordinal).SequenceEqual(
                ["invalid \uDCFF", "line\nbreak", "locked"]), "a name got lost");
            foreach (var folder in folders)
                List(folder);

            // names can still be read without the right to enter, but nothing about them
            File.SetUnixFileMode(locked, UnixFileMode.UserRead);
            var issues = new List<ScanIssue>();
            var flags = List(locked, issues).ToDictionary(entry => entry.Name, entry => entry.Flags);
            Check(flags["folder"] == (EntryFlags.Folder | EntryFlags.Unreadable), $"folder is {flags["folder"]}");
            Check(flags["link"] == EntryFlags.Link, $"link is {flags["link"]}");
            Check(flags["file"] == EntryFlags.None, $"file is {flags["file"]}");
            Check(issues.Count == 3 && issues.All(issue => issue.Reason == IssueReason.AccessDenied), "issues are missing");
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Delete(locked + "/file");
            File.Delete(locked + "/link");
            foreach (var folder in folders.Reverse())
                fixed (byte* path = Libc.PathBytes(folder))
                    _ = rmdir(path);
        }
    }

    private static void Check(bool condition, string problem)
    {
        if (!condition)
            throw new InvalidOperationException(problem);
    }

    [LibraryImport("libc", SetLastError = true)]
    private static unsafe partial int mkdir(byte* path, uint mode);

    [LibraryImport("libc")]
    private static unsafe partial int rmdir(byte* path);

    /// <summary>Totals that can be compared with find and du.</summary>
    private static string Walk(IFileLister lister, string root)
    {
        long files = 0, folders = 0, links = 0, hidden = 0, size = 0, allocated = 0, failed = 0;
        var issues = new List<ScanIssue>();
        var pending = new Stack<string>([root]);
        var watch = Stopwatch.StartNew();
        while (pending.TryPop(out var folder))
        {
            var entries = new List<NewEntry>();
            try
            {
                lister.List(folder, entries, issues, CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed++;
            }

            foreach (var entry in entries)
            {
                if ((entry.Flags & EntryFlags.Hidden) != 0)
                    hidden++;
                if ((entry.Flags & EntryFlags.Link) != 0)
                {
                    links++;
                    continue;
                }

                if ((entry.Flags & EntryFlags.Folder) != 0)
                {
                    folders++;
                    pending.Push($"{folder.TrimEnd('/')}/{entry.Name}");
                    continue;
                }

                files++;
                size += entry.Size;
                allocated += entry.Allocated;
            }
        }

        return $"files={files} folders={folders} hidden={hidden} size={size} allocated={allocated} "
            + $"links={links} failed={failed} blocked={issues.Count(i => i.Reason == IssueReason.BlockedBySystem)} "
            + $"otherissues={issues.Count(i => i.Reason != IssueReason.BlockedBySystem)} ms={watch.ElapsedMilliseconds}";
    }
}
#endif
