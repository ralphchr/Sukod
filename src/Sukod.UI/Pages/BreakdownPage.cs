using Sukod.Core;
using Sukod.UI.Controls;

namespace Sukod.UI.Pages;

/// <summary>One way to split up the space.</summary>
/// <param name="Rows">Its groups, or null for the view that lists single files.</param>
/// <param name="Highlight">Which group the card is about.</param>
public sealed record BreakdownView(
    string Name, FieldTone Tone, string CardTitle,
    Func<FileTree, int, IReadOnlyList<BreakdownRow>>? Rows, Func<IReadOnlyList<BreakdownRow>, BreakdownRow?>? Highlight);

/// <summary>Space by type, extension, age and size, and the largest files.</summary>
public sealed class BreakdownPage : Page
{
    private const int LargestCount = 1000;

    private readonly OpenScan _scan;
    private BreakdownView _view;
    private (BreakdownView View, int Folder)? _shown;
    private int _loads;

    public BreakdownPage(Shell shell, OpenScan scan) : base(shell)
    {
        _scan = scan;
        _view = Views[0];
        Files = new FileList(shell, scan);
        scan.Changed += () =>
        {
            _shown = null;
            // hidden pages catch up when they are opened
            if (Shell.Page == this)
                Shown();
        };
    }

    public IReadOnlyList<BreakdownView> Views { get; } =
    [
        new("Types", FieldTone.Violet, "Largest type", (tree, folder) => TreeQueries.ByCategory(tree, EntryFilter.Everything, folder), rows => rows.FirstOrDefault()),
        new("Extensions", FieldTone.Blue, "Largest extension", (tree, folder) => TreeQueries.ByExtension(tree, EntryFilter.Everything, folder), rows => rows.FirstOrDefault()),
        new("Age", FieldTone.Ember, "Not changed for a long time", (tree, folder) => TreeQueries.ByAge(tree, EntryFilter.Everything, DateTime.UtcNow, folder), rows => rows.FirstOrDefault(row => row.Label == "Older than 2 years")),
        new("Size", FieldTone.Teal, "In very large files", (tree, folder) => TreeQueries.BySize(tree, EntryFilter.Everything, folder), rows => rows.FirstOrDefault()),
        new("Largest", FieldTone.Blue, "In the largest files", null, null),
    ];

    public BreakdownView View
    {
        get => _view;
        set
        {
            // a list clears its selection while it is taken off the screen
            if (value is null || !Set(ref _view, value))
                return;
            Changed(nameof(ShowsFiles));
            Changed(nameof(ShowsGroups));
            Shown();
        }
    }

    /// <summary>Completes when the numbers of the current view are ready.</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    public bool ShowsFiles => _view.Rows is null;

    public bool ShowsGroups => !ShowsFiles;

    public IReadOnlyList<ShareRow> Rows { get; private set; } = [];

    public FileList Files { get; }

    public override string Title => _scan.Folder == FileTree.Root ? _scan.Name : _scan.Tree.Name(_scan.Folder);

    public string Path => _scan.Tree.FullPath(_scan.Folder);

    public string Summary =>
        $"{(_scan.IsIncomplete(_scan.Folder) ? "At least " : "")}{ByteSize.Format(Total)} in {Texts.Files(_scan.Tree.FileCount(_scan.Folder))}";

    public bool IsInsideFolder => _scan.Folder != FileTree.Root;

    public string? HighlightName { get; private set; }

    public long HighlightSize { get; private set; }

    public double HighlightShare => Texts.Share(HighlightSize, Total);

    public string HighlightText { get; private set; } = "";

    private long Total => _scan.Tree.Size(_scan.Folder);

    public override void Shown()
    {
        if (_shown == (_view, _scan.Folder))
            return;
        _shown = (_view, _scan.Folder);
        Loaded = LoadAsync(_view, _scan.Folder);
    }

    public void ShowEverything()
    {
        _scan.LookAt(FileTree.Root);
        Shown();
    }

    private async Task LoadAsync(BreakdownView view, int folder)
    {
        var load = ++_loads;
        var (tree, total) = (_scan.Tree, Total);
        var (rows, files) = await Task.Run(() => (
            view.Rows?.Invoke(tree, folder) ?? [],
            view.Rows is null ? TreeQueries.Largest(tree, LargestCount, new EntryFilter { Exclude = EntryFlags.HardLinkCopy }, folder) : []));
        // something else was chosen meanwhile
        if (load != _loads)
            return;

        Rows = rows.Select(row => new ShareRow(row.Label, Texts.Files(row.Files), row.Size, Texts.Share(row.Size, total))).ToList();
        Files.Rows = Files.RowsFor(files);
        var highlight = view.Highlight?.Invoke(rows);
        HighlightName = view.Rows is null ? $"{Texts.Files(files.Length)}" : highlight?.Label;
        HighlightSize = view.Rows is null ? files.Sum(tree.Size) : highlight?.Size ?? 0;
        HighlightText = view.Rows is null ? $"{Texts.Percent(HighlightShare)} of everything here"
            : $"{Texts.Files(highlight?.Files ?? 0)}, {Texts.Percent(HighlightShare)} of everything here";
        Changed("");
    }
}
