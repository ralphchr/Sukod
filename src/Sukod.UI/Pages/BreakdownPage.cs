using Sukod.Core;
using Sukod.UI.Controls;

namespace Sukod.UI.Pages;

/// <summary>One way to split up the space.</summary>
/// <param name="Rows">Its groups, or null for the view that lists single files.</param>
/// <param name="Highlight">Which group the card is about.</param>
/// <param name="Find">Searches a folder for the files of the group with this name.</param>
public sealed record BreakdownView(
    string Name, FieldTone Tone, string CardTitle,
    Func<FileTree, int, IReadOnlyList<BreakdownRow>>? Rows, Func<IReadOnlyList<BreakdownRow>, BreakdownRow?>? Highlight,
    Action<SearchPage, int, string>? Find);

/// <summary>Space by type, extension, age and size, and the largest files.</summary>
public sealed class BreakdownPage : Page
{
    private const int LargestCount = 1000;

    private readonly OpenScan _scan;
    private readonly LastLoad _load = new();
    private BreakdownView _view;
    private int _folder;
    private bool _isStale = true;
    private ShareRow? _group;

    public BreakdownPage(Shell shell, OpenScan scan) : base(shell)
    {
        _scan = scan;
        _view = Views[0];
        Files = new FileList(shell, scan);
        scan.Changed += () =>
        {
            _isStale = true;
            // hidden pages catch up when they are opened
            if (Shell.Page == this)
                Shown();
        };
    }

    public IReadOnlyList<BreakdownView> Views { get; } =
    [
        new("Types", FieldTone.Violet, "Largest type", (tree, folder) => TreeQueries.ByCategory(tree, EntryFilter.Everything, folder), rows => rows.FirstOrDefault(),
            (search, folder, group) => search.Start(folder, kind: SearchPage.Kinds.Single(choice => choice.Name == group))),
        new("Extensions", FieldTone.Blue, "Largest extension", (tree, folder) => TreeQueries.ByExtension(tree, EntryFilter.Everything, folder), rows => rows.FirstOrDefault(),
            // a file that is only called ".config" has no extension
            (search, folder, group) => search.Start(folder, group == SearchPage.NoExtension.Name ? "" : "?*" + group, group == SearchPage.NoExtension.Name ? SearchPage.NoExtension : null)),
        new("Age", FieldTone.Ember, "Not changed for a long time", (tree, folder) => TreeQueries.ByAge(tree, EntryFilter.Everything, DateTime.UtcNow, folder), rows => rows.FirstOrDefault(row => row.Label == "Older than 2 years"),
            (search, folder, group) => search.Start(folder, date: SearchPage.Dates.Single(choice => choice.Name == group))),
        new("Size", FieldTone.Teal, "In very large files", (tree, folder) => TreeQueries.BySize(tree, EntryFilter.Everything, folder), rows => rows.FirstOrDefault(),
            (search, folder, group) => search.Start(folder, size: SearchPage.Sizes.Single(choice => choice.Name == group))),
        new("Largest", FieldTone.Blue, "In the largest files", null, null, null),
    ];

    public BreakdownView View
    {
        get => _view;
        set
        {
            // a list clears its selection while it is taken off the screen
            if (value is null || !Set(ref _view, value))
                return;
            Load(clear: true);
        }
    }

    /// <summary>Completes when the numbers of the current view are ready.</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    /// <summary>False while the numbers are added up. Nothing of the view or folder before is shown then.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>What is shown instead of the numbers until they are loaded.</summary>
    public string Status { get; private set; } = "";

    public bool ShowsFiles => _view.Rows is null;

    public bool ShowsGroups => !ShowsFiles;

    public IReadOnlyList<ShareRow> Rows { get; private set; } = [];

    /// <summary>The marked group.</summary>
    public ShareRow? Group
    {
        get => _group;
        set
        {
            if (Set(ref _group, value))
                Changed(nameof(CanShowFiles));
        }
    }

    public bool CanShowFiles => _group is not null;

    public FileList Files { get; }

    public override string Title => _folder == FileTree.Root ? _scan.Name : _scan.Tree.Name(_folder);

    public string Path => _scan.Tree.FullPath(_folder);

    /// <summary>What couldn't be read can belong to any group, so then none of the numbers is exact.</summary>
    public bool IsIncomplete => _scan.IsIncomplete(_folder);

    /// <summary>Once for all groups instead of in every row.</summary>
    public bool SaysAtLeast => IsIncomplete && Rows.Count > 0;

    public string Summary => $"{(IsIncomplete ? "At least " : "")}{ByteSize.Format(Total)} in {Texts.Files(_scan.Tree.FileCount(_folder))}";

    public bool IsInsideFolder => _folder != FileTree.Root;

    public string? HighlightName { get; private set; }

    public long HighlightSize { get; private set; }

    public double HighlightShare => Texts.Share(HighlightSize, Total);

    public string HighlightText { get; private set; } = "";

    private long Total => _scan.Tree.Size(_folder);

    public override void Shown()
    {
        var isOther = _folder != _scan.Folder;
        if (!isOther && !_isStale)
            return;
        _folder = _scan.Folder;
        Load(clear: isOther || !IsLoaded);
    }

    /// <summary>Opens the search with the files of the marked group.</summary>
    public void ShowFiles()
    {
        if (!CanShowFiles || Shell.Search is not { } search)
            return;
        _view.Find?.Invoke(search, _folder, _group!.Name);
        Shell.OpenSearch();
    }

    public void ShowEverything()
    {
        _scan.LookAt(FileTree.Root);
        Shown();
    }

    private void Load(bool clear)
    {
        _isStale = false;
        if (clear)
            Clear(Texts.Loading);
        else
            Changed("");
        var (tree, view, folder) = (_scan.Tree, _view, _folder);
        Loaded = _load.RunAsync(
            _ => (
                Rows: view.Rows?.Invoke(tree, folder) ?? [],
                Files: view.Rows is null ? TreeQueries.Largest(tree, LargestCount, new EntryFilter { Exclude = EntryFlags.HardLinkCopy }, folder) : []),
            found => Use(view, found.Rows, found.Files),
            e =>
            {
                // opening the page again tries once more
                _isStale = true;
                Clear(Texts.LoadFailed(e));
            });
    }

    private void Clear(string status)
    {
        IsLoaded = false;
        Status = status;
        _group = null;
        Rows = [];
        Files.Rows = [];
        Changed("");
    }

    private void Use(BreakdownView view, IReadOnlyList<BreakdownRow> rows, int[] files)
    {
        _group = null;
        Rows = rows.Select(row => new ShareRow(row.Label, Texts.Files(row.Files), row.Size, Texts.Share(row.Size, Total))
        {
            IsUnknown = row is { Label: "Unknown size", Files: > 0 },
            IsAtLeast = IsIncomplete && row is { Label: not "Unknown size", Files: > 0 },
        }).ToList();
        Files.Rows = Files.RowsFor(files);
        var highlight = view.Highlight?.Invoke(rows);
        HighlightName = view.Rows is null ? $"{Texts.Files(files.Length)}" : highlight?.Label;
        HighlightSize = view.Rows is null ? files.Sum(_scan.Tree.Size) : highlight?.Size ?? 0;
        HighlightText = (view.Rows is null ? "" : $"{Texts.Files(highlight?.Files ?? 0)}, ") + $"{Texts.Percent(HighlightShare)} of what was found here";
        IsLoaded = true;
        Changed("");
    }
}
