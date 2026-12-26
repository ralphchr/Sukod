using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>One choice of a filter. The first choice of every filter leaves nothing out.</summary>
/// <param name="Filter">Adds the choice to a filter.</param>
/// <param name="Keep">For what <see cref="EntryFilter"/> can't tell apart.</param>
/// <param name="Note">What the result would not explain itself.</param>
public sealed record SearchChoice(
    string Name, Func<EntryFilter, EntryFilter>? Filter = null, Func<OpenScan, int, bool>? Keep = null, string Note = "")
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
    private readonly LastLoad _load = new();
    private string _text = "";
    private SearchChoice _kind, _size, _date, _mark;
    private SearchOrder _order;
    private SearchPlace _place;
    private bool _isStale;
    private bool _wantsText;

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

    /// <summary>Called like its group on the breakdown page.</summary>
    public static SearchChoice NoExtension { get; } =
        new("No extension", Keep: (scan, index) => !scan.Tree.IsFolder(index) && TreeQueries.ExtensionOf(scan.Tree.Name(index)).IsEmpty);

    public static IReadOnlyList<SearchChoice> Kinds { get; } =
    [
        new("Any type"), new("Files", Keep: (scan, index) => !scan.Tree.IsFolder(index)), new("Folders", Keep: (scan, index) => scan.Tree.IsFolder(index)),
        .. Enum.GetValues<FileCategory>().Select(category => new SearchChoice(category.ToString(), filter => filter with { Category = category })),
        NoExtension,
    ];

    /// <summary>The same groups as on the breakdown page.</summary>
    public static IReadOnlyList<SearchChoice> Sizes { get; } =
    [
        new("Any size"),
        new("1 GB or more", filter => filter with { MinSize = 1024 * MB }),
        Range("100 MB to 1 GB", 100 * MB, 1024 * MB - 1), Range("10 MB to 100 MB", 10 * MB, 100 * MB - 1),
        Range("1 MB to 10 MB", MB, 10 * MB - 1), Range("Under 1 MB", 1, MB - 1), Range("Empty", 0, 0),
        new("Unknown size", Keep: HasUnknownSize),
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
        new("Unknown date", Keep: (scan, index) => scan.Tree.Modified(index) is null),
    ];

    public static IReadOnlyList<SearchChoice> Marks { get; } =
    [
        new("Normal and hidden"), new("Normal only", filter => filter with { Exclude = NotNormal }),
        Only("Hidden only", EntryFlags.Hidden, "Everything inside a hidden folder counts as hidden."),
        Only("System only", EntryFlags.System, "Everything inside a system folder counts as system."),
        Only("Protected only", EntryFlags.Protected, "Everything inside a protected folder counts as protected."),
        Only("Online only", EntryFlags.CloudOnly), Only("Links only", EntryFlags.Link),
    ];

    public static IReadOnlyList<SearchOrder> Orders { get; } =
    [
        new("Largest first", SortBy.Size, true), new("Newest first", SortBy.Modified, true),
        new("Oldest first", SortBy.Modified, false), new("By name", SortBy.Name, false),
    ];

    public static string Hint => "* stands for any characters and ? for one. The whole name has to match then.";

    /// <summary>Only while it can help, because a phone has little room above the results.</summary>
    public bool ShowsHint => _text.Length == 0 || _text.AsSpan().ContainsAny('*', '?');

    /// <summary>
    /// The user is about to type, so the name box takes the focus. Not for every visit: on a phone that opens the
    /// keyboard on top of the results.
    /// </summary>
    public bool WantsText
    {
        get => _wantsText;
        set => Set(ref _wantsText, value);
    }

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
    public string Note
    {
        get
        {
            if (!IsActive)
                return "";
            var isIncomplete = _scan.IsIncomplete(_place.Folder);
            var hasSize = isIncomplete && _size.Filter is not null;
            var leftOut = Join(" or ", hasSize ? "size" : "", _date.Filter is not null ? "date" : "");
            // a folder that was read in part can already be large enough when there is no upper limit
            var verb = hasSize && _size.Keep is null ? "may be" : "are";
            return Join(" ", _mark.Note, isIncomplete ? "Not everything could be read, so there can be more." : "",
                leftOut.Length > 0 ? $"Files and folders with an unknown {leftOut} {verb} left out." : "");
        }
    }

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

    private static SearchChoice Range(string name, long min, long max) =>
        new(name, filter => filter with { MinSize = min, MaxSize = max }, (scan, index) => !HasUnknownSize(scan, index));

    /// <summary>A folder that was only read in part is larger than its number, nobody knows by how much.</summary>
    private static bool HasUnknownSize(OpenScan scan, int index) =>
        scan.Tree.IsFolder(index) ? scan.IsIncomplete(index) : scan.Tree.HasUnknownSize(index);

    private static string Join(string separator, params IEnumerable<string> parts) => string.Join(separator, parts.Where(part => part.Length > 0));

    private static SearchChoice Only(string name, EntryFlags flag, string note = "") =>
        new(name, filter => filter with { Require = flag }, Note: note);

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
        Summary = IsActive ? "Searching" : "Type part of a name, or choose a filter.";
        Changed("");
        var (tree, order, folder) = (_scan.Tree, _order, _place.Folder);
        // asked here first, so that the answers are ready before another thread asks
        var isIncomplete = _scan.IsIncomplete(folder);
        var keep = Choices.Select(choice => choice.Keep).OfType<Func<OpenScan, int, bool>>().ToArray();
        var filter = Choices.Aggregate(new EntryFilter { Text = _text }, (all, choice) => choice.Filter?.Invoke(all) ?? all);
        var (isActive, idle) = (IsActive, Summary);
        Loaded = _load.RunAsync(
            cancel =>
            {
                if (!isActive)
                    return (Rows: [], Summary: idle);
                var found = TreeQueries.Search(tree, filter, order.Sort, order.Descending, cancel, folder);
                if (keep.Length > 0)
                    found = Array.FindAll(found, index => Array.TrueForAll(keep, test => test(_scan, index)));
                // an unknown date is not an old one
                if (order is { Sort: SortBy.Modified, Descending: false })
                    found = [.. found.Where(index => tree.Modified(index) is not null), .. found.Where(index => tree.Modified(index) is null)];
                return (Rows: Files.RowsFor(found), Summary: SummaryOf(found, isIncomplete));
            },
            result => Use(result.Rows, result.Summary),
            e =>
            {
                // opening the page again tries once more
                _isStale = true;
                Use([], $"The search didn't work. {e.Message}");
            });
    }

    private void Use(FileRow[] rows, string summary)
    {
        Files.Rows = rows;
        Summary = summary;
        Changed("");
    }

    private string SummaryOf(int[] found, bool isIncomplete)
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
        return (isIncomplete ? "At least " : "") + Join(", ",
            files > 0 ? $"{Texts.Files(files)} with {(hasUnknown && size == 0 ? "unknown size" : ByteSize.Format(size))}" : "",
            folders > 0 ? Texts.Folders(folders) : "");
    }
}
