namespace Sukod.Core;

public enum AccessMode
{
    /// <summary>What the signed-in user can read on Windows, or "All files access" on Android.</summary>
    Standard,
    /// <summary>Windows administrator rights with the backup privilege.</summary>
    Full,
    /// <summary>Android without root: adds Android/data and Android/obb where possible.</summary>
    Shizuku,
    /// <summary>Android with root: adds /data and all other partitions.</summary>
    Root,
}

public enum AccessState
{
    /// <summary>Ready to use.</summary>
    Granted,
    /// <summary>Works on this device after the user approves it.</summary>
    NeedsApproval,
    /// <summary>Needs something that isn't there, such as Shizuku or a rooted phone.</summary>
    Unavailable,
}

/// <param name="Explanation">One or two plain sentences: what the mode can see, or why it isn't available.</param>
/// <param name="Experimental">True when the mode was never tested on a real setup.</param>
public sealed record AccessModeInfo(
    AccessMode Mode, string Name, AccessState State, string Explanation, bool Experimental = false);

public enum AccessRequestResult
{
    Granted,
    Declined,
    /// <summary>The app starts again with more rights and this copy closes.</summary>
    Restarting,
    /// <summary>A system settings page opened. Read the access modes again when the app is back in front.</summary>
    SettingsOpened,
}

public enum LocationKind
{
    Drive,
    RemovableDrive,
    InternalStorage,
    SdCard,
    /// <summary>The whole device, Android root mode only.</summary>
    Device,
}

public sealed record DriveUsage(long Total, long Free)
{
    public long Used => Total - Free;
}

/// <summary>Something that can be scanned as a whole.</summary>
public sealed record ScanLocation(string Path, string Name, LocationKind Kind, DriveUsage? Usage);

/// <summary>Space used by one Android app, from the system's usage statistics.</summary>
public sealed record AppUsage(string Name, string Package, long AppBytes, long DataBytes, long CacheBytes);

/// <summary>An app whose sizes couldn't be read, with the reason from the system.</summary>
public sealed record AppIssue(string Package, string Reason);

public sealed record AppUsageList(IReadOnlyList<AppUsage> Apps, IReadOnlyList<AppIssue> Missing);

/// <summary>Paths that must never be deleted. They cover everything inside them.</summary>
public sealed record ProtectedPaths(IReadOnlyList<string> Folders, IReadOnlyList<string> Files)
{
    /// <summary>
    /// Folders where programs keep their own files. These can be deleted, but are never suggested. A * stands for any one name.
    /// </summary>
    public IReadOnlyList<string> ProgramFolders { get; init; } = [];
}

/// <summary>What each app head provides to the shared code.</summary>
public interface IPlatform
{
    /// <summary>Every mode this platform knows, best last, including unavailable ones.</summary>
    IReadOnlyList<AccessModeInfo> GetAccessModes();

    /// <param name="scanPath">Folder to scan straight away if the app has to restart.</param>
    Task<AccessRequestResult> RequestAccessAsync(AccessMode mode, string? scanPath);

    /// <summary>Folder to scan on start, set when the app restarted for more access.</summary>
    string? StartupScanPath { get; }

    IReadOnlyList<ScanLocation> GetLocations(AccessMode mode);

    /// <summary>Usage of the volume when the path is a volume's root, otherwise null.</summary>
    DriveUsage? GetUsage(string path);

    IFileLister CreateLister(AccessMode mode);

    IFileRemover Remover { get; }

    ProtectedPaths ProtectedPaths { get; }

    /// <summary>
    /// Folders that a cloud service keeps in step, such as OneDrive. Deleting in them also deletes online. An empty list
    /// means that none are known, not that nothing is synced.
    /// </summary>
    IReadOnlyList<string> SyncedFolders => [];

    /// <summary>State of the optional per-app sizes, or null when the platform has none.</summary>
    AccessState? AppUsageState { get; }

    Task<AccessRequestResult> RequestAppUsageAsync();

    Task<AppUsageList> GetAppUsageAsync(CancellationToken cancel);

    /// <summary>Private folder for saved scans and settings.</summary>
    string DataFolder { get; }
}

/// <summary>Reads folders and files. Must be safe to use from many threads.</summary>
/// <remarks>
/// Failures: <see cref="UnauthorizedAccessException"/> when access is denied, <see cref="FileNotFoundException"/> or
/// <see cref="DirectoryNotFoundException"/> when it is gone, <see cref="IOException"/> with HResult 0x80070020 when
/// it is in use, and any other <see cref="IOException"/> for read errors. The message is the system's own text.
/// Paths are exact. Windows would silently turn "file." into "file", so use the \\?\ form or fail.
/// </remarks>
public interface IFileLister
{
    /// <summary>False when <see cref="NewEntry.Allocated"/> only repeats the logical size.</summary>
    bool ReportsSizeOnDisk { get; }

    /// <summary>
    /// Appends every entry directly inside a folder, hidden and system ones included.
    /// Throws when the folder can't be read; entries added before that are kept.
    /// Problems with single entries go to <paramref name="issues"/> and the entry is still added.
    /// An issue whose path is <paramref name="folder"/> itself means the list may be incomplete although
    /// nothing was thrown, for example when Android hides the content of a private folder.
    /// Checks <paramref name="cancel"/> often enough to stop within a second in huge folders.
    /// </summary>
    void List(string folder, List<NewEntry> entries, List<ScanIssue> issues, CancellationToken cancel);

    /// <summary>
    /// The entry with exactly this name, including letter case, as <see cref="List"/> reports it: a link itself, never
    /// its target, and never a download. Null only when the folder is readable in full and has no such entry.
    /// Anything unknown throws, because a deletion takes null as proof that the entry is gone.
    /// This default lists the whole folder. A direct read must compare the name that the system returns, because
    /// the system also accepts short names (PROGRA~1) and other letter case.
    /// </summary>
    NewEntry? Read(string folder, string name, CancellationToken cancel)
    {
        var entries = new List<NewEntry>();
        var issues = new List<ScanIssue>();
        List(folder, entries, issues, cancel);
        var path = Path.Join(folder, name);
        if (issues.Find(issue => issue.Path == folder || issue.Path == path) is { } problem)
            throw new IOException(problem.Detail);
        var index = entries.FindIndex(entry => entry.Name == name);
        return index < 0 ? null : entries[index];
    }

    /// <summary>Opens a file for reading without locking others out. Must fail rather than download a cloud-only file.</summary>
    Stream OpenRead(string path);
}

/// <remarks>Paths are exact, as in <see cref="IFileLister"/>. Fail when a path could mean another file.</remarks>
public interface IFileRemover
{
    /// <summary>False when the item would be deleted for good, for example on Android or on some USB drives.</summary>
    bool CanRecycle(string path);

    /// <summary>
    /// Moves a file or a whole folder to the Recycle Bin. Throws when it can't be recycled, and never deletes instead.
    /// </summary>
    void Recycle(string path);

    /// <summary>
    /// Deletes one file, one link (never its target) or one empty folder for good. Opens the item once, without
    /// following links and without letting others write, and compares kind, size, date and (when not 0) file id with
    /// <paramref name="expected"/> on that same handle. Throws <see cref="IOException"/> when anything differs, and only
    /// then deletes through that handle. The date of a folder is not compared. Throws when a folder isn't empty, so
    /// nothing unseen can be deleted along with it.
    /// </summary>
    void DeletePermanently(string path, in NewEntry expected);
}
