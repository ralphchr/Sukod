namespace Sukod.Core;

/// <summary>
/// Finds out when the last name of a hard-linked file goes, because only that frees its space. Knows the names inside
/// the scan only.
/// </summary>
/// <remarks>
/// The tree doesn't know which names belong together, but names of one file normally share size and date.
/// Files that share both by chance are counted late rather than too early. A scan saved by an older version can still
/// have names that differ, with old details from Windows' listing. Such names are never counted, only reported.
/// </remarks>
internal sealed class LinkedFiles
{
    private const EntryFlags Linked = EntryFlags.HardLinked | EntryFlags.HardLinkCopy;

    private readonly FileTree _tree;
    private readonly Dictionary<(long Size, long, DateTime?), Alike> _all = [];

    public LinkedFiles(FileTree tree)
    {
        _tree = tree;
        for (var i = 1; i < tree.Count; i++)
        {
            if (!IsLinked(tree, i))
                continue;
            if (!_all.TryGetValue(KeyOf(i), out var alike))
                _all[KeyOf(i)] = alike = new Alike();
            if (tree.Has(i, EntryFlags.HardLinked))
                alike.Files++;
            else
                alike.Copies++;
            if (!tree.Has(i, EntryFlags.Removed))
                alike.NamesLeft++;
        }

        foreach (var alike in _all.Values)
        {
            // each counted name has a copy, so without one that looks the same the other names are somewhere else
            alike.IsWhole = alike.Files > 0 && alike.Copies >= alike.Files;
            // the others were already gone before
            alike.Files = Math.Min(alike.Files, alike.NamesLeft);
            alike.Names = alike.NamesLeft;
        }
    }

    /// <summary>
    /// Files that lost a name and were not counted as gone. When several files look alike, one of them can really be gone.
    /// </summary>
    public (int Files, long Size) Uncounted =>
        (_all.Values.Sum(alike => alike.Uncounted), _all.Sum(pair => pair.Value.Uncounted * pair.Key.Size));

    public static bool IsLinked(FileTree tree, int file) => tree.Has(file, Linked);

    /// <summary>Takes one name away.</summary>
    /// <param name="recycled">The name goes to the Recycle Bin, which keeps the file alive.</param>
    /// <returns>How many files lost their last name with it, and whether one of their names is in the Recycle Bin.</returns>
    public (int Gone, bool InBin) Lose(int file, bool recycled)
    {
        var alike = _all[KeyOf(file)];
        alike.NamesLeft--;
        alike.Recycled |= recycled;
        return (alike.CountGone(), alike.Recycled);
    }

    private (long Size, long, DateTime?) KeyOf(int file) => (_tree.Size(file), _tree.Allocated(file), _tree.Modified(file));

    private sealed class Alike
    {
        public int Files;
        public int Copies;
        public bool IsWhole;
        public int Names;
        public int NamesLeft;
        public bool Recycled;
        private int _counted;

        public int Uncounted => (IsWhole ? Math.Min(Files, Names - NamesLeft) : Names - NamesLeft) - _counted;

        /// <summary>Number of files that lost their last name since the previous call.</summary>
        public int CountGone()
        {
            // with fewer names than files left, at least the difference must be gone
            var gone = IsWhole ? Math.Max(0, Files - NamesLeft) : 0;
            var more = gone - _counted;
            _counted = gone;
            return more;
        }
    }
}
