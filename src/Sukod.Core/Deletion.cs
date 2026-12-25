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
    /// <summary>The scan doesn't know everything inside this folder, so the user can't be told what would be lost.</summary>
    UnknownContent,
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

/// <param name="Deleted">Everything that is gone, also when its folder could only be deleted in part.</param>
/// <param name="FreedSize">Size on disk that was really freed: a file with another name left counts as 0.</param>
/// <param name="Cancelled">Stopped by the user between two items. What was deleted before that is in <paramref name="Deleted"/>.</param>
public sealed record DeletionReport(IReadOnlyList<int> Deleted, IReadOnlyList<ScanIssue> Failed, long FreedSize, bool Cancelled);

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
    /// Deletes the plan's items and takes them out of the tree. Right before each item, it is read again: an item that
    /// changed since the scan is not deleted, nor is a folder with anything new or changed inside at any depth.
    /// A folder's own date doesn't count as a change, because deleting something inside it changes that date.
    /// Duplicates are compared again too. Folders that can't be recycled are deleted entry by entry, only what the
    /// scan knows. Without <paramref name="allowPermanent"/>, items that can't be recycled are reported as failed.
    /// </summary>
    public static Task<DeletionReport> ExecuteAsync(
        FileTree tree, DeletionPlan plan, IPlatform platform, IFileLister reader, bool allowPermanent,
        IReadOnlyList<DuplicateGroup>? duplicates, CancellationToken cancel) =>
        throw new NotImplementedException();
}
