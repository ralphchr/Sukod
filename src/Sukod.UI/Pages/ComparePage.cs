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
        Place = newer.Name == _root ? _root : $"{newer.Name}, {_root}";
        Older = Describe(older);
        Newer = Describe(newer);
        DifferenceText = !result.IsTotalKnown ? "The total difference isn't known, because the scans couldn't read the same things."
            : Compare(newer.Tree.Size(FileTree.Root) - older.Tree.Size(FileTree.Root))
                + (older.IsIncomplete(FileTree.Root) || newer.IsIncomplete(FileTree.Root) ? ", counting only what is known" : "");
        Warning = string.Join("\n", Warnings());

        // a folder with something unknown inside has only a least size as well
        var unknown = new HashSet<string>();
        foreach (var path in result.NotCompared)
        {
            var at = path;
            while (unknown.Add(at) && at.Length > 0)
                at = at[..Math.Max(at.LastIndexOf(newer.Tree.Separator), 0)];
        }

        Rows = result.Changes.Select(change => new ChangeRow(change, _root, newer.Tree.Separator, unknown.Contains(change.Path))).ToArray();

        IEnumerable<string> Warnings()
        {
            if (older.Result.Mode != newer.Result.Mode)
                yield return "The two scans had different access, so some changes can come from that.";
            // two memory sticks can have the same letter
            if (older.Result.Usage is { } before && newer.Result.Usage is { } now && before.Total != now.Total)
                yield return "The drive had another size then, so these can be two different drives.";
            if (Enumerable.Range(0, older.Tree.Count).Any(index => older.Tree.Has(index, EntryFlags.Removed)))
                yield return "Files were deleted with Sukod after the first scan. Where the second scan still found them, they show up as new.";
        }

        string Describe(OpenScan scan) =>
            $"{Texts.Date(scan.Result.StartedAt)}: {scan.SizeText(FileTree.Root)}, {Shell.ModeName(scan.Result.Mode)}{(scan.Result.Cancelled ? ", cancelled" : "")}";
    }

    public override string Title => "What changed";

    public string Place { get; }

    public string Older { get; }

    public string Newer { get; }

    public string DifferenceText { get; }

    /// <summary>Why something in the list can be wrong. Empty when nothing is known.</summary>
    public string Warning { get; }

    public IReadOnlyList<ChangeRow> Rows { get; }

    public bool HasChanges => Rows.Count > 0;

    public string Summary
    {
        get
        {
            var changes = Rows.Count(row => !row.IsAround);
            var text = !HasChanges ? "Nothing changed"
                : changes == 0 ? "Only the sizes of folders changed"
                : (changes == 1 ? "1 change" : $"{Texts.Number(changes)} changes") + (changes < Rows.Count ? " and the folders around " + (changes == 1 ? "it" : "them") : "");
            return text + (HasNotCompared ? ", as far as both scans know" : "");
        }
    }

    public bool HasNotCompared => _notCompared.Count > 0;

    public string NotComparedText =>
        $"{Texts.Items(_notCompared.Count)} couldn't be compared, because the content or size is unknown in one of the scans.";

    public void ShowNotCompared() => Shell.Open(new IssuesPage(Shell, "Not compared", "Anything can have changed here.",
        _notCompared.Select(path => new IssueRow(ChangeRow.FullPath(_root, path), "Unknown in at least one of the scans")).ToList()));

    private static string Compare(long difference) => difference switch
    {
        > 0 => $"{ByteSize.Format(difference)} larger than before",
        < 0 => $"{ByteSize.Format(-difference)} smaller than before",
        _ => "As large as before",
    };
}

/// <summary>One change. Texts are made when the row is drawn.</summary>
public sealed class ChangeRow(ScanChange change, string root, char separator, bool isIncomplete)
{
    /// <summary>A folder that is only larger or smaller because of a change inside, which has its own row.</summary>
    public bool IsAround => change.IsFolder && !IsWhole;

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
