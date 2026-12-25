using System.Diagnostics;
using Sukod.Core;

namespace Sukod.Tests;

/// <summary>
/// Speed and memory on generated files. Only runs when asked for, with a folder for the files:
/// SUKOD_BENCH_DIR=D:\new-folder dotnet test --project tests/Sukod.Tests -c Release --explicit only --filter-class "*LargeScan*"
/// SUKOD_BENCH_FILES sets the number of files, 1,000,000 by default. The files stay, so that the next run can use them again.
/// </summary>
public class LargeScanTests(ITestOutputHelper output)
{
    private const int FilesPerFolder = 100;

    private static readonly string[] Extensions = [".jpg", ".mp4", ".txt", ".cs", ".dll", ".zip", "", ".log", ".mp3", ".unknown"];

    private static readonly byte[] Content = new byte[1 << 20];

    private sealed record Totals(int Files, int Folders, long Size, int Hidden, int System, int Protected);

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
        var expected = new Totals(files, folders - 1, 0, 0, 0, 0);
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
        File.WriteAllText(marker, "");
        output.WriteLine($"Created {files:N0} files in {clock.Elapsed.TotalSeconds:N1} s");
        return expected;
    }

    // the first run includes the time to compile the code
    private void Time<T>(string what, Func<T> work)
    {
        var times = new double[5];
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
        var request = new ScanRequest(root, AccessMode.Standard, new PortableLister());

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
                Count(EntryFlags.Hidden), Count(EntryFlags.System), Count(EntryFlags.Protected)));

        // the second scan has everything in the system's cache
        var again = await Scanner.ScanAsync(request, null, cancel);
        output.WriteLine($"Second scan: {again.Duration.TotalSeconds:N2} s");
        foreach (var part in new[] { 0.1, 0.5, 0.9 })
        {
            using var stop = new CancellationTokenSource();
            var running = Scanner.ScanAsync(request, null, stop.Token);
            await Task.Delay(again.Duration * part, cancel);
            var clock = Stopwatch.StartNew();
            await stop.CancelAsync();
            var stopped = await running;
            output.WriteLine($"Cancel after {part:P0}: {clock.ElapsedMilliseconds} ms, {stopped.Tree.Count:N0} entries kept");
            Assert.InRange(clock.ElapsedMilliseconds, 0, 1000);
        }

        var everything = EntryFilter.Everything;
        Time("By category", () => TreeQueries.ByCategory(tree, everything));
        Time("By extension", () => TreeQueries.ByExtension(tree, everything));
        Time("By age", () => TreeQueries.ByAge(tree, everything, DateTime.UtcNow));
        Time("By size", () => TreeQueries.BySize(tree, everything));
        Time("By attribute", () => TreeQueries.ByAttribute(tree));
        Time("Largest 1000", () => TreeQueries.Largest(tree, 1000, everything));
        Time("Filtered sizes", () => TreeQueries.FilteredSizes(tree, new EntryFilter { Exclude = EntryFlags.Hidden }));
        Time("Search for text", () => TreeQueries.Search(tree, new EntryFilter { Text = "99" }, SortBy.Size, true, cancel));
        Time("Everything by name", () => TreeQueries.Search(tree, everything, SortBy.Name, false, cancel));
        Time("Compare", () => ScanComparison.Compare(tree, again.Tree, cancel));

        using var saved = new MemoryStream();
        var clockSaved = Stopwatch.StartNew();
        await SavedScans.SaveAsync(scan, saved, cancel);
        output.WriteLine($"Save: {clockSaved.ElapsedMilliseconds:N0} ms, {ByteSize.Format(saved.Length)}");
        saved.Position = 0;
        clockSaved.Restart();
        var loaded = await SavedScans.LoadAsync(saved, cancel);
        output.WriteLine($"Load: {clockSaved.ElapsedMilliseconds:N0} ms");
        Assert.Equal(expected.Size, loaded.Tree.Size(FileTree.Root));
        clockSaved.Restart();
        await ScanExporter.WriteCsvAsync(scan, Stream.Null, cancel);
        output.WriteLine($"CSV: {clockSaved.ElapsedMilliseconds:N0} ms");
        clockSaved.Restart();
        await ScanExporter.WriteJsonAsync(scan, Stream.Null, cancel);
        output.WriteLine($"JSON: {clockSaved.ElapsedMilliseconds:N0} ms");
        output.WriteLine($"Files are in {root} and stay there");
    }

    [Fact(Explicit = true)]
    public async Task Many_files_from_one_large_folder_are_deleted()
    {
        const int files = 100_000, deleted = 1_000;
        var root = Path.Join(BenchFolder(), $"one-folder-{Guid.NewGuid():N}");
        output.WriteLine($"Files are in {root} and stay there");
        Directory.CreateDirectory(root);
        Parallel.For(0, files, i => File.WriteAllBytes(Path.Join(root, $"file {i}"), []));
        var cancel = TestContext.Current.CancellationToken;
        var lister = new PortableLister();
        var tree = (await Scanner.ScanAsync(new ScanRequest(root, AccessMode.Standard, lister), null, cancel)).Tree;
        var platform = new DeleteOnlyIn(root);

        var plan = Deletion.Plan(tree, Enumerable.Range(0, deleted).Select(i => 1 + i * (files / deleted)), platform);
        var clock = Stopwatch.StartNew();
        var report = await Deletion.ExecuteAsync(tree, plan, platform, lister, allowPermanent: true, null, cancel);

        output.WriteLine($"Delete: {clock.Elapsed.TotalSeconds:N1} s");
        Assert.Equal(deleted, report.Deleted.Count);
        Assert.Equal(files - deleted, Directory.EnumerateFiles(root).Count());
    }
}
