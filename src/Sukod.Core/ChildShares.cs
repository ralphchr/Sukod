namespace Sukod.Core;

/// <summary>A part of a folder: one of its biggest entries, or all others together.</summary>
/// <param name="Index">The entry, or for the others the folder they are in.</param>
/// <param name="Others">Number of entries this part stands for, or 0 when it is a single one.</param>
/// <param name="Category">What most of its size is, or null when it has none.</param>
/// <param name="IsIncomplete">The size is only the least it can be. For the others, that of any of them.</param>
public readonly record struct ChildShare(int Index, long Size, int Others, FileCategory? Category, bool IsIncomplete = false)
{
    public bool IsOthers => Others > 0;
}

/// <summary>Divides a folder into a few parts that add up to its size, for a pie chart.</summary>
public static class ChildShares
{
    /// <summary>The biggest entries, biggest first, and then the others when there are any.</summary>
    public static IReadOnlyList<ChildShare> Of(FolderContent content, int folder, int count, CancellationToken cancel)
    {
        if (content.IsHidden(folder))
            return [];
        var entries = content.Of(folder, cancel);
        // an entry without a size would only be an empty line in the legend
        var biggest = entries.Where(entry => entry.Size > 0)
            .OrderByDescending(entry => entry.Size).ThenBy(entry => entry.Index).Take(count).ToList();
        var shares = biggest.ConvertAll(entry => new ChildShare(
            entry.Index, entry.Size, 0, content.MainCategory([entry.Index], cancel), content.IsIncomplete(entry.Index)));
        if (entries.Count == biggest.Count)
            return shares;
        var others = entries.Except(biggest).ToList();
        shares.Add(new ChildShare(
            folder, others.Sum(entry => entry.Size), others.Count, content.MainCategory(others.Select(entry => entry.Index), cancel),
            others.Any(entry => content.IsIncomplete(entry.Index))));
        return shares;
    }
}
