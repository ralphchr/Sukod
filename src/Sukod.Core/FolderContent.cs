namespace Sukod.Core;

/// <summary>What a filter shows directly inside each folder, with sizes that add up to the folder's own size.</summary>
/// <param name="isIncomplete">Whether the size of an entry is only the least it can be. Called on the thread that uses the content.</param>
/// <param name="cancel">Stops adding up the sizes for the filter, which goes through the whole tree once.</param>
public sealed class FolderContent(FileTree tree, EntryFilter filter, Func<int, bool> isIncomplete, CancellationToken cancel)
{
    private readonly long[]? _sizes = filter == EntryFilter.Everything ? null : TreeQueries.FilteredSizes(tree, filter, cancel: cancel);
    private readonly EntryMatcher _matcher = new(tree, filter);

    internal FileTree Tree => tree;

    internal bool IsIncomplete(int index) => isIncomplete(index);

    /// <summary>True when the filter leaves out the folder itself, or one around it, so that nothing in it is shown.</summary>
    internal bool IsHidden(int folder) => TreeWalk.IsHidden(tree, folder, filter);

    /// <summary>The size of an entry directly inside a folder, or null when the filter doesn't show it there.</summary>
    public long? SizeOf(int folder, int index) => tree.Parent(index) == folder && !IsHidden(folder) ? SizeOf(index) : null;

    private long? SizeOf(int index)
    {
        if (tree.Has(index, filter.Exclude | EntryFlags.Removed))
            return null;
        // another name of a file that is counted elsewhere takes no space
        var size = tree.Has(index, EntryFlags.HardLinkCopy) ? 0 : _sizes is null ? tree.Size(index) : _sizes[index];
        // a folder without a match of its own still shows when something inside it matches
        return size > 0 || _matcher.Matches(index) ? size : null;
    }

    /// <summary>Every entry the filter shows, also those without a size.</summary>
    internal List<(int Index, long Size)> Of(int folder, CancellationToken cancel)
    {
        var (first, count) = tree.Children(folder);
        var entries = new List<(int, long)>();
        for (var i = first; i < first + count; i++)
        {
            if ((i & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            if (SizeOf(i) is { } size)
                entries.Add((i, size));
        }

        return entries;
    }

    /// <summary>The category with the most bytes in these entries and everything inside them, or null when nothing has a size.</summary>
    internal FileCategory? MainCategory(IEnumerable<int> entries, CancellationToken cancel)
    {
        var sizes = new long[Enum.GetValues<FileCategory>().Length];
        foreach (var entry in entries)
        {
            Count(entry);
            if (!tree.IsFolder(entry))
                continue;
            var walk = new TreeWalk(tree, filter, entry);
            while (walk.Next(out var index))
                Count(index);
        }

        var most = Array.IndexOf(sizes, sizes.Max());
        return sizes[most] == 0 ? null : (FileCategory)most;

        void Count(int index)
        {
            if ((index & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            if (!tree.IsFolder(index) && !tree.Has(index, EntryFlags.HardLinkCopy) && _matcher.Matches(index))
                sizes[(int)TreeQueries.CategoryOf(tree.Name(index))] += tree.Size(index);
        }
    }
}
