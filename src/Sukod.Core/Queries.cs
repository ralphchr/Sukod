namespace Sukod.Core;

public enum FileCategory
{
    Pictures,
    Videos,
    Audio,
    Documents,
    Archives,
    Apps,
    Code,
    System,
    Other,
}

/// <summary>Limits what a view shows. The default shows everything.</summary>
public sealed record EntryFilter
{
    public static readonly EntryFilter Everything = new();

    /// <summary>Part of the name, ignoring case. With * or ? it must match the whole name.</summary>
    public string? Text { get; init; }

    /// <summary>Entries with any of these flags are left out.</summary>
    public EntryFlags Exclude { get; init; }

    /// <summary>When set, only entries with at least one of these flags are shown.</summary>
    public EntryFlags Require { get; init; }

    public FileCategory? Category { get; init; }

    public long? MinSize { get; init; }

    public long? MaxSize { get; init; }

    public DateTime? ModifiedAfter { get; init; }

    public DateTime? ModifiedBefore { get; init; }
}

public enum SortBy
{
    Size,
    Name,
    Modified,
}

public sealed record BreakdownRow(string Label, long Files, long Size, long Allocated);

/// <summary>Read-only questions about a completed tree. Removed entries never show up.</summary>
public static class TreeQueries
{
    public static FileCategory CategoryOf(ReadOnlySpan<char> name) => throw new NotImplementedException();

    /// <summary>Filters one entry. A folder that is excluded by flag also hides its content.</summary>
    public static bool Matches(FileTree tree, int index, EntryFilter filter) => throw new NotImplementedException();

    /// <summary>Matching files and folders below a folder.</summary>
    public static int[] Search(
        FileTree tree, EntryFilter filter, SortBy sort, bool descending, CancellationToken cancel, int folder = FileTree.Root) =>
        throw new NotImplementedException();

    /// <summary>The largest matching files, biggest first.</summary>
    public static int[] Largest(FileTree tree, int count, EntryFilter filter, int folder = FileTree.Root) =>
        throw new NotImplementedException();

    /// <summary>Direct children, biggest first, without removed entries.</summary>
    public static int[] ChildrenBySize(FileTree tree, int folder, bool onDisk = false) =>
        throw new NotImplementedException();

    /// <summary>Size of every entry by index when only matching files count. Folders hold their filtered total.</summary>
    public static long[] FilteredSizes(FileTree tree, EntryFilter filter, bool onDisk = false) =>
        throw new NotImplementedException();

    public static IReadOnlyList<BreakdownRow> ByCategory(FileTree tree, EntryFilter filter, int folder = FileTree.Root) =>
        throw new NotImplementedException();

    public static IReadOnlyList<BreakdownRow> ByExtension(FileTree tree, EntryFilter filter, int folder = FileTree.Root) =>
        throw new NotImplementedException();

    public static IReadOnlyList<BreakdownRow> ByAge(
        FileTree tree, EntryFilter filter, DateTime nowUtc, int folder = FileTree.Root) =>
        throw new NotImplementedException();

    public static IReadOnlyList<BreakdownRow> BySize(FileTree tree, EntryFilter filter, int folder = FileTree.Root) =>
        throw new NotImplementedException();

    /// <summary>Space used by hidden, system, protected, cloud-only and linked files. A file can be in several rows.</summary>
    public static IReadOnlyList<BreakdownRow> ByAttribute(FileTree tree, int folder = FileTree.Root) =>
        throw new NotImplementedException();
}
