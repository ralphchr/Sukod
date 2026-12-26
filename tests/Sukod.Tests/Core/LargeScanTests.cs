using System.Diagnostics;
using System.Runtime.InteropServices;
using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests;

/// <summary>
/// Speed and memory on generated files. Only runs when asked for, with a folder for the files:
/// SUKOD_BENCH_DIR=D:\new-folder dotnet test --project tests/Sukod.Tests -c Release --explicit only --filter-class "*LargeScan*"
/// SUKOD_BENCH_FILES sets the number of files, 1,000,000 by default. The files stay, so that the next run can use them again.
/// </summary>
public partial class LargeScanTests(ITestOutputHelper output)
{
    private const int FilesPerFolder = 100;
    private const int LongPaths = 100;
    private const int Junctions = 10;

    private static readonly string[] Extensions = [".jpg", ".mp4", ".txt", ".cs", ".dll", ".zip", "", ".log", ".mp3", ".unknown"];

    private static readonly byte[] Content = new byte[1 << 20];

    private sealed record Totals(int Files, int Folders, long Size, int Hidden, int System, int Protected, int Links, int OtherNames);

    private static string BenchFolder()
    {
        var folder = Environment.GetEnvironmentVariable("SUKOD_BENCH_DIR");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "SUKOD_BENCH_DIR is not set.");
        return Path.GetFullPath(folder!);
    }

    // everything about a file follows from its number, so the expected totals never depend on a scan
    private static (string Name, int Size, FileAttributes Attributes) FileAt(int i)
    {
        var size = i % 1000 == 0 ? 1 + i * 7L % Content.Length : i * 31L % 600;
        var attributes = (i % 20) switch
        {
            0 => FileAttributes.Hidden,
            1 => FileAttributes.System,
            2 => FileAttributes.Hidden | FileAttributes.System,
            _ => FileAttributes.None,
        };
        return ($"{(i % 20 == 3 ? "." : "")}file {i}{Extensions[i % Extensions.Length]}", (int)size, attributes);
    }

    // eight folders in every folder, so the tree gets several levels deep
    private static string FolderAt(string root, int folder)
    {
        var path = "";
        for (var i = folder; i > 0; i = (i - 1) / 8)
            path = Path.Join(i % 10 == 0 ? $".folder {i}" : $"folder {i}", path);
        return Path.Join(root, path);
    }

    private Totals Generate(string root, int files)
    {
        var folders = (files + FilesPerFolder - 1) / FilesPerFolder;
        var otherNames = (files + 999) / 1000;
        // besides the numbered folders: "extras", 8 folders inside each other, and the junctions, which count as folders
        var expected = new Totals(
            files + LongPaths + otherNames, folders - 1 + 1 + 8 + Junctions, LongPaths * 100, otherNames, 0, 0, Junctions, otherNames);
        for (var i = 0; i < files; i++)
        {
            var (_, size, attributes) = FileAt(i);
            var (hidden, system) = (attributes.HasFlag(FileAttributes.Hidden) ? 1 : 0, attributes.HasFlag(FileAttributes.System) ? 1 : 0);
            expected = expected with
            {
                Size = expected.Size + size,
                Hidden = expected.Hidden + hidden,
                System = expected.System + system,
                Protected = expected.Protected + hidden * system,
            };
        }

        var marker = $"{root}.complete";
        if (File.Exists(marker))
            return expected;

        Assert.False(Directory.Exists(root), $"{root} is incomplete. Delete it first.");
        var clock = Stopwatch.StartNew();
        for (var folder = 0; folder < folders; folder++)
            Directory.CreateDirectory(FolderAt(root, folder));
        Parallel.For(0, folders, folder =>
        {
            var path = FolderAt(root, folder);
            for (var i = folder * FilesPerFolder; i < Math.Min(files, (folder + 1) * FilesPerFolder); i++)
            {
                var (name, size, attributes) = FileAt(i);
                var file = Path.Join(path, name);
                using (var handle = File.OpenHandle(file, FileMode.CreateNew, FileAccess.Write))
                    RandomAccess.Write(handle, Content.AsSpan(0, size), 0);
                if (attributes != FileAttributes.None)
                    File.SetAttributes(file, attributes);
            }
        });
        var extras = Directory.CreateDirectory(Path.Join(root, "extras")).FullName;
        // every thousandth file is a big and hidden one, and both are true for its second name too
        for (var i = 0; i < files; i += 1000)
        {
            Assert.True(CreateHardLink(
                Path.Join(extras, $"other name {i}"), Path.Join(FolderAt(root, i / FilesPerFolder), FileAt(i).Name), 0));
        }

        // following one of these would count everything again, without an end
        for (var i = 0; i < Junctions; i++)
            Windows.TestFolder.Run("cmd", "/c", "mklink", "/J", Path.Join(extras, $"junction {i}"), root);
        var deep = Directory.CreateDirectory(Path.Join(extras, string.Join('\\', Enumerable.Repeat(new string('d', 50), 8)))).FullName;
        for (var i = 0; i < LongPaths; i++)
            File.WriteAllBytes(Path.Join(deep, $"long path {i}"), Content[..100]);
        File.WriteAllText(marker, "");
        output.WriteLine($"Created {files:N0} files in {clock.Elapsed.TotalSeconds:N1} s");
        return expected;
    }

    [LibraryImport("kernel32", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string name, string existing, nint security);

    // the first run includes the time to compile the code
    private void Time<T>(string what, Func<T> work)
    {
        var times = new double[3];
        for (var i = 0; i < times.Length; i++)
        {
            var clock = Stopwatch.StartNew();
            work();
            times[i] = clock.Elapsed.TotalMilliseconds;
        }

        output.WriteLine($"{what}: {times.Min():N1} ms, first time {times[0]:N0} ms");
    }

    [Fact(Explicit = true)]
    public async Task A_large_tree_is_scanned_exactly()
    {
        var files = int.Parse(Environment.GetEnvironmentVariable("SUKOD_BENCH_FILES") ?? "1000000");
        var root = Path.Join(BenchFolder(), $"files-{files}");
        output.WriteLine($"Files are in {root} and stay there");
        var expected = Generate(root, files);
        var cancel = TestContext.Current.CancellationToken;
        var request = new ScanRequest(root, AccessMode.Standard, new WindowsLister());

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var scan = await Scanner.ScanAsync(request, null, cancel);
        var peak = Process.GetCurrentProcess().PeakWorkingSet64;
        var held = GC.GetTotalMemory(forceFullCollection: true) - before;
        var tree = scan.Tree;
        output.WriteLine($"Scan: {scan.Duration.TotalSeconds:N2} s, {files / scan.Duration.TotalSeconds:N0} files per second");
        output.WriteLine($"Memory: {held / (double)tree.Count:N1} bytes per entry, {ByteSize.Format(peak)} peak working set");

        int Count(EntryFlags flag) => Enumerable.Range(1, tree.Count - 1).Count(i => tree.Has(i, flag));
        Assert.Empty(scan.Issues);
        Assert.Equal(
            expected,
            new Totals(
                tree.FileCount(FileTree.Root), tree.FolderCount(FileTree.Root), tree.Size(FileTree.Root),
                Count(EntryFlags.Hidden), Count(EntryFlags.System), Count(EntryFlags.Protected),
                Count(EntryFlags.Link), Count(EntryFlags.HardLinkCopy)));

        // the second scan has everything in the system's cache
        var again = await Scanner.ScanAsync(request, null, cancel);
        output.WriteLine($"Second scan: {again.Duration.TotalSeconds:N2} s");
        foreach (var part in new[] { 0.1, 0.5, 0.9 })
        {
            using var stop = new CancellationTokenSource();
            var running = Scanner.ScanAsync(request, null, stop.Token);
            await Task.Delay(again.Duration * part, cancel);
            var time = await stop.CancelAndTimeAsync(running);
            output.WriteLine($"Cancel after {part:P0}: {time} ms, {(await running).Tree.Count:N0} entries kept");
            Assert.InRange(time, 0, 1000);
        }

        await TimeEverything(scan, again.Tree);
        output.WriteLine($"Files are in {root} and stay there");
    }

    private async Task TimeEverything(ScanResult scan, FileTree other)
    {
        var tree = scan.Tree;
        var cancel = TestContext.Current.CancellationToken;
        var everything = EntryFilter.Everything;
        Time("By category", () => TreeQueries.ByCategory(tree, everything));
        Time("By extension", () => TreeQueries.ByExtension(tree, everything));
        Time("By age", () => TreeQueries.ByAge(tree, everything, DateTime.UtcNow));
        Time("By size", () => TreeQueries.BySize(tree, everything));
        Time("By attribute", () => TreeQueries.ByAttribute(tree));
        Time("Largest 1000", () => TreeQueries.Largest(tree, 1000, everything));
        Time("Filtered sizes", () => TreeQueries.FilteredSizes(tree, new EntryFilter { Exclude = EntryFlags.Hidden }, cancel: cancel));
        Time("Search for text", () => TreeQueries.Search(tree, new EntryFilter { Text = "99" }, SortBy.Size, true, cancel));
        Time("Everything by name", () => TreeQueries.Search(tree, everything, SortBy.Name, false, cancel));
        Time("Compare", () => ScanComparison.Compare(tree, other, cancel));

        using var saved = new MemoryStream();
        var clockSaved = Stopwatch.StartNew();
        await SavedScans.SaveAsync(scan, saved, cancel);
        output.WriteLine($"Save: {clockSaved.ElapsedMilliseconds:N0} ms, {ByteSize.Format(saved.Length)}");
        saved.Position = 0;
        clockSaved.Restart();
        var loaded = await SavedScans.LoadAsync(saved, cancel);
        output.WriteLine($"Load: {clockSaved.ElapsedMilliseconds:N0} ms");
        Assert.Equal(tree.Size(FileTree.Root), loaded.Tree.Size(FileTree.Root));
        clockSaved.Restart();
        await ScanExporter.WriteCsvAsync(scan, Stream.Null, cancel);
        output.WriteLine($"CSV: {clockSaved.ElapsedMilliseconds:N0} ms");
        clockSaved.Restart();
        await ScanExporter.WriteJsonAsync(scan, Stream.Null, cancel);
        output.WriteLine($"JSON: {clockSaved.ElapsedMilliseconds:N0} ms");
    }

    [Fact(Explicit = true)]
    public async Task A_huge_scan_with_many_hard_links_stops_on_time()
    {
        const int folders = 40_000, filesPerFolder = 100;
        var names = Enumerable.Range(0, filesPerFolder).Select(i => $"file number {i}.dll").ToArray();
        var lister = new FakeLister((path, entries, _, _) =>
        {
            var level = path.Count(c => c == '\\');
            var folder = path == @"X:\" ? 0 : int.Parse(path[(path.LastIndexOf(' ') + 1)..]);
            // 40 folders with 1,000 folders each, so that paths have a few parts
            if (path == @"X:\")
                entries.AddRange(Enumerable.Range(0, 40).Select(i => new NewEntry($"group {i}", 0, 0, 0, EntryFlags.Folder)));
            else if (level == 1)
                entries.AddRange(Enumerable.Range(0, folders / 40).Select(i =>
                    new NewEntry($"some folder {folder * 1000 + i}", 0, 0, 0, EntryFlags.Folder)));
            else
                // every fourth file has a second name in the folder before
                for (var i = 0; i < filesPerFolder; i++)
                    entries.Add(new NewEntry(
                        names[i], 1000, 4096, 1, 0, (UInt128)(1 + (i % 4 == 0 ? folder / 2 : folder) * (long)filesPerFolder + i)));
        });

        var progress = new Latest();
        foreach (var part in new[] { 0.5, 0.95, 1 })
        {
            using var stop = new CancellationTokenSource();
            var running = Scanner.ScanAsync(new ScanRequest(@"X:\", AccessMode.Standard, lister), progress, stop.Token);
            while (!running.IsCompleted && (progress.Files < part * folders * filesPerFolder || part == 1))
                await Task.Delay(5, TestContext.Current.CancellationToken);
            var time = await stop.CancelAndTimeAsync(running);
            var scan = await running;
            output.WriteLine($"Cancel after {part:P0}: {time} ms, {scan.Tree.Count:N0} entries, scan took {scan.Duration.TotalSeconds:N2} s");
            Assert.InRange(time, 0, 1000);
            progress.Files = 0;
            if (part == 1)
                await TimeEverything(scan, scan.Tree);
        }

        output.WriteLine($"Peak working set: {ByteSize.Format(Process.GetCurrentProcess().PeakWorkingSet64)}");
    }

    private sealed class Latest : IProgress<ScanProgress>
    {
        public long Files { get; set; }

        public void Report(ScanProgress value) => Files = value.Files;
    }

    [Theory(Explicit = true)]
    [InlineData(200, false)]
    [InlineData(200, true)]
    public async Task Files_from_one_large_folder_are_deleted(int deleted, bool duplicates)
    {
        const int files = 100_000;
        var root = Path.Join(BenchFolder(), $"one-folder-{Guid.NewGuid():N}");
        output.WriteLine($"Files are in {root} and stay there");
        Directory.CreateDirectory(Path.Join(root, "large"));
        Directory.CreateDirectory(Path.Join(root, "copies"));
        Parallel.For(0, files, i => File.WriteAllBytes(Path.Join(root, "large", $"file {i}"), i < deleted ? BitConverter.GetBytes(i) : []));
        for (var i = 0; i < deleted; i++)
            File.WriteAllBytes(Path.Join(root, "copies", $"copy {i}"), BitConverter.GetBytes(i));
        var cancel = TestContext.Current.CancellationToken;
        var lister = new WindowsLister();
        var tree = (await Scanner.ScanAsync(new ScanRequest(root, AccessMode.Standard, lister), null, cancel)).Tree;
        var platform = new DeleteOnlyIn(root);
        var groups = duplicates ? (await DuplicateFinder.FindAsync(tree, lister, null, cancel)).Groups : null;
        // without duplicates, the files come from the large folder; with them, only the copies that stay are there
        var from = duplicates ? "copy " : "file ";
        var picked = Enumerable.Range(1, tree.Count - 1)
            .Where(i => tree.Name(i).StartsWith(from) && int.Parse(tree.Name(i)[5..]) < deleted).ToArray();

        var plan = Deletion.Plan(tree, picked, platform, groups);
        var clock = Stopwatch.StartNew();
        var report = await Deletion.ExecuteAsync(tree, plan, platform, lister, allowPermanent: true, groups, cancel);

        output.WriteLine($"Deleted {report.Deleted.Count:N0} files in {clock.Elapsed.TotalSeconds:N1} s, {clock.Elapsed.TotalMilliseconds / deleted:N1} ms each");
        Assert.Empty(report.Failed);
        Assert.Equal(deleted, report.Deleted.Count);
    }
}
