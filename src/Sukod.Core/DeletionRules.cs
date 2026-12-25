namespace Sukod.Core;

/// <summary>Decides what must never be deleted. When a path is unclear, it is treated as protected.</summary>
internal sealed class DeletionRules
{
    private static readonly string[] MemoryFiles = ["pagefile.sys", "hiberfil.sys", "swapfile.sys"];

    private readonly FileTree _tree;
    private readonly bool _windows;
    private readonly string _realRoot;
    private readonly (string Path, DeletionBlock Reason)[] _rules;

    public DeletionRules(FileTree tree, ProtectedPaths rules)
    {
        _tree = tree;
        _windows = tree.Separator == '\\';
        _realRoot = Real(tree.RootPath);
        _rules =
        [
            .. rules.Files.Select(Canonical).Select(path => (path, IsMemoryFile(path) ? DeletionBlock.MemoryFile : DeletionBlock.BootFile)),
            .. rules.Folders.Select(path => (Canonical(path), DeletionBlock.SystemFolder)),
        ];
    }

    public DeletionBlock Check(int index)
    {
        if (index == FileTree.Root)
            return DeletionBlock.ScanRoot;

        // a scan can start at a link or short name for a system folder, so both paths count
        foreach (var root in new[] { _tree.RootPath, _realRoot })
        {
            var block = CheckPath(Canonical(PathFrom(root, index)));
            if (block != DeletionBlock.None)
                return block;
        }

        var own = CheckFlags(index);
        var walk = new TreeWalk(_tree, EntryFilter.Everything, index);
        while (own == DeletionBlock.None && walk.Next(out var inside))
            own = CheckFlags(inside);
        return own;
    }

    /// <summary>False when a folder on the way to this entry was replaced by a link since the scan.</summary>
    public bool IsInPlace(int index)
    {
        var parent = _tree.Parent(index);
        return Canonical(Real(_tree.FullPath(parent))) == Canonical(PathFrom(_realRoot, parent));
    }

    private DeletionBlock CheckFlags(int index)
    {
        if (_tree.Has(index, EntryFlags.ViewOnly))
            return DeletionBlock.ViewOnly;
        return _tree.Has(index, EntryFlags.Unreadable) ? DeletionBlock.UnknownContent : DeletionBlock.None;
    }

    private DeletionBlock CheckPath(string path)
    {
        foreach (var (rule, reason) in _rules)
        {
            // inside a protected path, or a protected path is inside this one
            if (path.StartsWith(rule, StringComparison.OrdinalIgnoreCase) || rule.StartsWith(path, StringComparison.OrdinalIgnoreCase))
                return reason;
        }

        return IsMemoryFile(path) ? DeletionBlock.MemoryFile : DeletionBlock.None;
    }

    /// <summary>Windows keeps these at the top of any drive it likes, also without a rule.</summary>
    private bool IsMemoryFile(string path)
    {
        if (!_windows)
            return false;
        var parts = path.Trim('\\').Split('\\');
        var isVolume = parts[0].EndsWith(':') || parts[0].StartsWith("Volume{", StringComparison.OrdinalIgnoreCase);
        return parts.Length == (isVolume ? 2 : 3) && MemoryFiles.Contains(parts[^1], StringComparer.OrdinalIgnoreCase);
    }

    private string PathFrom(string root, int index) =>
        root + _tree.Separator + _tree.FullPath(index)[_tree.RootPath.Length..];

    /// <summary>
    /// One spelling per path, between separators so that C:\Windows never matches C:\Windows2.
    /// Windows ignores dots and spaces at the end of names, so they are dropped.
    /// </summary>
    private string Canonical(string path)
    {
        if (_windows)
        {
            path = path.Replace('/', '\\');
            foreach (var prefix in new[] { @"\\?\UNC\", @"\\?\", @"\\.\", @"\??\" })
            {
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    path = path[prefix.Length..];
                    break;
                }
            }
        }

        var parts = new List<string>();
        foreach (var part in path.Split(_tree.Separator))
        {
            var name = _windows ? part.TrimEnd(' ') : part;
            if (name == "..")
            {
                // the drive itself stays
                if (parts.Count > (_windows ? 1 : 0))
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }

            name = _windows ? name.TrimEnd('.', ' ') : name;
            if (name is not ("" or "."))
                parts.Add(name);
        }

        return parts.Count == 0 ? $"{_tree.Separator}" : $"{_tree.Separator}{string.Join(_tree.Separator, parts)}{_tree.Separator}";
    }

    /// <summary>The path with short names written out and all links on the way followed.</summary>
    /// <remarks>shortcut: drives made with subst and network paths to this PC stay as they are.</remarks>
    private string Real(string path)
    {
        // a tree from the other system, for example a saved phone scan opened on Windows
        if (_windows != OperatingSystem.IsWindows())
            return path;
        if (_windows && path.Contains('~'))
            path = Path.GetFullPath(path);

        // links can point to each other in circles
        for (var hops = 0; hops < 40; hops++)
        {
            var link = path;
            string? target = null;
            while (target is null && !string.IsNullOrEmpty(link))
            {
                target = TargetOf(link);
                if (target is null)
                    link = Path.GetDirectoryName(link);
            }

            if (target is null)
                break;
            path = Path.Join(target, path[link!.Length..].TrimStart(_tree.Separator));
        }

        return path;
    }

    private string? TargetOf(string path)
    {
        // without this prefix Windows would look at "name" instead of "name."
        if (_windows && !path.StartsWith(@"\\", StringComparison.Ordinal))
            path = @"\\?\" + path;
        try
        {
            return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: false)?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
