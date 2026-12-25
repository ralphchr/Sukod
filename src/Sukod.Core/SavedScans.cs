namespace Sukod.Core;

public static class ScanExporter
{
    /// <summary>
    /// One row per file and folder: path, type, sizes, date, flags. The first row describes the scan itself, and
    /// unreadable items follow at the end. Text that a spreadsheet would run as a formula starts with an apostrophe.
    /// </summary>
    public static Task WriteCsvAsync(ScanResult scan, Stream output, CancellationToken cancel) =>
        Task.Run(() => ExportWriters.WriteCsv(scan, output, cancel), cancel);

    public static Task WriteJsonAsync(ScanResult scan, Stream output, CancellationToken cancel) =>
        Task.Run(() => ExportWriters.WriteJson(scan, output, cancel), cancel);
}

public static class SavedScans
{
    public const string Extension = ".sukod";

    public static Task SaveAsync(ScanResult scan, Stream output, CancellationToken cancel) =>
        Task.Run(() => ScanFile.Save(scan, output, cancel), cancel);

    /// <summary>
    /// Throws <see cref="InvalidDataException"/> when the file is damaged or not a saved scan. Entries keep their index.
    /// </summary>
    public static Task<ScanResult> LoadAsync(Stream input, CancellationToken cancel) =>
        Task.Run(() => ScanFile.Load(input, cancel), cancel);
}

public enum ChangeKind
{
    Added,
    Removed,
    Grown,
    Shrunk,
}

public sealed record ScanChange(string Path, bool IsFolder, ChangeKind Kind, long OldSize, long NewSize)
{
    public long Difference => NewSize - OldSize;
}

public static class ScanComparison
{
    private const EntryFlags Kind = EntryFlags.Folder | EntryFlags.Link;

    /// <summary>
    /// Changes between two scans of the same root, biggest difference first. Paths are relative to the root.
    /// A new or missing folder is one change, without a list of its content. A folder that only one scan could read
    /// is left out, and so are the totals of the folders around it, because they can't be compared.
    /// </summary>
    public static IReadOnlyList<ScanChange> Compare(FileTree older, FileTree newer, CancellationToken cancel)
    {
        var changes = new List<ScanChange>();
        // folders in both scans, parents first
        var folders = new List<(int Old, int New, int Parent)> { (FileTree.Root, FileTree.Root, -1) };
        var unknown = new HashSet<int>();
        for (var at = 0; at < folders.Count; at++)
        {
            cancel.ThrowIfCancellationRequested();
            var (oldFolder, newFolder, _) = folders[at];
            if (older.Has(oldFolder, EntryFlags.Unreadable) != newer.Has(newFolder, EntryFlags.Unreadable))
            {
                unknown.Add(at);
                continue;
            }

            var missing = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var index in Children(older, oldFolder))
                missing[older.Name(index)] = index;
            foreach (var index in Children(newer, newFolder))
            {
                if (!missing.TryGetValue(newer.Name(index), out var before)
                    || (older.Flags(before) & Kind) != (newer.Flags(index) & Kind))
                {
                    changes.Add(new(PathOf(newer, index), newer.IsFolder(index), ChangeKind.Added, 0, Counted(newer, index)));
                    continue;
                }

                missing.Remove(newer.Name(index));
                if (newer.IsFolder(index))
                    folders.Add((before, index, at));
                else
                    AddIfResized(before, index);
            }

            foreach (var index in missing.Values)
                changes.Add(new(PathOf(older, index), older.IsFolder(index), ChangeKind.Removed, Counted(older, index), 0));
        }

        for (var at = folders.Count - 1; at > 0; at--)
        {
            if (unknown.Contains(at))
                unknown.Add(folders[at].Parent);
            else
                AddIfResized(folders[at].Old, folders[at].New);
        }

        changes.Sort((a, b) =>
        {
            var bySize = Math.Abs(b.Difference).CompareTo(Math.Abs(a.Difference));
            return bySize != 0 ? bySize : string.CompareOrdinal(a.Path, b.Path);
        });
        return changes;

        void AddIfResized(int before, int now)
        {
            var (oldSize, newSize) = (older.Size(before), newer.Size(now));
            if (oldSize != newSize)
                changes.Add(new(
                    PathOf(newer, now), newer.IsFolder(now), newSize > oldSize ? ChangeKind.Grown : ChangeKind.Shrunk, oldSize, newSize));
        }
    }

    private static IEnumerable<int> Children(FileTree tree, int folder)
    {
        var (first, count) = tree.Children(folder);
        for (var i = first; i < first + count; i++)
        {
            if (!tree.Has(i, EntryFlags.Removed))
                yield return i;
        }
    }

    // another name of a file that is already there takes no space
    private static long Counted(FileTree tree, int index) => tree.Has(index, EntryFlags.HardLinkCopy) ? 0 : tree.Size(index);

    private static string PathOf(FileTree tree, int index) => tree.FullPath(index)[tree.RootPath.Length..].TrimStart(tree.Separator);
}
