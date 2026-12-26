using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>One choice of a filter. The first choice of every filter leaves nothing out.</summary>
/// <param name="Filter">Adds the choice to a filter.</param>
/// <param name="Keep">For what <see cref="EntryFilter"/> can't tell apart.</param>
public sealed record SearchChoice(
    string Name, Func<EntryFilter, EntryFilter>? Filter = null, Func<FileTree, int, bool>? Keep = null)
{
    public bool IsActive => Filter is not null || Keep is not null;

    public override string ToString() => Name;
}

public sealed record SearchOrder(string Name, SortBy Sort, bool Descending)
{
    public override string ToString() => Name;
}

/// <summary>Where to search.</summary>
public sealed record SearchPlace(string Name, int Folder)
{
    public override string ToString() => Name;
}

/// <summary>Finds files and folders of the scan by name, type, size, date and marks.</summary>
public sealed class SearchPage : Page
{
    private const long MB = 1 << 20;
    private const EntryFlags NotNormal = EntryFlags.Hidden | EntryFlags.System | EntryFlags.Protected;

    private readonly OpenScan _scan;
    private CancellationTokenSource _search = new();
    private string _text = "";
    private SearchChoice _kind, _size, _date, _mark;
    private SearchOrder _order;
    private SearchPlace _place;
    private bool _isStale;

    public SearchPage(Shell shell, OpenScan scan) : base(shell)
    {
        _scan = scan;
        (_kind, _size, _date, _mark, _order) = (Kinds[0], Sizes[0], Dates[0], Marks[0], Orders[0]);
        _place = PlaceOf(FileTree.Root);
        Places = [_place];
        Files = new FileList(shell, scan);
        scan.Changed += () =>
        {
            _isStale = true;
            // a hidden page catches up when it is opened
            if (Shell.Page == this)
                Shown();
        };
    }

    public static IReadOnlyList<SearchChoice> Kinds { get; } =
    [
        new("Any type"), new("Files", Keep: (tree, index) => !tree.IsFolder(index)), new("Folders", Keep: (tree, index) => tree.IsFolder(index)),
        .. Enum.GetValues<FileCategory>().Select(category => new SearchChoice(category.ToString(), filter => filter with { Category = category })),
    ];

    /// <summary>The same groups as on the breakdown page.</summary>
    public static IReadOnlyList<SearchChoice> Sizes { get; } =
    [
        new("Any size"),
        new("1 GB or more", filter => filter with { MinSize = 1024 * MB }),
        new("100 MB to 1 GB", filter => filter with { MinSize = 100 * MB, MaxSize = 1024 * MB - 1 }),
        new("10 MB to 100 MB", filter => filter with { MinSize = 10 * MB, MaxSize = 100 * MB - 1 }),
        new("1 MB to 10 MB", filter => filter with { MinSize = MB, MaxSize = 10 * MB - 1 }),
        new("Under 1 MB", filter => filter with { MinSize = 1, MaxSize = MB - 1 }),
        new("Empty", filter => filter with { MaxSize = 0 }),
        new("Unknown size", Keep: (tree, index) => tree.HasUnknownSize(index)),
    ];

    /// <summary>The same groups as on the breakdown page.</summary>
    public static IReadOnlyList<SearchChoice> Dates { get; } =
    [
        new("Any date"),
        new("Last 30 days", filter => filter with { ModifiedAfter = DateTime.UtcNow.AddDays(-30) }),
        new("30 days to 6 months", filter => filter with { ModifiedAfter = DateTime.UtcNow.AddMonths(-6), ModifiedBefore = DateTime.UtcNow.AddDays(-30) }),
        new("6 to 12 months", filter => filter with { ModifiedAfter = DateTime.UtcNow.AddYears(-1), ModifiedBefore = DateTime.UtcNow.AddMonths(-6) }),
        new("1 to 2 years", filter => filter with { ModifiedAfter = DateTime.UtcNow.AddYears(-2), ModifiedBefore = DateTime.UtcNow.AddYears(-1) }),
        new("Older than 2 years", filter => filter with { ModifiedBefore = DateTime.UtcNow.AddYears(-2) }),
        new("Unknown date", Keep: (tree, index) => tree.Modified(index) is null),
    ];

    public static IReadOnlyList<SearchChoice> Marks { get; } =
    [
        new("Normal and hidden"), new("Normal only", filter => filter with { Exclude = NotNormal }),
        Only("Hidden only", EntryFlags.Hidden), Only("System only", EntryFlags.System), Only("Protected only", EntryFlags.Protected),
        Only("Online only", EntryFlags.CloudOnly), Only("Links only", EntryFlags.Link),
    ];

    public static IReadOnlyList<SearchOrder> Orders { get; } =
    [
        new("Largest first", SortBy.Size, true), new("Newest first", SortBy.Modified, true),
        new("Oldest first", SortBy.Modified, false), new("By name", SortBy.Name, false),
    ];

    public IReadOnlyList<SearchPlace> Places { get; private set; }

    /// <summary>A choice between one place says nothing.</summary>
    public bool HasPlaces => Places.Count > 1;

    public override string Title => "Search";

    public string Text
    {
        get => _text;
        set => Use(ref _text, value ?? "");
    }

    public SearchChoice Kind
    {
        get => _kind;
        set => Use(ref _kind, value);
    }

    public SearchChoice Size
    {
        get => _size;
        set => Use(ref _size, value);
    }

    public SearchChoice Date
    {
        get => _date;
        set => Use(ref _date, value);
    }

