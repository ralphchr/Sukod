namespace Sukod.Core;

public enum IssueReason
{
    AccessDenied,
    InUse,
    /// <summary>The entry was gone by the time it was read.</summary>
    Vanished,
    /// <summary>Android keeps this folder private.</summary>
    BlockedBySystem,
    ReadError,
    /// <summary>Holds no stored files, or they are counted elsewhere in the same scan. Nothing is missing.</summary>
    LeftOut,
}

/// <summary>Something that couldn't be read, with the reason from the system.</summary>
public sealed record ScanIssue(string Path, IssueReason Reason, string Detail);

public sealed record ScanProgress(
    long Files, long Folders, long Bytes, int Issues, string CurrentFolder, TimeSpan Elapsed);

/// <param name="Usage">Used space of the volume when <paramref name="Root"/> is a whole volume, otherwise null.</param>
public sealed record ScanRequest(string Root, AccessMode Mode, IFileLister Lister, DriveUsage? Usage = null);

public sealed record ScanResult
{
    /// <summary>What the place is called on screen, given by the interface. Never a path to open.</summary>
    public string Name { get; init; } = "";

    /// <summary>Completed tree.</summary>
    public required FileTree Tree { get; init; }

    public required IReadOnlyList<ScanIssue> Issues { get; init; }

    public required AccessMode Mode { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required TimeSpan Duration { get; init; }

    /// <summary>The user stopped the scan, so parts are missing.</summary>
    public bool Cancelled { get; init; }

    public bool HasSizeOnDisk { get; init; }

    public DriveUsage? Usage { get; init; }

    /// <summary>Size on disk of everything found, at the time of the scan. Later deletions don't change it.</summary>
    public required long FoundOnDisk { get; init; }

    /// <summary>Shown as "Limited": without extra access some folders are always out of reach.</summary>
    public bool IsLimited => Mode == AccessMode.Standard;

    /// <summary>How many places couldn't be read. Nothing is missing because of one that was left out on purpose.</summary>
    public int UnreadableCount => CountUnreadable(Issues);

    public bool IsComplete => !Cancelled && UnreadableCount == 0;

    /// <summary>Used space of the volume that the scan didn't find, or null when that can't be told.</summary>
    public long? Unaccounted =>
        Usage is null || Cancelled || !HasSizeOnDisk ? null : Usage.Used - FoundOnDisk;

    internal static int CountUnreadable(IEnumerable<ScanIssue> issues) => issues.Count(issue => issue.Reason != IssueReason.LeftOut);
}

public static class Scanner
{
    /// <summary>
    /// Scans with several threads. Stops within a second of a cancel and then returns what was found,
    /// marked as <see cref="ScanResult.Cancelled"/>. Folders that were not reached or not finished by then get
    /// <see cref="EntryFlags.Unreadable"/>. Throws only when the root itself can't be read.
    /// </summary>
    public static Task<ScanResult> ScanAsync(
        ScanRequest request, IProgress<ScanProgress>? progress, CancellationToken cancel) =>
        Workers.Start(() => new ScanRun(request, progress, cancel).Run());
}
