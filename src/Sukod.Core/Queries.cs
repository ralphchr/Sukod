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

    /// <summary>Entries with any of these flags are left out, and so is everything inside such a folder.</summary>
    public EntryFlags Exclude { get; init; }

    /// <summary>
    /// When set, only entries with at least one of these flags are shown. Hidden, System and Protected also count for
    /// everything inside such a folder.
    /// </summary>
    public EntryFlags Require { get; init; }

    /// <summary>Only files have a category, so setting this leaves out folders.</summary>
    public FileCategory? Category { get; init; }

    /// <summary>Files with an unknown size never match a size limit.</summary>
    public long? MinSize { get; init; }

    public long? MaxSize { get; init; }

    /// <summary>In UTC, included in the range. Entries with an unknown date never match a date limit.</summary>
    public DateTime? ModifiedAfter { get; init; }

    /// <summary>In UTC, not included in the range.</summary>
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
    public static FileCategory CategoryOf(ReadOnlySpan<char> name) => FileCategories.Of(name);

    /// <summary>Filters one entry. A folder that is excluded by flag also hides its content.</summary>
    public static bool Matches(FileTree tree, int index, EntryFilter filter) =>
        !TreeWalk.IsHidden(tree, index, filter) && new EntryMatcher(tree, filter).Matches(index);

    /// <summary>Matching files and folders below a folder.</summary>
    public static int[] Search(
        FileTree tree, EntryFilter filter, SortBy sort, bool descending, CancellationToken cancel, int folder = FileTree.Root)
    {
        var matcher = new EntryMatcher(tree, filter);
        var found = new List<int>();
        var walk = new TreeWalk(tree, filter, folder);
        while (walk.Next(out var index))
        {
            if ((index & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            if (matcher.Matches(index))
                found.Add(index);
        }

        cancel.ThrowIfCancellationRequested();
        var result = found.ToArray();
        switch (sort)
        {
            case SortBy.Name:
                // millions of names take many seconds on one processor, but sharing out a small list costs more than it saves
                if (result.Length > 200_000)
                {
                    // without the second key, equal names could change places from one search to the next
                    result = [.. result.AsParallel().WithCancellation(cancel)
                        .OrderBy(tree.Name, StringComparer.OrdinalIgnoreCase).ThenBy(index => index)];
                }
                else
                {
                    Array.Sort(Array.ConvertAll(result, tree.Name), result, StringComparer.OrdinalIgnoreCase);
                }

                break;
            case SortBy.Modified:
                Array.Sort(Array.ConvertAll(result, i => tree.Modified(i) ?? default), result);
                break;
            default:
                Array.Sort(Array.ConvertAll(result, tree.Size), result);
                break;
        }

        if (descending)
            Array.Reverse(result);
        cancel.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>The largest matching files, biggest first.</summary>
    public static int[] Largest(FileTree tree, int count, EntryFilter filter, int folder = FileTree.Root)
    {
        if (count <= 0)
            return [];

        // the smallest file that still made it is on top, ready to be replaced
        var largest = new PriorityQueue<int, long>();
        var matcher = new EntryMatcher(tree, filter);
        var walk = new TreeWalk(tree, filter, folder);
        while (walk.Next(out var index))
        {
            if (tree.IsFolder(index))
                continue;
            var size = tree.Size(index);
            var full = largest.Count == count;
            if (full && largest.TryPeek(out _, out var smallest) && size <= smallest)
                continue;
            if (!matcher.Matches(index))
                continue;
            if (full)
                largest.DequeueEnqueue(index, size);
            else
                largest.Enqueue(index, size);
        }

        var result = new int[largest.Count];
        for (var i = result.Length - 1; i >= 0; i--)
            result[i] = largest.Dequeue();
        return result;
    }

    /// <summary>Direct children, biggest first, without removed entries.</summary>
    public static int[] ChildrenBySize(FileTree tree, int folder, bool onDisk = false)
    {
        var (first, count) = tree.Children(folder);
        var children = new List<int>(count);
        for (var i = first; i < first + count; i++)
        {
            if (!tree.Has(i, EntryFlags.Removed))
                children.Add(i);
        }

        var result = children.ToArray();
        Array.Sort(Array.ConvertAll(result, i => onDisk ? tree.Allocated(i) : tree.Size(i)), result);
        Array.Reverse(result);
        return result;
    }

    /// <summary>Size of every entry by index when only matching files count. Folders hold their filtered total.</summary>
    public static long[] FilteredSizes(FileTree tree, EntryFilter filter, bool onDisk = false, CancellationToken cancel = default)
    {
        var sizes = new long[tree.Count];
        var matcher = new EntryMatcher(tree, filter);
        var walk = new TreeWalk(tree, filter, FileTree.Root);
        while (walk.Next(out var index))
        {
            if ((index & 0xFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            if (!tree.IsFolder(index) && matcher.Matches(index))
                sizes[index] = onDisk ? tree.Allocated(index) : tree.Size(index);
        }

        // children come after their parent, so every folder is finished before it is added up
        for (var i = sizes.Length - 1; i > FileTree.Root; i--)
        {
            if (sizes[i] != 0 && !tree.Has(i, EntryFlags.HardLinkCopy))
                sizes[tree.Parent(i)] += sizes[i];
        }

        return sizes;
    }

    /// <summary>Categories in use, biggest first.</summary>
    public static IReadOnlyList<BreakdownRow> ByCategory(FileTree tree, EntryFilter filter, int folder = FileTree.Root)
    {
        var categories = Enum.GetValues<FileCategory>();
        var totals = Array.ConvertAll(categories, c => new Total(c.ToString()));
        CountFiles(tree, filter, folder, index => totals[(int)CategoryOf(tree.Name(index))]);
        return BiggestFirst(totals);
    }

    /// <summary>
    /// The extension with its dot, as written in the name, or nothing. Files without one are the group "No extension" in
    /// <see cref="ByExtension"/>.
    /// </summary>
    public static ReadOnlySpan<char> ExtensionOf(ReadOnlySpan<char> name) => FileCategories.Extension(name);

    /// <summary>Extensions in lower case with their dot, biggest first.</summary>
    public static IReadOnlyList<BreakdownRow> ByExtension(FileTree tree, EntryFilter filter, int folder = FileTree.Root)
    {
        var totals = new Dictionary<string, Total>(StringComparer.OrdinalIgnoreCase);
        var lookup = totals.GetAlternateLookup<ReadOnlySpan<char>>();
        CountFiles(tree, filter, folder, index =>
        {
            var extension = ExtensionOf(tree.Name(index));
            if (!lookup.TryGetValue(extension, out var total))
            {
                total = new Total(extension.IsEmpty ? "No extension" : extension.ToString().ToLowerInvariant());
                lookup[extension] = total;
            }

            return total;
        });
        return BiggestFirst(totals.Values);
    }

    /// <summary>Fixed age groups, newest first, including empty ones.</summary>
    public static IReadOnlyList<BreakdownRow> ByAge(
        FileTree tree, EntryFilter filter, DateTime nowUtc, int folder = FileTree.Root)
    {
        Total[] totals =
        [
            new("Last 30 days"), new("30 days to 6 months"), new("6 to 12 months"), new("1 to 2 years"),
            new("Older than 2 years"), new("Unknown date"),
        ];
        DateTime[] limits = [nowUtc.AddDays(-30), nowUtc.AddMonths(-6), nowUtc.AddYears(-1), nowUtc.AddYears(-2)];
        CountFiles(tree, filter, folder, index =>
        {
            if (tree.Modified(index) is not { } modified)
                return totals[^1];
            var group = 0;
            while (group < limits.Length && modified < limits[group])
                group++;
            return totals[group];
        });
        return Rows(totals);
    }

    /// <summary>Fixed size groups, biggest first, including empty ones.</summary>
    public static IReadOnlyList<BreakdownRow> BySize(FileTree tree, EntryFilter filter, int folder = FileTree.Root)
    {
        const long mb = 1 << 20;
        Total[] totals =
        [
            new("1 GB or more"), new("100 MB to 1 GB"), new("10 MB to 100 MB"), new("1 MB to 10 MB"),
            new("Under 1 MB"), new("Empty"), new("Unknown size"),
        ];
        long[] limits = [1024 * mb, 100 * mb, 10 * mb, mb, 1];
        CountFiles(tree, filter, folder, index =>
        {
            if (tree.HasUnknownSize(index))
                return totals[^1];
            var size = tree.Size(index);
            var group = 0;
            while (group < limits.Length && size < limits[group])
                group++;
            return totals[group];
        });
        return Rows(totals);
    }

    /// <summary>
    /// Space used by hidden, system, protected, cloud-only and linked files. A file can be in several rows.
    /// The first three also count everything inside such a folder, so each row is what excluding that flag removes.
    /// </summary>
    public static IReadOnlyList<BreakdownRow> ByAttribute(FileTree tree, int folder = FileTree.Root)
    {
        EntryFlags[] flags =
            [EntryFlags.Hidden, EntryFlags.System, EntryFlags.Protected, EntryFlags.CloudOnly, EntryFlags.Link];
        Total[] totals = [new("Hidden"), new("System"), new("Protected"), new("Cloud only"), new("Links")];

        var around = EntryFlags.None;
        for (var i = folder; i != FileTree.Root; i = tree.Parent(i))
            around |= tree.Flags(i) & EntryMatcher.PassedOn;
        var folders = new Stack<(int Folder, EntryFlags Around)>([(folder, around)]);
        while (folders.TryPop(out var next))
        {
            var (first, count) = tree.Children(next.Folder);
            for (var index = first; index < first + count; index++)
            {
                var own = tree.Flags(index);
                if ((own & EntryFlags.Removed) != 0)
                    continue;
                if ((own & EntryFlags.Folder) != 0)
                {
                    folders.Push((index, next.Around | (own & EntryMatcher.PassedOn)));
                    // a link to a folder isn't a file, but it does belong in the row for links
                    own &= EntryFlags.Link;
                }
                else
                {
                    own |= next.Around;
                }

                for (var i = 0; own != 0 && i < flags.Length; i++)
                {
                    if ((own & flags[i]) != 0)
                        totals[i].Add(tree, index);
                }
            }
        }

        return Rows(totals);
    }

    private static void CountFiles(FileTree tree, EntryFilter filter, int folder, Func<int, Total> groupOf)
    {
        var matcher = new EntryMatcher(tree, filter);
        var walk = new TreeWalk(tree, filter, folder);
        while (walk.Next(out var index))
        {
            if (!tree.IsFolder(index) && matcher.Matches(index))
                groupOf(index).Add(tree, index);
        }
    }

    private static BreakdownRow[] Rows(IEnumerable<Total> totals) => totals.Select(total => total.ToRow()).ToArray();

    private static BreakdownRow[] BiggestFirst(IEnumerable<Total> totals) =>
        Rows(totals.Where(total => total.Files > 0).OrderByDescending(total => total.Size).ThenByDescending(total => total.Files));

    private sealed class Total(string label)
    {
        private long _allocated;

        public long Files { get; private set; }

        public long Size { get; private set; }

        public void Add(FileTree tree, int index)
        {
            Files++;
            // keeps the sum of all rows equal to the folder's own total
            if (tree.Has(index, EntryFlags.HardLinkCopy))
                return;
            Size += tree.Size(index);
            _allocated += tree.Allocated(index);
        }

        public BreakdownRow ToRow() => new(label, Files, Size, _allocated);
    }
}
