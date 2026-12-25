namespace Sukod.Core;

/// <summary>What is directly inside a folder, with sizes that add up to the folder's own size.</summary>
internal sealed class FolderContent(FileTree tree, EntryFilter filter)
{
    private readonly long[]? _sizes = filter == EntryFilter.Everything ? null : TreeQueries.FilteredSizes(tree, filter);
    private readonly EntryMatcher _matcher = new(tree, filter);

    /// <summary>Every entry the filter shows, also those without a size.</summary>
    public List<(int Index, long Size)> Of(int folder, CancellationToken cancel)
    {
        var (first, count) = tree.Children(folder);
        var entries = new List<(int, long)>();
        for (var i = first; i < first + count; i++)
        {
            if ((i & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            if (tree.Has(i, filter.Exclude | EntryFlags.Removed))
                continue;
            // another name of a file that is counted elsewhere takes no space
            var size = tree.Has(i, EntryFlags.HardLinkCopy) ? 0 : _sizes is null ? tree.Size(i) : _sizes[i];
            // a folder without a match of its own still shows when something inside it matches
            if (size > 0 || _matcher.Matches(i))
                entries.Add((i, size));
        }

        return entries;
    }
}
