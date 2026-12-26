using System.IO.Enumeration;

namespace Sukod.Core;

/// <summary>
/// Visits everything below a folder once, leaving out removed entries, entries with an excluded flag
/// and all content of such folders.
/// </summary>
internal struct TreeWalk
{
    private readonly FileTree _tree;
    private readonly EntryFlags _skip;
    private readonly Stack<int> _folders = new();
    private int _next;
    private int _end;

    public TreeWalk(FileTree tree, EntryFilter filter, int folder)
    {
        _tree = tree;
        _skip = filter.Exclude | EntryFlags.Removed;
        if (!IsHidden(tree, folder, filter))
            _folders.Push(folder);
    }

    public bool Next(out int index)
    {
        while (true)
        {
            while (_next < _end)
            {
                index = _next++;
                if (_tree.Has(index, _skip))
                    continue;
                if (_tree.IsFolder(index))
                    _folders.Push(index);
                return true;
            }

            if (!_folders.TryPop(out index))
                return false;
            var (first, count) = _tree.Children(index);
            _next = first;
            _end = first + count;
        }
    }

    /// <summary>True when the entry or a folder around it is removed or excluded. Never true for the scan root.</summary>
    public static bool IsHidden(FileTree tree, int index, EntryFilter filter)
    {
        for (var i = index; i != FileTree.Root; i = tree.Parent(i))
        {
            if (tree.Has(i, filter.Exclude | EntryFlags.Removed))
                return true;
        }

        return false;
    }
}

/// <summary>Every part of a filter except <see cref="EntryFilter.Exclude"/>, which <see cref="TreeWalk"/> handles.</summary>
internal readonly struct EntryMatcher
{
    /// <summary>Flags of a folder that count for everything inside it.</summary>
    public const EntryFlags PassedOn = EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected;

    private readonly FileTree _tree;
    private readonly EntryFilter _filter;
    private readonly bool _matchesAll;
    private readonly string? _pattern;

    public EntryMatcher(FileTree tree, EntryFilter filter)
    {
        _tree = tree;
        _filter = filter;
        _matchesAll = filter with { Exclude = EntryFlags.None } == EntryFilter.Everything;
        if (filter.Text?.AsSpan().ContainsAny('*', '?') == true)
            // the matcher treats a backslash as an escape character
            _pattern = filter.Text.Replace(@"\", @"\\");
    }

    public bool Matches(int index)
    {
        if (_matchesAll)
            return true;
        if (_filter.Require != EntryFlags.None && !HasRequired(index))
            return false;
        if (_filter.MinSize is not null || _filter.MaxSize is not null)
        {
            var size = _tree.Size(index);
            if (size < _filter.MinSize || size > _filter.MaxSize || _tree.HasUnknownSize(index))
                return false;
        }

        if (_filter.ModifiedAfter is not null || _filter.ModifiedBefore is not null)
        {
            if (_tree.Modified(index) is not { } modified
                || modified < _filter.ModifiedAfter || modified >= _filter.ModifiedBefore)
                return false;
        }

        if (_filter.Category is null && string.IsNullOrEmpty(_filter.Text))
            return true;
        if (_filter.Category is not null && _tree.IsFolder(index))
            return false;

        var name = _tree.Name(index);
        if (_filter.Category is { } category && FileCategories.Of(name) != category)
            return false;
        return string.IsNullOrEmpty(_filter.Text)
            || (_pattern is null
                ? name.Contains(_filter.Text, StringComparison.OrdinalIgnoreCase)
                : FileSystemName.MatchesSimpleExpression(_pattern, name));
    }

    private bool HasRequired(int index)
    {
        if (_tree.Has(index, _filter.Require))
            return true;
        var passedOn = _filter.Require & PassedOn;
        for (var i = _tree.Parent(index); passedOn != EntryFlags.None && i > FileTree.Root; i = _tree.Parent(i))
        {
            if (_tree.Has(i, passedOn))
                return true;
        }

        return false;
    }
}
