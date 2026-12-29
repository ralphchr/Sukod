using Avalonia.Threading;
using Sukod.Core;
using Sukod.UI;

namespace Sukod.Tests;

/// <summary>A device with generated files that exist only in memory.</summary>
public sealed class SamplePlatform : IPlatform, IDisposable
{
    public const string Drive = @"S:\";

    private const long GB = 1L << 30;

    public SamplePlatform() => Directory.CreateDirectory(DataFolder);

    public SampleDrive Files { get; init; } = new();

    public AccessRequestResult Answer { get; set; } = AccessRequestResult.Declined;

    /// <summary>Replaces <see cref="Answer"/> to hold back the answer or to fail.</summary>
    public Func<Task<AccessRequestResult>>? Ask { get; set; }

    public List<AccessMode> Requests { get; } = [];

    public IReadOnlyList<AccessModeInfo> Modes { get; set; } =
    [
        new(AccessMode.Standard, "Limited", AccessState.Granted, "Everything your account can open. System folders stay closed."),
        new(AccessMode.Full, "Full access", AccessState.NeedsApproval, "Also reads protected system folders. Windows asks for permission first."),
    ];

    /// <summary>Thrown when the access is read.</summary>
    public Exception? AccessFailure { get; set; }

    public IReadOnlyList<AccessModeInfo> GetAccessModes() => AccessFailure is null ? Modes : throw AccessFailure;

    public Task<AccessRequestResult> RequestAccessAsync(AccessMode mode, string? scanPath)
    {
        Requests.Add(mode);
        return Ask?.Invoke() ?? Task.FromResult(Answer);
    }

    public string? StartupScanPath { get; set; }

    public IReadOnlyList<ScanLocation> GetLocations(AccessMode mode) => Locations;

