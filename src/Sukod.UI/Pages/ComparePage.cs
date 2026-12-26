using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>What changed between two scans of the same place.</summary>
public sealed class ComparePage : Page
{
    private readonly string _root;
    private readonly IReadOnlyList<string> _notCompared;

    /// <summary>Keeps only texts and changes, so the other scan doesn't stay in memory.</summary>
    public ComparePage(Shell shell, OpenScan older, OpenScan newer, ComparisonResult result) : base(shell)
    {
        _root = newer.Tree.RootPath;
        _notCompared = result.NotCompared;
        Place = $"{newer.Name}, {_root}";
        Older = Describe(older);
        Newer = Describe(newer);
        Difference = newer.Tree.Size(FileTree.Root) - older.Tree.Size(FileTree.Root);
        IsExact = !older.IsIncomplete(FileTree.Root) && !newer.IsIncomplete(FileTree.Root);
        HasOtherAccess = older.Result.Mode != newer.Result.Mode;

        // a folder with something unknown inside has only a least size as well
        var unknown = new HashSet<string>();
        foreach (var path in result.NotCompared)
        {
            var at = path;
            while (unknown.Add(at) && at.Length > 0)
                at = at[..Math.Max(at.LastIndexOf(newer.Tree.Separator), 0)];
        }

        Rows = result.Changes.Select(change => new ChangeRow(change, _root, newer.Tree.Separator, unknown.Contains(change.Path))).ToArray();

        string Describe(OpenScan scan) =>
            $"{Texts.Date(scan.Result.StartedAt)}: {scan.SizeText(FileTree.Root)}, {Shell.ModeName(scan.Result.Mode)}{(scan.Result.Cancelled ? ", cancelled" : "")}";
    }

    public override string Title => "What changed";

    public string Place { get; }

    public string Older { get; }

    public string Newer { get; }

    public long Difference { get; }

    public long DifferenceSize => Math.Abs(Difference);

    public string DifferenceText => Difference switch
    {
        > 0 => "Larger than before",
        < 0 => "Smaller than before",
        _ => "As large as before",
    };

    /// <summary>False when one of the scans doesn't know everything.</summary>
    public bool IsExact { get; }

    public bool HasOtherAccess { get; }

    public IReadOnlyList<ChangeRow> Rows { get; }

    public bool HasChanges => Rows.Count > 0;

    public string Summary => (HasChanges ? $"{Texts.Number(Rows.Count)} {(Rows.Count == 1 ? "change" : "changes")}" : "Nothing changed")
        + (HasNotCompared ? ", as far as both scans know" : "");

    public bool HasNotCompared => _notCompared.Count > 0;

    public string NotComparedText => $"{Texts.Items(_notCompared.Count)} couldn't be compared, because the content or size is unknown in one of the scans.";

    public void ShowNotCompared() => Shell.Open(new IssuesPage(Shell, "Not compared", "Anything can have changed here.",
        _notCompared.Select(path => new IssueRow(ChangeRow.FullPath(_root, path), "Unknown in at least one of the scans")).ToList()));
}

/// <summary>One change. Texts are made when the row is drawn.</summary>
public sealed class ChangeRow(ScanChange change, string root, char separator, bool isIncomplete)
{
    public string Name => change.Path[(change.Path.LastIndexOf(separator) + 1)..];

    public string Folder => FullPath(root, change.Path[..Math.Max(change.Path.LastIndexOf(separator), 0)]);

    public string Icon => change.IsFolder ? "IconFolder" : "IconFile";

    public string SizeText => IsWhole && isIncomplete ? Texts.Size(Math.Abs(change.Difference), true)
        : $"{(change.Difference < 0 ? "−" : "+")}{ByteSize.Format(Math.Abs(change.Difference))}";

    public string KindText => change.Kind switch
    {
        ChangeKind.Added => "new",
        ChangeKind.Removed => "gone",
        ChangeKind.Grown => $"larger, now {Texts.Size(change.NewSize, isIncomplete)}",
        _ => $"smaller, now {Texts.Size(change.NewSize, isIncomplete)}",
    };

    /// <summary>What a screen reader says.</summary>
    public string Label => $"{Name}, {(change.IsFolder ? "folder" : "file")}, {KindText}, {SizeText}, {Folder}";

    private bool IsWhole => change.Kind is ChangeKind.Added or ChangeKind.Removed;

    /// <summary>An empty path is the scanned place itself.</summary>
    public static string FullPath(string root, string path) =>
        path.Length == 0 ? root : $"{root.TrimEnd('\\', '/')}{(root.StartsWith('/') ? '/' : '\\')}{path}";
}