    public SearchChoice Mark
    {
        get => _mark;
        set => Use(ref _mark, value);
    }

    public SearchOrder Order
    {
        get => _order;
        set => Use(ref _order, value);
    }

    public SearchPlace Place
    {
        get => _place;
        set => Use(ref _place, value);
    }

    public bool IsInsideFolder => _place.Folder != FileTree.Root;

    public bool HasFilters => IsInsideFolder || Choices.Any(choice => choice.IsActive);

    /// <summary>Without any of this the result would be the whole scan.</summary>
    public bool IsActive => HasFilters || _text.Length > 0;

    public FileList Files { get; }

    public bool HasResult => Files.Rows.Count > 0;

    /// <summary>What was found, or what to do.</summary>
    public string Summary { get; private set; } = "";

    /// <summary>Why something can be missing from the result.</summary>
    public string Note => !IsActive || !_scan.IsIncomplete(_place.Folder) ? ""
        : _size.Filter is null ? "Not everything could be read, so there can be more."
        : "Not everything could be read, so there can be more. Files and folders with an unknown size are left out.";

    /// <summary>Completes when the result of the last change is ready.</summary>
    public Task Loaded { get; private set; } = Task.CompletedTask;

    private SearchChoice[] Choices => [_kind, _size, _date, _mark];

    public override void Shown()
    {
        var places = new[] { FileTree.Root, _place.Folder, _scan.Folder }.Distinct().Where(folder => !_scan.Tree.Has(folder, EntryFlags.Removed))
            .Select(PlaceOf).ToList();
        if (!places.SequenceEqual(Places))
            Places = places;
        if (!places.Contains(_place))
            _place = places[0];
        if (_isStale || Summary.Length == 0)
            Load();
        else
            Changed("");
    }

    /// <summary>Starts over with the files of a folder that fit one choice.</summary>
    public void Start(int folder, string text = "", SearchChoice? kind = null, SearchChoice? size = null, SearchChoice? date = null)
    {
        (_text, _place) = (text, PlaceOf(folder));
        (_kind, _size, _date, _mark) = (kind ?? Kinds[1], size ?? Sizes[0], date ?? Dates[0], Marks[0]);
        Load();
    }

    public void ClearText() => Text = "";

    public void ClearFilters()
    {
        (_kind, _size, _date, _mark, _place) = (Kinds[0], Sizes[0], Dates[0], Marks[0], Places[0]);
        Load();
    }

    private static SearchChoice Only(string name, EntryFlags flag) => new(name, filter => filter with { Require = flag });

    private SearchPlace PlaceOf(int folder) =>
        new(folder == FileTree.Root ? "Everywhere" : $"In {_scan.Tree.Name(folder)}", folder);

    private void Use<T>(ref T field, T value)
    {
        // a list clears its selection while it is taken off the screen
        if (value is null || value.Equals(field))
            return;
        field = value;
        Load();
    }

    private void Load()
    {
        _isStale = false;
        _search.Cancel();
        _search = new CancellationTokenSource();
        Loaded = LoadAsync(_search.Token);
        Changed("");
    }

    private async Task LoadAsync(CancellationToken cancel)
    {
        if (!IsActive)
        {
            Files.Rows = [];
            Summary = "Type part of a name, or choose a filter.";
            return;
        }

        Summary = "Searching";
        var (tree, order, folder, keep) = (_scan.Tree, _order, _place.Folder, Choices.Select(choice => choice.Keep).OfType<Func<FileTree, int, bool>>().ToArray());
        var filter = Choices.Aggregate(new EntryFilter { Text = _text }, (all, choice) => choice.Filter?.Invoke(all) ?? all);
        try
        {
            var (rows, summary) = await Task.Run(() =>
            {
                var found = TreeQueries.Search(tree, filter, order.Sort, order.Descending, cancel, folder);
                if (keep.Length > 0)
                    found = Array.FindAll(found, index => Array.TrueForAll(keep, test => test(tree, index)));
                return (Files.RowsFor(found), SummaryOf(found, folder));
            }, cancel);
            // the text changed again just now
            if (cancel.IsCancellationRequested)
                return;
            Files.Rows = rows;
            Summary = summary;
            Changed("");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            // nothing else would notice it, and the page would search for ever
            if (cancel.IsCancellationRequested)
                return;
            Files.Rows = [];
            Summary = $"The search didn't work. {e.Message}";
            Changed("");
        }
    }

    private string SummaryOf(int[] found, int folder)
    {
        if (found.Length == 0)
            return "Nothing found";
        long folders = 0, size = 0;
        var hasUnknown = false;
        foreach (var index in found)
        {
            if (_scan.Tree.IsFolder(index))
                folders++;
            // another name of a file takes no more space
            else if (!_scan.Tree.Has(index, EntryFlags.HardLinkCopy))
                size += _scan.Tree.Size(index);
            hasUnknown |= _scan.Tree.HasUnknownSize(index);
        }

        var files = found.Length - folders;
        // sizes of folders are left out, because they can hold files that were found as well
        string[] parts =
        [
            files > 0 ? $"{Texts.Files(files)} with {(hasUnknown && size == 0 ? "unknown size" : ByteSize.Format(size))}" : "",
            folders > 0 ? Texts.Folders(folders) : "",
        ];
        return (_scan.IsIncomplete(folder) ? "At least " : "") + string.Join(", ", parts.Where(part => part.Length > 0));
    }
}
