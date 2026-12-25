namespace Sukod.Core;

/// <summary>A part of a folder: one of its biggest entries, or all others together.</summary>
/// <param name="Index">The entry, or for the others the folder they are in.</param>
/// <param name="Others">Number of entries this part stands for, or 0 when it is a single one.</param>
/// <param name="Category">What most of its size is. Null for the others and for folders without files.</param>
public readonly record struct ChildShare(int Index, long Size, int Others, FileCategory? Category)
{
    public bool IsOthers => Others > 0;
}

/// <summary>Divides a folder into a few parts that add up to its size, for a pie chart.</summary>
public static class ChildShares
{
    /// <summary>The biggest entries, biggest first, and then the others when there are any.</summary>
    public static IReadOnlyList<ChildShare> Of(FileTree tree, int folder, int count, EntryFilter filter, CancellationToken cancel)
    {
        var entries = new FolderContent(tree, filter).Of(folder, cancel);
        // an entry without a size would only be an empty line in the legend
        var biggest = entries.Where(entry => entry.Size > 0)
            .OrderByDescending(entry => entry.Size).ThenBy(entry => entry.Index).Take(count).ToList();
        var shares = new List<ChildShare>();
        foreach (var (index, size) in biggest)
        {
            cancel.ThrowIfCancellationRequested();
            shares.Add(new ChildShare(index, size, 0, CategoryOf(tree, index, filter)));
        }

        if (entries.Count > biggest.Count)
            shares.Add(new ChildShare(
                folder, entries.Sum(entry => entry.Size) - biggest.Sum(entry => entry.Size), entries.Count - biggest.Count, null));
        return shares;
    }

    private static FileCategory? CategoryOf(FileTree tree, int index, EntryFilter filter)
    {
        if (!tree.IsFolder(index))
            return TreeQueries.CategoryOf(tree.Name(index));
        var categories = TreeQueries.ByCategory(tree, filter, index);
        return categories.Count == 0 ? null : Enum.Parse<FileCategory>(categories[0].Label);
    }
}
