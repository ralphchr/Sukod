#if DEBUG
using System.Diagnostics;
using System.Runtime.InteropServices;
using Android.App;
using Android.OS;
using Android.Runtime;
using Sukod.Core;
using Sukod.Droid.Shell;
using Process = System.Diagnostics.Process;

namespace Sukod.Droid;

/// <summary>Checks that need a real Android system. Debug builds only; tools/test-android.sh runs them.</summary>
[Instrumentation(Name = "io.github.ralphchr.sukod.DeviceTests")]
public partial class DeviceTests(nint reference, JniHandleOwnership transfer) : Instrumentation(reference, transfer)
{
    private string _folder = "";
    private bool _refused;
    private string? _mode;

    public override void OnCreate(Bundle? arguments)
    {
        base.OnCreate(arguments);
        _folder = arguments?.GetString("folder") ?? "";
        _refused = arguments?.GetString("permissions") == "refused";
        _mode = arguments?.GetString("mode");
        if (arguments?.GetString("su") is { } su)
            RootAccess.Su = su.Split(' ');
        Start();
    }

    public override void OnStart()
    {
        base.OnStart();
        var results = new Bundle();
        try
        {
            var platform = new AndroidPlatform(Application.Context);
            if (_mode is "shizuku")
            {
                results.PutString("shizuku", Shizuku_shows_private_folders(platform));
            }
            else if (_mode is "shizuku-stops")
            {
                results.PutString("stopped", A_scan_survives_the_end_of_Shizuku(platform));
            }
            else if (_mode is "shizuku-missing")
            {
                results.PutString("missing", A_scan_works_without_Shizuku(platform, _folder));
            }
            else if (_mode is "root")
            {
                results.PutString("root", Root_shows_the_whole_device_once(platform));
            }
            else if (_refused)
            {
                Refused_permissions_are_explained(platform, _folder);
            }
            else
            {
                results.PutString("walk", Walk(new AndroidLister(), _folder));
                Old_kernels_give_the_same_result(_folder);
                Odd_names_and_unreadable_entries_are_kept();
                Very_old_dates_are_still_known();
                Reading_one_entry_gives_the_same_as_the_list(_folder);
                A_plain_shell_lists_the_same_as_the_app(_folder);
                Kept_names_never_hide_a_change(_folder);
                Changed_files_are_not_deleted(_folder);
                A_folder_is_deleted_with_everything_in_it(platform, _folder);
                foreach (var mode in platform.GetAccessModes().Where(mode => mode.Experimental))
                    Check(mode.Explanation.Contains("only tested on an emulator"), $"{mode.Name} doesn't say what was tested");
                results.PutString("platform", Granted_permissions_show_storage_and_apps(platform));
            }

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
        File.WriteAllText(Application.Context.FilesDir!.Path + "/not-empty", "");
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

    private static void Very_old_dates_are_still_known()
    {
        var folder = Application.Context.FilesDir!.Path;
        File.WriteAllText(folder + "/old", "");
        foreach (var date in (DateTime[])[DateTime.UnixEpoch, DateTime.UnixEpoch.AddYears(-1)])
        {
            File.SetLastWriteTimeUtc(folder + "/old", date);
            var modified = new AndroidLister().Read(folder, "old", default)!.Value.Modified;
            Check(modified == 1, $"the date {date:d} became {modified}");
        }

        File.Delete(folder + "/old");
    }

    /// <summary>The listing program without any extra rights, so that both ways of listing can be compared.</summary>
    private static ShellSession OpenShell()
    {
        var process = Process.Start(new ProcessStartInfo("/system/bin/sh", ["-c", IO.Github.Ralphchr.Sukod.ListerService.Program])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        return new ShellSession(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, process);
    }

    private static void A_plain_shell_lists_the_same_as_the_app(string root)
    {
        var lister = new ShellLister(OpenShell, null);
        var odd = Application.Context.FilesDir!.Path + "/odd";
        if (Directory.Exists(odd))
            Directory.Delete(odd, true);
        string[] names =
            ["line\nbreak", "ends with a break\n", "it's \"quoted\"", "-rf", "$(id) `id`", @"\0 \", " spaces ", "*", "{}", "日本語"];
        foreach (var name in names)
        {
            Directory.CreateDirectory($"{odd}/{name}");
            File.WriteAllText($"{odd}/{name}/{name}", name);
        }

        File.CreateSymbolicLink(odd + "/link", odd);
        foreach (var folder in names.Select(name => $"{odd}/{name}").Append(odd).Concat([root, root + "/plain", root + "/empty", "/system/lib64"]))
        {
            var entries = new List<NewEntry>();
            var issues = new List<ScanIssue>();
            lister.List(folder, entries, issues, default);
            // the app still lists an entry it knows nothing about; the shell names it in an issue about the folder
            var own = List(folder).ToLookup(entry => entry.Flags.HasFlag(EntryFlags.Unreadable));
            Check(
                own[true].Any() ? issues.Single().Path == folder : issues.Count == 0, $"{issues.FirstOrDefault()}");
            Check(own[true].All(entry => issues[0].Detail.Contains(entry.Name)), "an entry got lost");
            Check(
                entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).SequenceEqual(
                    own[false].Select(entry => entry with { Flags = entry.Flags | EntryFlags.ViewOnly })
                        .OrderBy(entry => entry.Name, StringComparer.Ordinal)),
                $"the shell lists {folder} differently");
        }

        Check(Fails<DirectoryNotFoundException>(() => lister.List(odd + "/missing", [], [], default)), "a missing folder looks empty");
        Check(Fails<IOException>(() => lister.List(odd + "/-rf/-rf", [], [], default)), "a file looks like an empty folder");
        Check(Fails<UnauthorizedAccessException>(() => lister.List("/data/system", [], [], default)), "a closed folder looks empty");
        Directory.Delete(odd, true);
    }

    private const string Private = "/storage/emulated/0/Android/data";

    private static ScanResult Scan(AndroidPlatform platform, AccessMode mode, string root, CancellationToken cancel = default) =>
        Scanner.ScanAsync(new ScanRequest(root, mode, platform.CreateLister(mode), platform.GetUsage(root)), null, cancel).Result;

    private static string Totals(ScanResult scan) =>
        $"files={scan.Tree.FileCount(0)} folders={scan.Tree.FolderCount(0)} size={scan.Tree.Size(0)} "
        + $"allocated={scan.FoundOnDisk} unreadable={scan.UnreadableCount} leftout={scan.Issues.Count - scan.UnreadableCount} complete={scan.IsComplete} ms={scan.Duration.TotalMilliseconds:0}";

    /// <summary>Needs a running Shizuku, and folders in Android/data/SukodDeviceTest that this app didn't create.</summary>
    private static string Shizuku_shows_private_folders(AndroidPlatform platform)
    {
        var answer = platform.RequestAccessAsync(AccessMode.Shizuku, null).Result;
        Check(answer == AccessRequestResult.Granted, $"Shizuku answered {answer}, state {platform.GetAccessModes()[1]}");
        var folder = Private + "/SukodDeviceTest";
        var alone = new List<ScanIssue>();
        Check(!List(Private, alone).Exists(entry => entry.Name == "SukodDeviceTest") && alone.Count == 1, "the app sees it alone");

        var scan = Scan(platform, AccessMode.Shizuku, "/storage/emulated/0");
        var tree = scan.Tree;
        var paths = Enumerable.Range(1, tree.Count - 1).ToLookup(index => tree.FullPath(index).StartsWith(folder + "/"));
        Check(paths[true].Any() && paths[true].All(index => tree.Has(index, EntryFlags.ViewOnly)), "private files are not view only");
        Check(
            paths[false].Where(index => !tree.FullPath(index).StartsWith("/storage/emulated/0/Android/"))
                .All(index => !tree.Has(index, EntryFlags.ViewOnly)), "own files are view only");
        Check(scan.IsComplete, $"{scan.Issues.FirstOrDefault()}");
        var file = paths[true].First(index => !tree.IsFolder(index));
        Check(Deletion.Check(tree, file, platform.ProtectedPaths) != DeletionBlock.None, "a private file can be deleted");
        Check(Fails<IOException>(
            () => platform.CreateLister(AccessMode.Shizuku).OpenRead(tree.FullPath(file))), "a private file was opened");

        using var cancel = new CancellationTokenSource();
        var lister = new Slow(platform.CreateLister(AccessMode.Shizuku), 50, cancel.Cancel);
        var stopped = Scanner.ScanAsync(new ScanRequest(folder, AccessMode.Shizuku, lister), null, cancel.Token);
        var result = stopped.Result;
        var delay = Stopwatch.GetElapsedTime(lister.At).TotalMilliseconds;
        Check(result.Cancelled && !result.IsComplete && result.Tree.Count < paths[true].Count(), "the scan didn't stop");
        return $"{Totals(scan)} private={paths[true].Count()} cancel: entries={result.Tree.Count} ms={delay:0}";
    }

    /// <summary>The script ends Shizuku while this scan runs.</summary>
    private static string A_scan_survives_the_end_of_Shizuku(AndroidPlatform platform)
    {
        Check(platform.GetAccessModes()[1].State == AccessState.Granted, "Shizuku isn't ready");
        var scan = Scan(platform, AccessMode.Shizuku, "/storage/emulated/0");
        Check(!scan.IsComplete && scan.Issues.Count > 0, $"looks complete: {Totals(scan)}");
        Check(!platform.CreateLister(AccessMode.Standard).ReportsSizeOnDisk || List("/storage/emulated/0").Count > 0, "the app stopped working");
        return $"{Totals(scan)} state={platform.GetAccessModes()[1].State} first={scan.Issues[0].Reason}: {scan.Issues[0].Detail}";
    }

    /// <summary>For a device on which Shizuku isn't installed or isn't running.</summary>
    private static string A_scan_works_without_Shizuku(AndroidPlatform platform, string root)
    {
        var mode = platform.GetAccessModes()[1];
        Check(mode.State != AccessState.Granted, "Shizuku is there");
        var answer = platform.RequestAccessAsync(AccessMode.Shizuku, null).Result;
        var normal = Scan(platform, AccessMode.Standard, root);
        Check(normal.IsComplete && normal.Tree.FileCount(0) > 0, $"normal scan: {Totals(normal)}");
        // the app never starts this scan, but Shizuku can also end just before it
        var other = Scan(platform, AccessMode.Shizuku, root);
        return $"{mode.State}: {mode.Explanation} answer={answer} normal: {Totals(normal)} shizuku: {Totals(other)}";
    }

    /// <summary>Needs a su command, which the emulator only has when the "su" argument names one.</summary>
    private static string Root_shows_the_whole_device_once(AndroidPlatform platform)
    {
        var before = platform.GetAccessModes()[2];
        Check(before.State == AccessState.NeedsApproval && !platform.GetLocations(AccessMode.Root).Any(place => place.Path == "/"), $"before: {before}");
        var answer = platform.RequestAccessAsync(AccessMode.Root, null).Result;
        Check(answer == AccessRequestResult.Granted && platform.GetLocations(AccessMode.Root).Any(place => place.Path == "/"), $"root answered {answer}");

        var name = $"once-{Guid.NewGuid():N}";
        var file = $"/storage/emulated/0/SukodDeviceTest/{name}";
        File.WriteAllBytes(file, new byte[5000]);
        try
        {
            var scan = Scan(platform, AccessMode.Root, "/");
            var tree = scan.Tree;
            var all = Enumerable.Range(1, tree.Count - 1).ToList();
            var found = all.Where(index => tree.Name(index).ToString() == name).Select(tree.FullPath).ToList();
            Check(found.Count == 1, $"the new file was found {found.Count} times: {string.Join(", ", found)}");
            Check(all.All(index => tree.Has(index, EntryFlags.ViewOnly)), "something can be deleted");
            Check(Fails<IOException>(() => platform.CreateLister(AccessMode.Root).OpenRead(found[0])), "a file was opened");

            using var cancel = new CancellationTokenSource();
            var lister = new Slow(platform.CreateLister(AccessMode.Root), 200, cancel.Cancel);
            var stopped = Scanner.ScanAsync(new ScanRequest("/", AccessMode.Root, lister), null, cancel.Token).Result;
            var delay = Stopwatch.GetElapsedTime(lister.At).TotalMilliseconds;
            Check(stopped.Cancelled && !stopped.IsComplete && stopped.Tree.Count < tree.Count, "the scan didn't stop");

            File.WriteAllLines(
                Application.Context.FilesDir!.Path + "/issues", scan.Issues.Select(issue => $"{issue.Reason}|{issue.Path}|{issue.Detail}"), System.Text.Encoding.UTF8);
            File.WriteAllLines(
                Application.Context.FilesDir!.Path + "/tops",
                all.Where(index => tree.Parent(index) == 0).Select(index => $"{tree.FullPath(index)} {tree.Allocated(index)}"), System.Text.Encoding.UTF8);
            return $"{Totals(scan)} usage={platform.GetUsage("/")} at={found[0].Replace(name, "")} cancel: entries={stopped.Tree.Count} ms={delay:0}";
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Calls back after some folders.</summary>
    private sealed class Slow(IFileLister inner, int after, Action then) : IFileLister
    {
        private int _count;

        public long At { get; private set; }

        public bool ReportsSizeOnDisk => true;

        public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
        {
            if (Interlocked.Increment(ref _count) == after)
            {
                At = Stopwatch.GetTimestamp();
                then();
            }

            inner.List(folder, entries, issues, cancel);
        }

        public Stream OpenRead(string path) => inner.OpenRead(path);
    }

    private static void Refused_permissions_are_explained(AndroidPlatform platform, string root)
    {
        var mode = platform.GetAccessModes().Single(mode => mode.Mode == AccessMode.Standard);
        Check(mode.State == AccessState.NeedsApproval, $"access is {mode.State}");
        Check(platform.AppUsageState == AccessState.NeedsApproval, $"usage access is {platform.AppUsageState}");
        Check(Fails<UnauthorizedAccessException>(() => platform.GetAppUsageAsync(default).GetAwaiter().GetResult()), "app sizes");
        Check(platform.GetLocations(AccessMode.Standard).Count > 0, "no locations");
        Check(platform.RequestAccessAsync(AccessMode.Standard, null).Result == AccessRequestResult.SettingsOpened, "settings page");
        Check(platform.RequestAppUsageAsync().Result == AccessRequestResult.SettingsOpened, "usage settings page");

        var issues = new List<ScanIssue>();
        var lister = platform.CreateLister(AccessMode.Standard);
        lister.List(root, [], issues, default);
        Check(issues is [{ Reason: IssueReason.BlockedBySystem }] && issues[0].Path == root, "hidden files are not reported");
        Check(Fails<UnauthorizedAccessException>(() => lister.Read(root, ".dotfile", default)), "a hidden file looks gone");
    }

    private static string Granted_permissions_show_storage_and_apps(AndroidPlatform platform)
    {
        Check(platform.GetAccessModes()[0].State == AccessState.Granted, "access is not granted");
        Check(platform.RequestAccessAsync(AccessMode.Standard, null).Result == AccessRequestResult.Granted, "asks again");
        var internalStorage = platform.GetLocations(AccessMode.Standard).Single(l => l.Kind == LocationKind.InternalStorage);
        Check(internalStorage.Path == "/storage/emulated/0" && internalStorage.Usage!.Used > 0, "internal storage is wrong");
        Check(platform.ProtectedPaths.Folders.Contains("/storage/emulated/0/Android/data"), "private folders are not protected");
        Check(
            platform.ProtectedPaths.ProgramFolders.SequenceEqual(platform.GetLocations(AccessMode.Standard).Select(location => location.Path + "/Android")),
            "folders of apps are not known");
        Check(platform.GetUsage("/storage/emulated/0/Android") is null, "a folder has the usage of a volume");

        var (apps, missing) = platform.GetAppUsageAsync(default).GetAwaiter().GetResult();
        var own = apps.Single(app => app.Package == Application.Context.PackageName);
        Check(own is { Name: "Sukod", AppBytes: > 0, DataBytes: >= 0, CacheBytes: >= 0 }, $"own size is {own}");
        return $"locations={platform.GetLocations(AccessMode.Standard).Count} apps={apps.Count} missing={missing.Count}";
    }

    private static void Reading_one_entry_gives_the_same_as_the_list(string root)
    {
        var lister = new AndroidLister();
        foreach (var folder in (string[])[root, root + "/plain", root + "/.hidden/deep"])
            foreach (var entry in List(folder))
                Check(lister.Read(folder, entry.Name, default) == entry, "an entry differs when read alone");

        // shared storage ignores letter case, so asking the system for this name would find the file
        Check(File.Exists(root + "/.DOTFILE"), "this storage tells letter case apart");
        foreach (var name in (string[])[".DOTFILE", "missing", ".", "plain/big"])
            Check(lister.Read(root, name, default) is null, $"{name} was found");
        Check(Fails<IOException>(() => lister.Read(root + "/missing", "x", default)), "a missing folder looks empty");
        Check(Fails<UnauthorizedAccessException>(
            () => lister.Read("/storage/emulated/0/Android/data", "missing", default)), "a private file looks gone");
    }

    private static void Kept_names_never_hide_a_change(string root)
    {
        var folder = Directory.CreateDirectory(root + "/names").FullName;
        var lister = new AndroidLister();
        var remover = new AndroidRemover();
        foreach (var name in (string[])["other case", "deleted", "new", "waited"])
            File.WriteAllText($"{folder}/{name}", "1");
        NewEntry? Read(string name) => lister.Read(folder, name, default);
        var before = List(folder).ToDictionary(entry => entry.Name);

        // reading any file keeps the names of all
        Read("waited");
        File.Delete(folder + "/other case");
        File.WriteAllText(folder + "/OTHER CASE", "another file");
        Check(Fails<IOException>(() => remover.DeletePermanently(folder + "/other case", before["other case"])), "deleted a replacement");
        Check(List(folder).Exists(entry => entry.Name == "OTHER CASE"), "the replacement is gone");
        Check(Read("other case") is null, "names were kept after a failed delete");

        Read("waited");
        File.Delete(folder + "/deleted");
        Check(Read("deleted") is null, "a deleted file is still there");

        Read("waited");
        File.Delete(folder + "/new");
        File.WriteAllText(folder + "/new", "another file");
        Check(Read("new")!.Value.Size == 12, "the details of the old file were kept");
        Check(Fails<IOException>(() => remover.DeletePermanently(folder + "/new", before["new"])), "deleted a new file");

        Read("waited");
        // Android ignores a rename that only changes letter case
        File.Move(folder + "/waited", folder + "/step");
        File.Move(folder + "/step", folder + "/WAITED");
        Thread.Sleep(2100);
        Check(Read("waited") is null, "names were kept for too long");
        Directory.Delete(folder, true);
    }

    private static void Changed_files_are_not_deleted(string root)
    {
        var folder = Directory.CreateDirectory(root + "/delete").FullName;
        var remover = new AndroidRemover();
        var lister = new AndroidLister();
        NewEntry Listed(string name) => lister.Read(folder, name, default)!.Value;
        void Refused(string name, NewEntry expected)
        {
            Check(Fails<IOException>(() => remover.DeletePermanently($"{folder}/{name}", expected)), $"{name} was deleted");
            Check(Path.Exists($"{folder}/{name}"), $"{name} is gone");
        }

        foreach (var name in (string[])["content", "date", "replaced", "now a folder", "unchanged"])
            File.WriteAllText($"{folder}/{name}", "12345");
        Directory.CreateDirectory(folder + "/full/inside");
        Directory.CreateDirectory(folder + "/empty");
        var before = List(folder).ToDictionary(entry => entry.Name);

        File.AppendAllText(folder + "/content", "more");
        File.SetLastWriteTimeUtc(folder + "/content", DateTime.UnixEpoch.AddSeconds(before["content"].Modified));
        File.SetLastWriteTimeUtc(folder + "/date", new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        // the same size and date, so only the id gives it away
        File.Move(folder + "/replaced", folder + "/replaced before");
        File.WriteAllText(folder + "/replaced", "12345");
        File.SetLastWriteTimeUtc(folder + "/replaced", DateTime.UnixEpoch.AddSeconds(before["replaced"].Modified));
        File.Delete(folder + "/now a folder");
        Directory.CreateDirectory(folder + "/now a folder");
        Check(Listed("replaced") with { FileId = 0 } == before["replaced"] with { FileId = 0 }, "the copy isn't alike");

        foreach (var name in (string[])["content", "date", "now a folder"])
            Refused(name, before[name]);
        Refused("full", before["full"]);
        // the engine never knows the number of a folder
        Refused("full", before["full"] with { FileId = 0 });
        Refused("content", before["content"] with { FileId = 1 });
        // a memory card can give the same file a new number at any time, so there the number proves nothing
        if (SharedStorage.IsOnCard(folder + "/replaced"))
            remover.DeletePermanently(folder + "/replaced", before["replaced"]);
        else
            Refused("replaced", before["replaced"]);
        Check(Fails<IOException>(() => remover.Recycle(folder + "/unchanged")) && !remover.CanRecycle(folder + "/unchanged"), "recycled");
        Check(Fails<FileNotFoundException>(() => remover.DeletePermanently(folder + "/missing", before["date"])), "missing");

        remover.DeletePermanently(folder + "/unchanged", before["unchanged"]);
        remover.DeletePermanently(folder + "/empty", before["empty"]);
        Check(!Path.Exists(folder + "/unchanged") && !Path.Exists(folder + "/empty"), "nothing was deleted");
        Links_are_deleted_without_their_target(remover, lister);
        Directory.Delete(folder, true);
    }

    private static void A_folder_is_deleted_with_everything_in_it(AndroidPlatform platform, string root)
    {
        var folder = Directory.CreateDirectory(root + "/whole").FullName;
        for (var i = 0; i < 5; i++)
        {
            Directory.CreateDirectory($"{folder}/{i}/empty");
            File.WriteAllText($"{folder}/{i}/file", "x");
        }

        var lister = platform.CreateLister(AccessMode.Standard);
        var tree = Scanner.ScanAsync(new ScanRequest(root, AccessMode.Standard, lister), null, default).Result.Tree;
        var item = Enumerable.Range(1, tree.Count - 1).Single(index => tree.FullPath(index) == folder);
        var plan = Deletion.Plan(tree, [item], platform);
        var report = Deletion.ExecuteAsync(tree, plan, platform, lister, allowPermanent: true, null, default).Result;
        Check(report.Failed.Count == 0, $"{report.Failed.Count} entries were not deleted, {report.Failed.FirstOrDefault()?.Detail}");
        Check(!Path.Exists(folder) && File.Exists(root + "/.dotfile"), "the wrong files are gone");
    }

    // shared storage has no links, so this one is in the app's own folder
    private static void Links_are_deleted_without_their_target(AndroidRemover remover, AndroidLister lister)
    {
        var root = Directory.CreateDirectory(Application.Context.FilesDir!.Path + "/link-test").FullName;
        Directory.CreateDirectory(root + "/target");
        File.WriteAllText(root + "/target/file", "x");
        File.CreateSymbolicLink(root + "/link", root + "/target");
        var link = lister.Read(root, "link", default)!.Value;
        var file = lister.Read(root + "/target", "file", default)!.Value;

        Check(Fails<IOException>(() => remover.DeletePermanently(root + "/link/file", file)), "a link was followed");
        Directory.CreateDirectory(root + "/folder");
        var folder = lister.Read(root, "folder", default)!.Value with { FileId = 0 };
        Directory.Delete(root + "/folder");
        File.CreateSymbolicLink(root + "/folder", root + "/target");
        Check(Fails<IOException>(() => remover.DeletePermanently(root + "/folder", folder)), "a link passed as a folder");
        Check(File.Exists(root + "/folder/file"), "the link or its target is gone");
        remover.DeletePermanently(root + "/link", link);
        Check(File.Exists(root + "/target/file") && !Path.Exists(root + "/link"), "the target of a link is gone");
        Directory.Delete(root, true);
    }

    private static bool Fails<T>(Action action) where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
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
