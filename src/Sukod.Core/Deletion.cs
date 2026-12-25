namespace Sukod.Core;

public enum DeletionBlock
{
    None,
    ScanRoot,
    SystemFolder,
    BootFile,
    /// <summary>Page, hibernation or swap file.</summary>
    MemoryFile,
    ViewOnly,
    /// <summary>Deleting it would leave no copy of a duplicate.</summary>
    LastCopy,
}

public sealed record BlockedItem(int Index, DeletionBlock Reason);

/// <summary>What a deletion would do, for the confirmation dialog. Nothing is deleted until it is executed.</summary>
/// <param name="Items">Entries to delete. An entry inside another selected folder is left out, so nothing counts twice.</param>
/// <param name="PermanentItems">The part of <paramref name="Items"/> that can't go to the Recycle Bin.</param>
/// <param name="HiddenOrSystemFiles">Files that need the extra warning.</param>
public sealed record DeletionPlan(
    IReadOnlyList<int> Items,
    IReadOnlyList<BlockedItem> Blocked,
    IReadOnlyList<int> PermanentItems,
    int FileCount,
    long TotalSize,
    int HiddenOrSystemFiles);

public sealed record DeletionReport(IReadOnlyList<int> Deleted, IReadOnlyList<ScanIssue> Failed, long FreedSize);

public static class Deletion
{
    /// <summary>Why an entry can't be deleted. A folder is blocked when anything blocked is inside it.</summary>
    public static DeletionBlock Check(FileTree tree, int index, ProtectedPaths rules) =>
        throw new NotImplementedException();

    /// <param name="duplicates">The groups the user picked from, so at least one copy of each is kept.</param>
    public static DeletionPlan Plan(
        FileTree tree, IEnumerable<int> selected, IPlatform platform, IReadOnlyList<DuplicateGroup>? duplicates = null) =>
        throw new NotImplementedException();

    /// <summary>
    /// Deletes the plan's items and takes them out of the tree. Items whose size or date changed since the scan
    /// are not deleted, and duplicates are compared again first. Without <paramref name="allowPermanent"/>,
    /// items that can't be recycled are reported as failed.
    /// </summary>
    public static Task<DeletionReport> ExecuteAsync(
        FileTree tree, DeletionPlan plan, IPlatform platform, IFileLister reader, bool allowPermanent,
        IReadOnlyList<DuplicateGroup>? duplicates, CancellationToken cancel) =>
        throw new NotImplementedException();
}