    public IReadOnlyList<ScanLocation> Locations { get; set; } =
    [
        new(Drive, "System drive", LocationKind.Drive, new DriveUsage(953 * GB, 407 * GB)),
        new(@"M:\", "Media", LocationKind.Drive, new DriveUsage(1863 * GB, 1210 * GB)),
        new(@"U:\", "Backup stick", LocationKind.RemovableDrive, new DriveUsage(119 * GB, 6 * GB)),
    ];

    public DriveUsage? GetUsage(string path) => GetLocations(AccessMode.Standard).FirstOrDefault(place => place.Path == path)?.Usage;

    /// <summary>Thrown when a scan starts.</summary>
    public Exception? Failure { get; set; }

    public int Scans { get; private set; }

    public IFileLister CreateLister(AccessMode mode)
    {
        Scans++;
        return Failure is null ? Files : throw Failure;
    }

    public IFileRemover Remover => Files;

    public ProtectedPaths ProtectedPaths { get; } = new([@"S:\Windows"], [@"S:\pagefile.sys"]);

    public string[] Synced { get; set; } = [];

    /// <summary>The real list is read from the registry every time.</summary>
    public int SyncedReads { get; private set; }

    public IReadOnlyList<string> SyncedFolders
    {
        get
        {
            Assert.False(Dispatcher.UIThread.CheckAccess());
            SyncedReads++;
            return Synced;
        }
    }

    /// <summary>Set it to play an Android phone.</summary>
    public AccessState? AppUsageState { get; set; }

    public int AppRequests { get; private set; }

    public Func<AppUsageList>? Apps { get; set; }

    public Task<AccessRequestResult> RequestAppUsageAsync()
    {
        AppRequests++;
        return Ask?.Invoke() ?? Task.FromResult(Answer);
    }

    public Task<AppUsageList> GetAppUsageAsync(CancellationToken cancel) => Task.Run(
        () => AppUsageState == AccessState.Granted ? Apps!() : throw new UnauthorizedAccessException("Usage access is turned off."), cancel);

    /// <summary>A finished scan of a tree that a test made itself.</summary>
    public static OpenScan Scan(
        FileTree tree, DateTimeOffset? at = null, AccessMode mode = AccessMode.Full, bool cancelled = false, DriveUsage? usage = null, params ScanIssue[] issues) => new(new ScanResult
    {
        Tree = tree, Mode = mode, Issues = issues, HasSizeOnDisk = true, FoundOnDisk = 0, Cancelled = cancelled, Usage = usage,
        StartedAt = at ?? DateTimeOffset.Now, Duration = TimeSpan.Zero,
    }, "Sample");

    public string DataFolder { get; } = Path.Combine(Path.GetTempPath(), "sukod-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(DataFolder, true);
}

/// <summary>About 30,000 generated files with made-up names, always the same ones.</summary>
public sealed class SampleDrive : IFileLister, IFileRemover
{
    private const long MB = 1L << 20;
    private const EntryFlags Protected = EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected;

    private readonly Dictionary<string, List<NewEntry>> _folders = [];
    private readonly Random _random = new(7);

    public SampleDrive()
    {
        var root = Folder(@"S:\");
        root.Add(Entry("pagefile.sys", 24576 * MB, Protected));
        root.Add(Entry("hiberfil.sys", 12900 * MB, Protected));
        Closed(@"S:\", "System Volume Information", Protected);
        Closed(@"S:\", "Recovery", EntryFlags.Hidden);
        Tree(@"S:\", "Videos", 3, 40, [".mp4", ".mkv", ".mov"], 900 * MB);
        Tree(@"S:\", "Games", 5, 60, [".pak", ".dll", ".exe", ".bin"], 60 * MB);
        Tree(@"S:\", "Windows", 9, 140, [".dll", ".sys", ".exe", ".mui"], 3 * MB, EntryFlags.System);
        Tree(@"S:\", "Photos", 8, 160, [".jpg", ".png", ".raw"], 14 * MB);
        Tree(@"S:\", "Music", 6, 60, [".flac", ".mp3"], 18 * MB);
        Tree(@"S:\", "Documents", 4, 50, [".pdf", ".docx", ".xlsx", ".txt"], 3 * MB);
        Tree(@"S:\", "Projects", 6, 90, [".cs", ".json", ".zip", ".js"], 1 * MB);
        Tree(@"S:\", "Archives", 2, 25, [".zip", ".7z", ".iso"], 420 * MB);
        Tree(@"S:\", "Cloud files", 2, 30, [".docx", ".mp4"], 40 * MB, EntryFlags.CloudOnly);
        Tree(@"S:\", ".cache", 5, 120, [".bin", ".tmp", ""], 2 * MB, EntryFlags.Hidden);
        root.Add(new NewEntry("Old profile", 0, 0, 0, EntryFlags.Folder | EntryFlags.Link));
        root.Add(Entry("Readme.txt", 1840, EntryFlags.None));
    }

    /// <summary>Makes every folder take a moment, so a test can look at a running scan.</summary>
    public ManualResetEventSlim? Gate { get; init; }

    public bool ReportsSizeOnDisk => true;

    public void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel)
    {
        if (folder != @"S:\")
            Gate?.Wait(cancel);
        if (!_folders.TryGetValue(folder, out var content))
            throw new UnauthorizedAccessException("Access to the path is denied.");
        entries.AddRange(content);
    }

    public Stream OpenRead(string path) => throw new NotSupportedException();

    /// <summary>False makes everything here permanent, as on Android.</summary>
    public bool HasRecycleBin { get; set; } = true;

    /// <summary>A path that refuses to be deleted.</summary>
    public string? Locked { get; set; }

    /// <summary>Items that this refuses are permanent. It may take its time, as the real check does for large folders.</summary>
    public Func<string, bool>? FitsInBin { get; set; }

    public bool CanRecycle(string path)
    {
        Assert.False(Dispatcher.UIThread.CheckAccess());
        return HasRecycleBin && FitsInBin?.Invoke(path) != false;
    }

    /// <summary>Holds an item halfway into the bin.</summary>
    public ManualResetEventSlim? Recycling { get; set; }

    public bool IsRecycling { get; private set; }

    public void Recycle(string path)
    {
        IsRecycling = true;
        Recycling?.Wait(TimeSpan.FromSeconds(30));
        Assert.True(HasRecycleBin && FitsInBin?.Invoke(path) != false);
        TakeOut(path);
        foreach (var inside in _folders.Keys.Where(folder => folder == path || folder.StartsWith(path + '\\')).ToArray())
            _folders.Remove(inside);
    }

    public void DeletePermanently(string path, in NewEntry expected)
    {
        if (_folders.TryGetValue(path, out var content))
        {
            Assert.Empty(content);
            _folders.Remove(path);
        }

        TakeOut(path);
    }

    private void TakeOut(string path)
    {
        if (path == Locked)
            throw new IOException("The file is open.");
        var cut = path.LastIndexOf('\\');
        Assert.Equal(1, _folders[cut < 3 ? path[..3] : path[..cut]].RemoveAll(entry => entry.Name == path[(cut + 1)..]));
    }

    private List<NewEntry> Folder(string path)
    {
        if (!_folders.TryGetValue(path, out var content))
            _folders[path] = content = [];
        return content;
    }

    private void Closed(string parent, string name, EntryFlags flags) =>
        Folder(parent).Add(new NewEntry(name, 0, 0, 0, flags | EntryFlags.Folder));

    private void Tree(string parent, string name, int folders, int files, string[] types, long size, EntryFlags flags = default, int depth = 0)
    {
        var folderFlags = depth == 0 || flags == EntryFlags.System ? flags & ~EntryFlags.CloudOnly : default;
        Folder(parent).Add(new NewEntry(name, 0, 0, Date(), folderFlags | EntryFlags.Folder));
        var path = parent.EndsWith('\\') ? parent + name : $@"{parent}\{name}";
        var content = Folder(path);
        for (var i = 1; i <= files; i++)
        {
            var type = types[_random.Next(types.Length)];
            content.Add(Entry($"{name.TrimStart('.')} {i:000}{type}", (long)(size * Math.Pow(_random.NextDouble(), 3) * 3) + 200, depth == 0 ? flags : flags & EntryFlags.CloudOnly));
        }

        if (depth == 2)
            return;
        for (var i = 1; i <= folders; i++)
            Tree(path, $"{name.TrimStart('.')} part {i}", folders, files / 2, types, size, flags, depth + 1);
    }

    private NewEntry Entry(string name, long size, EntryFlags flags) =>
        new(name, size, (flags & EntryFlags.CloudOnly) != 0 ? 0 : (size + 4095) / 4096 * 4096, Date(), flags);

    private uint Date() => FileTree.ToSeconds(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-_random.Next(1500)));
}
