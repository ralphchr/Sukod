using System.Collections.Concurrent;

namespace Sukod.Core;

/// <summary>Decides what must never be deleted. Names that Windows could mix up count as the same.</summary>
internal sealed class DeletionRules
{
    private static readonly string[] DevicePrefixes = [@"\\?\", @"\\.\", @"\??\"];
    private static readonly string[] MemoryFiles = ["pagefile.sys", "hiberfil.sys", "swapfile.sys"];

    private readonly FileTree _tree;
    private readonly bool _windows;
    private readonly bool _isNetwork;
    private readonly string? _realRoot;
    private readonly (string Path, DeletionBlock Reason)[] _rules;
    private readonly string[] _programs;
    // by folder, because many files share one
    private readonly ConcurrentDictionary<int, bool> _isProgram = [];

    public DeletionRules(FileTree tree, ProtectedPaths rules)
    {
        _tree = tree;
        _windows = tree.Separator == '\\';
        // checked first, because asking for the real path of a server that is off can take very long
        _isNetwork = IsNetwork(tree.RootPath);
        if (!_isNetwork)
        {
            _realRoot = Real(tree.RootPath);
            _isNetwork = _realRoot is not null && IsNetwork(_realRoot);
        }

        // a protected folder can have been moved to another drive with a link
        _rules =
        [
            .. rules.Files.SelectMany(BothPaths).Select(path => (path, IsMemoryFile(path) ? DeletionBlock.MemoryFile : DeletionBlock.BootFile)),
            .. rules.Folders.SelectMany(BothPaths).Select(path => (path, DeletionBlock.SystemFolder)),
        ];
        _programs = [.. rules.ProgramFolders.SelectMany(ProgramPaths)];
    }

    /// <summary>Where the scan really started, or null when that is unknown or on a network drive.</summary>
    public string? RealRoot => _isNetwork ? null : _realRoot;

    public DeletionBlock Check(int index)
    {
        if (index == FileTree.Root)
            return DeletionBlock.ScanRoot;
        if (_isNetwork)
            return DeletionBlock.NetworkPath;
        if (_realRoot is null)
            return DeletionBlock.UnknownContent;

        // a scan can start at another path of a system folder, so both paths count
        var block = CheckPath(Canonical(PathFrom(_tree.RootPath, index)));
        if (block == DeletionBlock.None && _realRoot != _tree.RootPath)
            block = CheckPath(Canonical(PathFrom(_realRoot, index)));
        if (block != DeletionBlock.None)
            return block;

        for (var i = index; i != FileTree.Root; i = _tree.Parent(i))
        {
            if (HasUnsafeName(i))
                return DeletionBlock.UnknownContent;
        }

        var own = CheckFlags(index);
        var walk = new TreeWalk(_tree, EntryFilter.Everything, index);
        while (own == DeletionBlock.None && walk.Next(out var inside))
            own = CheckFlags(inside);
        return own;
    }

    /// <summary>True inside a folder where programs keep their own files.</summary>
    public bool IsInProgramFolder(int index)
    {
        return _programs.Length > 0 && _isProgram.GetOrAdd(_tree.IsFolder(index) ? index : _tree.Parent(index), IsProgram);

        bool IsProgram(int folder) => new[] { _tree.RootPath, _realRoot ?? _tree.RootPath }.Distinct()
            .Select(root => Canonical(PathFrom(root, folder))).Any(path => _programs.Any(program => IsInside(path, program)));
    }

    /// <summary>
    /// True for what the system or a program keeps for itself. It can remove that at any time, so another copy is
    /// always the better one to keep.
    /// </summary>
    public bool CanVanish(int index) => IsInProgramFolder(index) || Check(index) != DeletionBlock.None;

    /// <summary>False when this folder, or one on the way to it, was replaced by a link since the scan.</summary>
    public bool IsInPlace(int folder)
    {
        // paths of a phone mean something else on Windows, and the other way around
        if (_windows != OperatingSystem.IsWindows() || _realRoot is null)
            return false;
        return Real(_tree.FullPath(folder)) is { } real && Canonical(real) == Canonical(PathFrom(_realRoot, folder));
    }

    private DeletionBlock CheckFlags(int index)
    {
        if (_tree.Has(index, EntryFlags.ViewOnly))
            return DeletionBlock.ViewOnly;
        return _tree.Has(index, EntryFlags.Unreadable) || HasUnsafeName(index) ? DeletionBlock.UnknownContent : DeletionBlock.None;
    }

    // Windows would read "photo.jpg::$DATA" as photo.jpg; no real name contains these, but a damaged list can
    private bool HasUnsafeName(int index) => _windows && _tree.Name(index).AsSpan().ContainsAny(":\\/");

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

    private IEnumerable<string> ProgramPaths(string path)
    {
        var star = path.IndexOf('*');
        // only what comes before a * is a real folder
        return star < 0 ? BothPaths(path) : BothPaths(path[..star]).Select(start => $"{start}*{Canonical(path[(star + 1)..])}");
    }

    /// <param name="folder">Can have a * in the place of one name.</param>
    private bool IsInside(string path, string folder)
    {
        var star = folder.IndexOf('*');
        if (star < 0)
            return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        if (!path.StartsWith(folder[..star], StringComparison.OrdinalIgnoreCase))
            return false;
        var end = path.IndexOf(_tree.Separator, star);
        return end >= 0 && path.AsSpan(end).StartsWith(folder.AsSpan(star + 1), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Windows keeps these at the top of any drive it likes, also without a rule.</summary>
    private bool IsMemoryFile(string path)
    {
        var parts = path.Trim(_tree.Separator).Split(_tree.Separator);
        return _windows && parts.Length == 2 && MemoryFiles.Contains(parts[1], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True for \\server\share and for drive letters connected to one.</summary>
    private bool IsNetwork(string path)
    {
        if (!_windows)
            return false;
        path = path.Replace('/', '\\');
        var plain = WithoutPrefix(path);
        if (plain.Length < path.Length ? plain.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase) : path.StartsWith(@"\\", StringComparison.Ordinal))
            return true;
        return plain.Length > 1 && char.IsAsciiLetter(plain[0]) && plain[1] == ':'
            && OperatingSystem.IsWindows() && new DriveInfo(plain[..1]).DriveType == DriveType.Network;
    }

    private static string WithoutPrefix(string path) =>
        DevicePrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)) ? path[4..] : path;

    private string PathFrom(string root, int index) =>
        root + _tree.Separator + _tree.FullPath(index)[_tree.RootPath.Length..];

    private IEnumerable<string> BothPaths(string path) =>
        new[] { path, Real(path) ?? path }.Select(Canonical).Distinct();

    /// <summary>
    /// One spelling per path, between separators so that C:\Windows never matches C:\Windows2.
    /// Windows ignores dots and spaces at the end of names, so they are dropped.
    /// </summary>
    private string Canonical(string path)
    {
        if (_windows)
            path = WithoutPrefix(path.Replace('/', '\\'));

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

    /// <summary>The path after following everything that leads somewhere else, or null when the system can't tell.</summary>
    private string? Real(string path)
    {
        // a tree from the other system, for example a saved phone scan opened on Windows
        if (_windows != OperatingSystem.IsWindows())
            return path;
        return OperatingSystem.IsWindows() ? WindowsPath.Real(path) : FollowLinks(path);
    }

    private static string? FollowLinks(string path)
    {
        // links can point to each other in circles
        for (var hops = 0; hops < 40; hops++)
        {
            var link = path;
            string? target = null;
            while (target is null && !string.IsNullOrEmpty(link))
            {
                try
                {
                    target = new DirectoryInfo(link).ResolveLinkTarget(returnFinalTarget: false)?.FullName;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // nothing can be deleted at a path that doesn't exist
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return null;
                }

                if (target is null)
                    link = Path.GetDirectoryName(link);
            }

            if (target is null)
                return path;
            path = Path.Join(target, path[link!.Length..].TrimStart('/'));
        }

        return null;
    }
}
