using System.Text;
using Sukod.Core;

namespace Sukod.Tests;

/// <summary>
/// A disk for pictures, with invented files that exist only in memory. Always the same ones, so the pictures can be made
/// again.
/// </summary>
internal sealed class SampleDisk(string root) : IFileLister, IFileRemover
{
    public const long MB = 1L << 20;
    public const long GB = 1L << 30;

    private readonly Dictionary<string, List<NewEntry>> _folders = new() { [root] = [] };
    private readonly Dictionary<string, string> _content = [];
    private readonly Dictionary<string, ScanIssue> _closed = [];
    private readonly Random _random = new(11);

    private char Separator => root.StartsWith('/') ? '/' : '\\';

    public bool ReportsSizeOnDisk => true;

    /// <summary>Android has none.</summary>
    public bool HasRecycleBin => Separator == '\\';

    /// <summary>Folders and files whose names have this in them wait for <see cref="Gate"/>.</summary>
    public string? Slow { get; set; }

    public ManualResetEventSlim Gate { get; } = new(true);

    /// <summary>A name that another program holds open.</summary>
    public string? InUse { get; set; }

    /// <summary>Many files that share a size. The names count up, and the dates lie in one year.</summary>
    /// <param name="name">With the number of the file in it, like "Beach day {0:00}.mp4".</param>
    public SampleDisk Files(string folder, int count, string name, double gigabytes, int year = 2025, EntryFlags flags = default)
    {
        var weights = Enumerable.Range(0, count).Select(_ => 0.25 + 3 * Math.Pow(_random.NextDouble(), 3)).ToArray();
        for (var i = 0; i < count; i++)
            File($"{folder}/{string.Format(name, i + 1)}", weights[i] / weights.Sum() * gigabytes * 1024, year, flags);
        return this;
    }

    /// <param name="copyOf">The file with the same content. Everything else is different from any other file.</param>
    public SampleDisk File(string path, double megabytes, int year = 2025, EntryFlags flags = default, string? copyOf = null)
    {
        var size = copyOf is null ? (long)(megabytes * MB) + _random.Next(4096) : Entry(Full(copyOf)).Size;
        var (folder, name) = Split(Full(path));
        Folder(folder).Add(new NewEntry(name, size, flags.HasFlag(EntryFlags.CloudOnly) ? 0 : (size + 4095) / 4096 * 4096, Date(year), flags));
        _content[Full(path)] = copyOf ?? path;
        return this;
    }

    public SampleDisk Empty(string path, EntryFlags flags = default)
    {
        Folder(Full(path), flags);
        return this;
    }

    public SampleDisk Closed(string path, IssueReason reason, string detail, EntryFlags flags = default)
    {
        Folder(Full(path), flags);
        _closed[Full(path)] = new ScanIssue(Full(path), reason, detail);
        return this;
    }

    /// <summary>Listed as a link to nothing, the way the app lists a place that it leaves out.</summary>
    public SampleDisk LeftOut(string path, string detail) => Closed(path, IssueReason.LeftOut, detail, EntryFlags.Link);

