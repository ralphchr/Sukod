using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Sukod.Core;
using Sukod.Windows;

namespace Sukod.Tests;

/// <summary>
/// Exact results on generated files: a small set in every run, and a large one with speed and memory when asked for:
/// SUKOD_BENCH_DIR=D:\new-folder dotnet test --project tests/Sukod.Tests -c Release --explicit only --filter-class "*LargeScan*"
/// SUKOD_BENCH_FILES sets the number of files, 1,000,000 by default. The files stay, so that the next run can use them
/// again. tools/large-check.sh repeats the checks on files that are already there.
/// </summary>
public class LargeScanTests(ITestOutputHelper output)
{
    private static string BenchFolder()
    {
        var folder = Environment.GetEnvironmentVariable("SUKOD_BENCH_DIR");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "SUKOD_BENCH_DIR is not set.");
        return Path.GetFullPath(folder!);
    }

    private GeneratedFiles LargeFiles()
    {
        var count = int.Parse(Environment.GetEnvironmentVariable("SUKOD_BENCH_FILES") ?? "1000000");
        var files = new GeneratedFiles(Path.Join(BenchFolder(), $"files-{count}"), count);
        output.WriteLine($"Files are in {files.Root} and stay there");
        files.Create();
        return files;
    }

    private static Task<ScanResult> Scan(GeneratedFiles files) => Scanner.ScanAsync(
        new ScanRequest(files.Root, AccessMode.Standard, new WindowsLister()), null, TestContext.Current.CancellationToken);

    private void WritePeak() => output.WriteLine($"Peak working set: {ByteSize.Format(Process.GetCurrentProcess().PeakWorkingSet64)}");

    private static void CheckTotals(GeneratedFiles files, ScanResult scan)
    {
        var tree = scan.Tree;
        int Count(EntryFlags flag) => Enumerable.Range(1, tree.Count - 1).Count(i => tree.Has(i, flag));
        Assert.Empty(scan.Issues);
        Assert.Equal(
            files.Count(),
            new(
                tree.FileCount(FileTree.Root), tree.FolderCount(FileTree.Root), tree.Size(FileTree.Root),
                Count(EntryFlags.Hidden), Count(EntryFlags.System), Count(EntryFlags.Protected),
                Count(EntryFlags.Link), Count(EntryFlags.HardLinkCopy)));
    }

    private static void CheckDuplicates(GeneratedFiles files, FileTree tree, DuplicateResult found)
    {
        Assert.Equal((0, 0, false), (found.Issues.Count, found.Skipped.Count, found.Cancelled));
        Assert.Equal(files.Duplicates().OrderBy(size => size.Key), found.Groups.Select(group => KeyValuePair.Create(group.Size, group.Files.Count)).OrderBy(size => size.Key));
        Assert.All(found.Groups, group => Assert.All(group.Files, i => Assert.Equal(group.Size, tree.Size(i))));
        var all = found.Groups.SelectMany(group => group.Files).ToArray();
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.Equal(found.Groups.Select(group => group.Wasted).OrderDescending(), found.Groups.Select(group => group.Wasted));
    }

    /// <summary>Every generated entry has to be in the export once, with the right type, size and attributes.</summary>
    private static void CheckExport(GeneratedFiles files, IEnumerable<(string Path, string Type, long Size, string Flags)> rows)
    {
        var missing = files.Entries().ToDictionary(entry => entry.Path);
        foreach (var row in rows)
        {
            Assert.True(missing.Remove(row.Path, out var entry), $"{row.Path} is unknown or listed twice");
            // the size of a folder is what is inside it
            Assert.Equal((entry!.Type, entry.Type == "Folder" ? row.Size : entry.Size), (row.Type, row.Size));
            var (hidden, system) = (entry.Attributes.HasFlag(FileAttributes.Hidden), entry.Attributes.HasFlag(FileAttributes.System));
            Assert.Equal(
                (hidden, system, hidden && system), (row.Flags.Contains("Hidden"), row.Flags.Contains("System"), row.Flags.Contains("Protected")));
        }

        Assert.Empty(missing);
    }

    private async Task CheckExports(GeneratedFiles files, ScanResult scan)
    {
        var cancel = TestContext.Current.CancellationToken;
        // deleted again as soon as they are closed
        using var csv = File.Create(Path.GetTempFileName(), 1 << 16, FileOptions.DeleteOnClose);
        using var json = File.Create(Path.GetTempFileName(), 1 << 16, FileOptions.DeleteOnClose);
        var clock = Stopwatch.StartNew();
        await ScanExporter.WriteCsvAsync(scan, csv, cancel);
        output.WriteLine($"CSV: {clock.ElapsedMilliseconds:N0} ms, {ByteSize.Format(csv.Length)}");
        clock.Restart();
        await ScanExporter.WriteJsonAsync(scan, json, cancel);
        output.WriteLine($"JSON: {clock.ElapsedMilliseconds:N0} ms, {ByteSize.Format(json.Length)}");
        WritePeak();

        csv.Position = json.Position = 0;
        using var reader = new StreamReader(csv);
        // generated names need no quotes; only a list of flags has a comma
        var rows = Lines(reader).Select(line => line.Split(',', 6)).ToArray();
        Assert.Equal((files.Root, "Scan", $"{files.Count().Size}"), (rows[1][0], rows[1][1], rows[1][2]));
        CheckExport(files, rows.Skip(2).Select(row => (row[0], row[1], long.Parse(row[2]), row[5])));

        using var document = await JsonDocument.ParseAsync(json, cancellationToken: cancel);
        Assert.True(document.RootElement.GetProperty("complete").GetBoolean());
        Assert.Equal(files.Count().Size, document.RootElement.GetProperty("size").GetInt64());
        CheckExport(files, document.RootElement.GetProperty("entries").EnumerateArray().Select(entry => (
            entry.GetProperty("path").GetString()!,
            CultureInfo.InvariantCulture.TextInfo.ToTitleCase(entry.GetProperty("type").GetString()!),
            entry.GetProperty("size").GetInt64(),
            entry.TryGetProperty("flags", out var flags) ? flags.GetString()! : "")));

        static IEnumerable<string> Lines(StreamReader reader)
        {
            while (reader.ReadLine() is { } line)
                yield return line;
        }
    }

    [Fact]
    public async Task A_small_tree_is_scanned_matched_and_exported_exactly()
    {
        using var folder = new Windows.TestFolder();
        var files = new GeneratedFiles(folder["files"], 2000);
        files.Create();

        var scan = await Scan(files);

        CheckTotals(files, scan);
        CheckDuplicates(files, scan.Tree, await DuplicateFinder.FindAsync(scan.Tree, new WindowsLister(), null, TestContext.Current.CancellationToken));
        await CheckExports(files, scan);
    }

    [Fact(Explicit = true)]
    public async Task Duplicates_in_a_large_tree_are_found_exactly()
    {
        var files = LargeFiles();
        var tree = (await Scan(files)).Tree;
        var lister = new WindowsLister();
        var progress = new Last<DuplicateProgress>();

        var clock = Stopwatch.StartNew();
        var found = await DuplicateFinder.FindAsync(tree, lister, progress, TestContext.Current.CancellationToken);
        output.WriteLine(
            $"Duplicates: {clock.Elapsed.TotalSeconds:N1} s, {found.Groups.Sum(group => group.Files.Count):N0} files in {found.Groups.Count:N0} groups, "
            + $"{ByteSize.Format(progress.Value!.BytesRead)} read");
        WritePeak();
        CheckDuplicates(files, tree, found);

        using var stop = new CancellationTokenSource();
        progress.Value = null;
        var running = DuplicateFinder.FindAsync(tree, lister, progress, stop.Token);
        // not by time, because the second search is much faster
        while (!running.IsCompleted && !(progress.Value is { BytesRead: > 0 } now && now.FilesDone >= now.FilesTotal / 4))
            await Task.Delay(5, TestContext.Current.CancellationToken);
        var time = await stop.CancelAndTimeAsync(running);
        output.WriteLine($"Cancel after a quarter: {time} ms");
        Assert.True((await running).Cancelled);
        Assert.InRange(time, 0, 1000);
    }

    [Fact(Explicit = true)]
    public async Task A_large_tree_is_exported_exactly()
    {
        var files = LargeFiles();
        await CheckExports(files, await Scan(files));
    }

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
        var files = LargeFiles();
        var cancel = TestContext.Current.CancellationToken;
        var request = new ScanRequest(files.Root, AccessMode.Standard, new WindowsLister());

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var scan = await Scanner.ScanAsync(request, null, cancel);
        var peak = Process.GetCurrentProcess().PeakWorkingSet64;
        var held = GC.GetTotalMemory(forceFullCollection: true) - before;
        var tree = scan.Tree;
        output.WriteLine($"Scan: {scan.Duration.TotalSeconds:N2} s, {scan.Tree.FileCount(FileTree.Root) / scan.Duration.TotalSeconds:N0} files per second");
        output.WriteLine($"Memory: {held / (double)tree.Count:N1} bytes per entry, {ByteSize.Format(peak)} peak working set");

        CheckTotals(files, scan);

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

        var progress = new Last<ScanProgress>();
        foreach (var part in new[] { 0.5, 0.95, 1 })
        {
            using var stop = new CancellationTokenSource();
            var running = Scanner.ScanAsync(new ScanRequest(@"X:\", AccessMode.Standard, lister), progress, stop.Token);
            while (!running.IsCompleted && ((progress.Value?.Files ?? 0) < part * folders * filesPerFolder || part == 1))
                await Task.Delay(5, TestContext.Current.CancellationToken);
            var time = await stop.CancelAndTimeAsync(running);
            var scan = await running;
            output.WriteLine($"Cancel after {part:P0}: {time} ms, {scan.Tree.Count:N0} entries, scan took {scan.Duration.TotalSeconds:N2} s");
            Assert.InRange(time, 0, 1000);
            progress.Value = null;
            if (part == 1)
                await TimeEverything(scan, scan.Tree);
        }

        WritePeak();
    }

    private sealed class Last<T> : IProgress<T>
    {
        public T? Value { get; set; }

        public void Report(T value) => Value = value;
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
