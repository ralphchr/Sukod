namespace Sukod.Core;

/// <summary>One rectangle of a treemap. Its area is its share of the folder's size.</summary>
/// <param name="Index">The entry, or for a group the folder its entries are in.</param>
/// <param name="Depth">1 for entries directly inside the folder that is shown.</param>
/// <param name="Size">Logical size with the filter applied, and with hard links counted once.</param>
/// <param name="Grouped">
/// Number of entries this tile stands for when they are too small for their own, otherwise 0. Without any size, the
/// group has no area, unless there is nothing else to show.
/// </param>
/// <param name="Category">What most of its size is. Null without files, and when the content has tiles of its own.</param>
/// <param name="IsIncomplete">The size is only the least it can be. For a group, that of any of its entries.</param>
public readonly record struct TreemapTile(
    int Index, int Depth, double X, double Y, double Width, double Height, long Size, int Grouped, FileCategory? Category,
    bool IsIncomplete = false)
{
    public bool IsGroup => Grouped > 0;
}

/// <summary>Divides a rectangle into tiles that are as square as possible, as plain numbers.</summary>
public static class Treemap
{
    /// <summary>
    /// The content of a folder and of every folder inside it that is large enough to show. A folder comes before its
    /// content, and its content covers it exactly. Tiles in one folder are next to each other: biggest first, then the group.
    /// Without any room, everything is in the group.
    /// </summary>
    /// <param name="smallest">
    /// The side of the smallest useful tile. Entries with less area share one tile per folder, and also those that would
    /// be thinner than half of it.
    /// </param>
    /// <param name="most">How many entries directly inside the folder can have a tile of their own.</param>
    public static IReadOnlyList<TreemapTile> LayOut(
        FolderContent content, int folder, double width, double height, double smallest, int most, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(smallest);
        var tiles = new List<TreemapTile>();
        if (content.IsHidden(folder))
            return tiles;
        var folders = new Stack<TreemapTile>([new TreemapTile(folder, 0, 0, 0, Math.Max(width, 0), Math.Max(height, 0), 0, 0, null)]);
        while (folders.TryPop(out var next))
        {
            cancel.ThrowIfCancellationRequested();
            var first = tiles.Count;
            Divide(content, next, smallest, next.Depth == 0 ? most : int.MaxValue, tiles, cancel);
            for (var i = tiles.Count - 1; i >= first; i--)
            {
                var tile = tiles[i];
                if (tile.IsGroup)
                    continue;
                if (content.Tree.IsFolder(tile.Index) && Math.Min(tile.Width, tile.Height) >= smallest * 2)
                    folders.Push(tile);
                else
                    tiles[i] = tile with { Category = content.MainCategory([tile.Index], cancel) };
            }
        }

        return tiles;
    }

    private static void Divide(
        FolderContent content, TreemapTile folder, double smallest, int most, List<TreemapTile> tiles, CancellationToken cancel)
    {
        var entries = content.Of(folder.Index, cancel);
        var left = entries.Sum(entry => entry.Size);
        var (x, y, width, height) = (folder.X, folder.Y, folder.Width, folder.Height);

        // only entries that get a tile are sorted, because a folder can have a million others
        var perByte = left == 0 ? 0 : width * height / left;
        var large = entries.FindAll(entry => entry.Size > 0 && entry.Size * perByte >= smallest * smallest);
        large.Sort((a, b) => a.Size != b.Size ? b.Size.CompareTo(a.Size) : a.Index.CompareTo(b.Index));
        if (large.Count > most)
            large.RemoveRange(most, large.Count - most);

        var at = 0;
        while (at < large.Count)
        {
            // a strip that nobody can see or hit becomes one tile
            var side = Math.Min(width, height);
            if (side < smallest / 2)
                break;
            perByte = width * height / left;
            var (end, inRow) = Row(large, at, side, perByte, smallest / 2);
            var thickness = inRow == left ? Math.Max(width, height) : inRow * perByte / side;
            if (thickness < smallest / 2)
                break;

            var along = 0d;
            for (var i = at; i < end; i++)
            {
                var length = i == end - 1 ? side - along : side * large[i].Size / inRow;
                var isIncomplete = content.IsIncomplete(large[i].Index);
                tiles.Add(width >= height
                    ? new(large[i].Index, folder.Depth + 1, x, y + along, thickness, length, large[i].Size, 0, null, isIncomplete)
                    : new(large[i].Index, folder.Depth + 1, x + along, y, length, thickness, large[i].Size, 0, null, isIncomplete));
                along += length;
            }

            if (width >= height)
                (x, width) = (x + thickness, Math.Max(width - thickness, 0));
            else
                (y, height) = (y + thickness, Math.Max(height - thickness, 0));
            left -= inRow;
            at = end;
        }

        if (entries.Count == at)
            return;
        var shown = large.Take(at).Select(entry => entry.Index).ToHashSet();
        var others = entries.Select(entry => entry.Index).Where(index => !shown.Contains(index));
        tiles.Add(new(
            folder.Index, folder.Depth + 1, x, y, width, height, left, entries.Count - at,
            content.MainCategory(others, cancel), others.Any(content.IsIncomplete)));
    }

    /// <summary>Takes entries as long as the narrowest tile of the row gets wider by it, and no tile gets too thin.</summary>
    private static (int End, long Size) Row(List<(int Index, long Size)> entries, int start, double side, double perByte, double thinnest)
    {
        var (end, size, worst) = (start, 0L, double.PositiveInfinity);
        for (; end < entries.Count; end++)
        {
            var thickness = (size + entries[end].Size) * perByte / side;
            var (longest, shortest) = (entries[start].Size * perByte / thickness, entries[end].Size * perByte / thickness);
            var ratio = Math.Max(longest / thickness, thickness / shortest);
            if (ratio > worst || shortest < thinnest)
                break;
            worst = ratio;
            size += entries[end].Size;
        }

        return (end, size);
    }
}