    /// <summary>What a scan finds, with a time that is always the same.</summary>
    /// <param name="stoppedAt">A folder that a stopped scan never got to read.</param>
    public ScanResult Scan(DriveUsage usage, int daysAgo = 0, string? stoppedAt = null, AccessMode mode = AccessMode.Standard)
    {
        var tree = new FileTree(root);
        var next = new Queue<(int Index, string Path)>([(FileTree.Root, root)]);
        while (next.TryDequeue(out var folder))
        {
            var content = _folders[folder.Path].Select(entry =>
                entry.Name == stoppedAt || _closed.TryGetValue(PathOf(entry), out var issue) && issue.Reason != IssueReason.LeftOut
                    ? entry with { Flags = entry.Flags | EntryFlags.Unreadable } : entry).ToArray();
            if (content.Length == 0)
                continue;
            var first = tree.AddChildren(folder.Index, content);
            for (var i = 0; i < content.Length; i++)
            {
                if (content[i].Flags.HasFlag(EntryFlags.Folder) && content[i].Name != stoppedAt)
                    next.Enqueue((first + i, PathOf(content[i])));
            }

            string PathOf(NewEntry entry) => $"{folder.Path.TrimEnd(Separator)}{Separator}{entry.Name}";
        }

        tree.Complete();
        return new ScanResult
        {
            Tree = tree, Issues = [.. _closed.Values], Mode = mode, Cancelled = stoppedAt is not null, HasSizeOnDisk = true, Usage = usage,
            FoundOnDisk = tree.Allocated(FileTree.Root), Duration = TimeSpan.FromSeconds(47),
            StartedAt = new DateTimeOffset(new DateTime(2026, 12, 29, 10, 24, 0, DateTimeKind.Local)).AddDays(-daysAgo),
        };
    }

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        if (Slow is not null && folder.Contains(Slow))
            Gate.Wait(cancel);
        if (_closed.TryGetValue(folder, out var issue))
            issues.Add(issue);
        entries.AddRange(_folders[folder]);
    }

    public Stream OpenRead(string path)
    {
        if (Slow is not null && path.Contains(Slow))
            Gate.Wait();
        return new FilledUp(Encoding.UTF8.GetBytes(_content[path]), Entry(path).Size);
    }

    public bool CanRecycle(string path) => HasRecycleBin;

    public void Recycle(string path) => TakeOut(path);

    public void DeletePermanently(string path, in NewEntry expected) => TakeOut(path);

    private void TakeOut(string path)
    {
        Gate.Wait();
        if (InUse is not null && path.EndsWith(InUse))
            throw new IOException("The file is open in another program.");
        var (folder, name) = Split(path);
        _folders[folder].RemoveAll(entry => entry.Name == name);
    }

    private List<NewEntry> Folder(string path, EntryFlags flags = default)
    {
        if (_folders.TryGetValue(path, out var content))
            return content;
        var (parent, name) = Split(path);
        Folder(parent).Add(new NewEntry(name, 0, 0, Date(2025), flags | EntryFlags.Folder));
        return _folders[path] = [];
    }

    private NewEntry Entry(string path) => _folders[Split(path).Folder].Single(entry => entry.Name == Split(path).Name);

    private string Full(string path) => $"{root.TrimEnd(Separator)}{Separator}{path.Replace('/', Separator)}";

    private (string Folder, string Name) Split(string path)
    {
        var cut = path.LastIndexOf(Separator);
        return (path[..cut].Length <= root.TrimEnd(Separator).Length ? root : path[..cut], path[(cut + 1)..]);
    }

    private uint Date(int year) => FileTree.ToSeconds(new DateTime(year, 1, 8, 9, 0, 0, DateTimeKind.Utc).AddDays(_random.Next(340)));

    /// <summary>A second drive in a Windows computer.</summary>
    public static SampleDisk Computer()
    {
        const EntryFlags hidden = EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected;
        var disk = new SampleDisk(@"D:\")
            .Files("Videos/Holiday 2024", 38, "Beach day {0:00}.mp4", 61, 2024)
            .Files("Videos/Holiday 2023", 29, "Mountain hike {0:00}.mp4", 43, 2023)
            .Files("Videos/Drone flights", 17, "Flight over the lake {0:00}.mp4", 48)
            .Files("Videos/Concerts", 9, "Summer concert {0}.mkv", 34, 2022)
            .Files("Videos/Screen recordings", 64, "Recording {0:000}.mp4", 27, 2026)
            .Files("Videos/Birthday party", 12, "Birthday party {0:00}.mov", 22, 2021)
            .File("Videos/Wedding film, final cut.mov", 13_480, 2022)
            .Files("Games/Sky Racer 3/Tracks", 46, "track_{0:000}.pak", 58, 2026)
            .Files("Games/Sky Racer 3/Sounds", 210, "engine_{0:000}.bank", 9.6, 2026)
            .Files("Games/Castle Builder/Data", 120, "level_{0:000}.pak", 44)
            .Files("Games/Farm Valley/Content", 88, "season_{0:000}.pak", 31, 2024)
            .Files("Games/Puzzle Garden", 340, "puzzle_{0:000}.dat", 8.7, 2023)
            .Files("Games/Shader cache", 4200, "{0:00000}.bin", 14.2, 2026)
            .Files("Photos/2026", 1240, "DSC_{0:0000}.jpg", 11.8, 2026)
            .Files("Photos/2025", 2130, "DSC_{0:0000}.jpg", 19.4)
            .Files("Photos/2024", 1870, "DSC_{0:0000}.jpg", 16.9, 2024)
            .Files("Photos/2023", 960, "DSC_{0:0000}.jpg", 8.1, 2023)
            .Files("Photos/Raw", 410, "IMG_{0:0000}.raw", 38.6)
            .File("Photos/Raw/Sunset panorama.raw", 184, 2024)
            .File("Backups/Laptop image.vhdx", 38_900, 2025)
            .Files("Backups/Phone", 6, "Phone backup {0}.zip", 26.5, 2026)
            .File("Backups/Old projects.7z", 9_340, 2021)
            .Files("Music/Morning songs", 14, "{0:00} Morning song.flac", 5.2, 2020)
            .Files("Music/Road trip", 220, "{0:000} Road trip.mp3", 2.1, 2022)
            .Files("Music/Live recordings", 24, "Band practice {0:00}.wav", 18.3, 2024)
            .Files("Documents/Invoices", 380, "Invoice {0:0000}.pdf", 0.6)
            .Files("Documents/Manuals", 42, "Manual {0:00}.pdf", 1.9, 2022)
            .Files("Documents/Letters", 260, "Letter {0:000}.docx", 0.2, 2024)
            .Files("Projects/Weather station/node_modules", 8600, "module_{0:0000}.js", 1.3, 2026)
            .Files("Projects/Garden planner", 740, "plan_{0:000}.json", 0.4, 2026)
            .Files("Projects/Garden planner/Models", 32, "Shed {0:00}.obj", 5.6, 2026)
            .File("Downloads/Desktop system.iso", 4_820, 2026)
            .File("Downloads/Map data.zip", 412, 2026)
            .Files("Downloads", 74, "Setup {0:00}.exe", 11.4)
            .Files("Cloud files/Shared", 46, "Team recording {0:00}.mp4", 18.2, 2025, EntryFlags.CloudOnly)
            .File("pagefile.sys", 16_384, 2026, hidden)
            .Closed("System Volume Information", IssueReason.AccessDenied, "Access to the path is denied.", hidden)
            .Closed("Windows.old", IssueReason.AccessDenied, "Access to the path is denied.", EntryFlags.System)
            .File("Videos/Drone flights/Flight over the forest.mp4", 384);
        foreach (var folder in new[] { "Backups/Drone clips", "Downloads" })
            disk.File($"{folder}/Flight over the forest.mp4", 0, 2026, copyOf: "Videos/Drone flights/Flight over the forest.mp4");
        disk.File("Projects/Garden planner/Map data.zip", 0, 2025, copyOf: "Downloads/Map data.zip");
        foreach (var folder in new[] { "Photos/2024", "Backups/Best photos", "Documents/Calendar" })
            disk.File($"{folder}/Sunset panorama.raw", 0, 2025, copyOf: "Photos/Raw/Sunset panorama.raw");
        return disk;
    }

    /// <summary>The same drive a few weeks later, for a comparison.</summary>
    public static SampleDisk ComputerBefore()
    {
        var disk = Computer();
        disk._folders[@"D:\Videos"].RemoveAll(entry => entry.Name == "Screen recordings");
        disk._folders[@"D:\Photos"].RemoveAll(entry => entry.Name == "2026");
        disk._folders[@"D:\Downloads"].RemoveAll(entry => entry.Name == "Desktop system.iso");
        return disk.Files("Games/Moon Base/Data", 70, "sector_{0:000}.pak", 36.4, 2024).Files("Downloads/Old installers", 18, "Setup {0:00}.msi", 6.8, 2023);
    }

    public static SampleDisk Phone(string root = "/storage/emulated/0")
    {
        var disk = new SampleDisk(root)
            .Files("DCIM/Camera", 2350, "IMG_{0:0000}.jpg", 17.8, 2026)
            .Files("DCIM/Camera", 164, "VID_{0:000}.mp4", 24.6, 2026)
            .Files("Movies/Offline", 9, "Film night {0}.mp4", 11.7)
            .Files("Music/Road trip", 220, "{0:000} Road trip.mp3", 2.1, 2022)
            .Files("Music/Morning songs", 14, "{0:00} Morning song.flac", 3.4, 2020)
            .Files("Podcasts", 38, "Episode {0:00}.mp3", 2.2, 2026)
            .Files("Download", 61, "Document {0:00}.pdf", 1.3, 2026)
            .File("Download/Map of the island.zip", 212, 2026)
            .File("Documents/Map of the island.zip", 0, 2025, copyOf: "Download/Map of the island.zip")
            .Files("Pictures/Screenshots", 910, "Screenshot_{0:0000}.png", 1.4, 2026)
            .Files("Recordings", 27, "Voice note {0:00}.m4a", 0.8, 2026)
            .Files("Android/media/Messages/Voice notes", 1300, "note_{0:0000}.opus", 0.9, 2026)
            .Files("Android/media/Messages/Videos", 210, "clip_{0:000}.mp4", 5.3, 2026)
            .File("DCIM/Camera/Lake at dawn.mp4", 148, 2026);
        disk.File("Movies/Lake at dawn.mp4", 0, 2026, copyOf: "DCIM/Camera/Lake at dawn.mp4");
        disk.File("Download/Lake at dawn.mp4", 0, 2026, copyOf: "DCIM/Camera/Lake at dawn.mp4");
        foreach (var name in new[] { "data", "obb" })
            disk.Closed($"Android/{name}", IssueReason.BlockedBySystem, "Android hides the files of other apps.");
        return disk;
    }

    /// <summary>A whole phone as root sees it, where some places are left out on purpose.</summary>
    public static SampleDisk Device() => new SampleDisk("/")
        .Files("data/app", 64, "base_{0:00}.apk", 21.4)
        .Files("data/data", 480, "store_{0:000}.db", 13.2, 2026)
        .Files("data/media/0/DCIM/Camera", 2514, "IMG_{0:0000}.jpg", 42.4, 2026)
        .Files("data/media/0/Movies", 9, "Film night {0}.mp4", 11.7)
        .Files("system/framework", 90, "framework_{0:00}.jar", 1.9, 2024)
        .Files("vendor/lib64", 210, "lib_{0:000}.so", 1.2, 2024)
        .Closed("metadata", IssueReason.AccessDenied, "Permission denied")
        .LeftOut("dev", "This is kept in memory and not on the storage.")
        .LeftOut("proc", "This is made up by the system (proc) and takes no storage.")
        .LeftOut("sys", "This is made up by the system (sysfs) and takes no storage.");

    /// <summary>Whatever is hard to fit: the longest names, the widest numbers and nothing at all.</summary>
    public static SampleDisk Extreme(string root)
    {
        var name = "Interview with the whole team about the garden project, second recording after the lunch break, final cut with subtitles";
        return new SampleDisk(root)
            .File($"{name}.mp4", 1000.0 * 1024)
            .File($"{name.Replace("second", "third")}.mp4", 999.9 * 1024)
            .File($"{name} and everything that was left out of the first version/{name}.mp4", 1023.9)
            .File("Donaudampfschifffahrtsgesellschaftskapitänskajütenschlüsselbundverzeichnisprüfungsprotokollarchivsicherung.zip", 987.6)
            .Files("Many small files", 12_345, "{0}", 1.1)
            .Empty("Empty folder");
    }
}
