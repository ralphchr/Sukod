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
    /// <summary>On a network drive or share, also when that leads back to this device.</summary>
    NetworkPath,
}

public sealed record BlockedItem(int Index, DeletionBlock Reason);

/// <summary>What a deletion would do, for the confirmation dialog. Nothing is deleted until it is executed.</summary>
/// <param name="Items">Entries to delete. An entry inside another selected folder is left out, so nothing counts twice.</param>
/// <param name="PermanentItems">The part of <paramref name="Items"/> that can't go to the Recycle Bin.</param>
/// <param name="TotalSize">
/// Logical size of the files that would be gone. A file with another name left counts as 0, because nothing is freed
/// before its last name goes. Only names inside the scan are known.
/// </param>
/// <param name="HiddenOrSystemFiles">Files that need the extra warning.</param>
/// <param name="CloudOnlyFiles">Files that are only stored online. Deleting them here also removes them there.</param>
/// <param name="CloudOnlySize">Logical size of those files, as in <paramref name="TotalSize"/>.</param>
/// <param name="FilesWithOtherNames">
/// Files that lose a name and are not in <paramref name="TotalSize"/>, because another name inside the scan seems to be
/// left. That can be wrong when several such files have the same size and date, so show them next to the total.
/// </param>
/// <param name="SizeWithOtherNames">Logical size of those files.</param>
public sealed record DeletionPlan(
    IReadOnlyList<int> Items,
    IReadOnlyList<BlockedItem> Blocked,
    IReadOnlyList<int> PermanentItems,
    int FileCount,
    long TotalSize,
    int HiddenOrSystemFiles,
    int CloudOnlyFiles,
    long CloudOnlySize,
    int FilesWithOtherNames,
    long SizeWithOtherNames);

/// <param name="Deleted">
/// Everything that is gone, also when its folder could only be deleted in part. What is inside a deleted folder is left out.
/// </param>
/// <param name="FreedSize">
/// Size on disk of permanently deleted files. A file with another name left counts as 0. Only names inside the scan
/// are known, so a file with another name outside the scanned folder may be counted although nothing was freed.
/// </param>
/// <param name="RecycledSize">
/// Size on disk of files moved to the Recycle Bin, with the same rule. They free nothing until the bin is emptied.
/// Files that are gone after an error while recycling count as permanently deleted.
/// </param>
/// <param name="Failed">Can also hold an item from <paramref name="Deleted"/>, when it is gone but not in the Recycle Bin.</param>
/// <param name="Cancelled">Stopped by the user between two entries. What was deleted before that is in <paramref name="Deleted"/>.</param>
public sealed record DeletionReport(
    IReadOnlyList<int> Deleted, IReadOnlyList<ScanIssue> Failed, long FreedSize, long RecycledSize, bool Cancelled);

public static class Deletion
{
    /// <summary>Why an entry can't be deleted. A folder is blocked when anything blocked is inside it.</summary>
    public static DeletionBlock Check(FileTree tree, int index, ProtectedPaths rules) =>
        new DeletionRules(tree, rules).Check(index);

    /// <summary>The same for many entries, because it looks up the paths only once. Safe to use from many threads.</summary>
    public static Func<int, DeletionBlock> Checker(FileTree tree, ProtectedPaths rules) => new DeletionRules(tree, rules).Check;

    /// <summary>
    /// True for files that belong to programs. They can be deleted, but are never suggested. Safe to use from many threads.
    /// </summary>
    public static Func<int, bool> ProgramChecker(FileTree tree, ProtectedPaths rules) => new DeletionRules(tree, rules).IsInProgramFolder;

    /// <param name="duplicates">The groups the user picked from, so at least one copy of each is kept.</param>
    public static DeletionPlan Plan(
        FileTree tree, IEnumerable<int> selected, IPlatform platform, IReadOnlyList<DuplicateGroup>? duplicates = null)
    {
        var rules = new DeletionRules(tree, platform.ProtectedPaths);
        var blocked = new List<BlockedItem>();
        var items = new HashSet<int>();
        foreach (var index in selected.Distinct())
        {
            if (tree.Has(index, EntryFlags.Removed))
                continue;
            var reason = rules.Check(index);
            if (reason == DeletionBlock.None)
                items.Add(index);
            else
                blocked.Add(new BlockedItem(index, reason));
        }

        var nested = items.Where(index => SelectedAround(tree, tree.Parent(index), items) >= 0).ToArray();
        items.ExceptWith(nested);

        var trash = new Trash(tree);
        foreach (var group in duplicates ?? [])
        {
            var losing = group.Files.Where(file => !tree.Has(file, EntryFlags.Removed | EntryFlags.ViewOnly) && !trash.Contains(file))
                .Select(file => SelectedAround(tree, file, items)).ToArray();
            if (losing.Length == 0 || losing.Contains(-1))
                continue;
            // rather keep one file than a whole folder, and rather the user's own
            var kept = losing.MinBy(item => (tree.IsFolder(item), rules.CanVanish(item)));
            items.Remove(kept);
            blocked.Add(new BlockedItem(kept, DeletionBlock.LastCopy));
        }

        var (size, cloudOnly) = (0L, new List<int>());
        LinkedFiles? linked = null;
        foreach (var file in items.SelectMany(item => tree.IsFolder(item) ? tree.Descendants(item) : [item]).Where(index => !tree.IsFolder(index)))
        {
            size += LinkedFiles.IsLinked(tree, file) ? tree.Size(file) * (linked ??= new LinkedFiles(tree)).Lose(file, false).Gone : tree.Size(file);
            if (tree.Has(file, EntryFlags.CloudOnly))
                cloudOnly.Add(file);
        }

        var (otherNames, otherNamesSize) = linked?.Uncounted ?? default;
        return new DeletionPlan(
            [.. items], blocked, [.. items.Where(item => !platform.Remover.CanRecycle(tree.FullPath(item)))],
            items.Sum(tree.FileCount), size, items.Sum(item => HiddenOrSystemFiles(tree, item)),
            cloudOnly.Count, cloudOnly.Sum(tree.Size), otherNames, otherNamesSize);
    }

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
        Workers.Start(() => new DeletionRun(tree, plan, platform, reader, allowPermanent, duplicates, cancel).Run());

    /// <summary>The entry itself or the folder around it that is in the set, or -1.</summary>
    internal static int SelectedAround(FileTree tree, int index, HashSet<int> items)
    {
        while (index >= 0 && !items.Contains(index))
            index = tree.Parent(index);
        return index;
    }

    private static int HiddenOrSystemFiles(FileTree tree, int item)
    {
        var filter = new EntryFilter { Exclude = EntryFlags.Hidden | EntryFlags.System };
        if (!tree.IsFolder(item))
            return TreeWalk.IsHidden(tree, item, filter) ? 1 : 0;
        var hidden = tree.FileCount(item);
        var walk = new TreeWalk(tree, filter, item);
        while (walk.Next(out var index))
        {
            if (!tree.IsFolder(index))
                hidden--;
        }

        return hidden;
    }
}
