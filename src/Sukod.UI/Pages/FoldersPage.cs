using Avalonia;
using Avalonia.Collections;
using Sukod.Core;

namespace Sukod.UI.Pages;

public enum FolderView
{
    List,
    Map,
    Ring,
}

/// <summary>
/// All folders and files as a tree, or one folder as a picture. Only the rows of open folders exist, in one flat list.
/// </summary>
public sealed class FoldersPage : Page
{
    private readonly OpenScan _scan;
    private int _selected;
    private int? _onlyRow;
    private bool _areFiles;
    private int? _marked;
    private FolderView _view;

    public FoldersPage(Shell shell, OpenScan scan) : base(shell)
    {
        _scan = scan;
        scan.Changed += TakeOutDeleted;
        Loaded = LoadAsync();
    }

    /// <summary>Completes when the first level is there.</summary>
    public Task Loaded { get; }

    public AvaloniaList<TreeRow> Rows { get; } = [];

    public FileTree Tree => _scan.Tree;

    public OpenScan Scan => _scan;

    public override string Title => _scan.Name;

    public string Summary =>
        $"{(_scan.IsIncomplete(FileTree.Root) ? "At least " : "")}{ByteSize.Format(Tree.Size(FileTree.Root))} in {Texts.Files(Tree.FileCount(FileTree.Root))}";

    public bool IsCancelled => _scan.Result.Cancelled;

    public bool HasSizeOnDisk => _scan.Result.HasSizeOnDisk;

    public IReadOnlyList<FolderView> Views { get; } = Enum.GetValues<FolderView>();

    public FolderView View
    {
        get => _view;
        set
        {
            if (!Set(ref _view, value))
                return;
            Changed(nameof(IsList));
            SelectionChanged();
        }
    }

    public bool IsList => View == FolderView.List;

    /// <summary>The folder in the picture.</summary>
    public string Place => Tree.FullPath(_scan.Folder);

    /// <summary>The entry that the picture on screen shows as marked. Only this one can be deleted there.</summary>
    public int? Marked
    {
        get => _marked;
        set
        {
            if (!Set(ref _marked, value))
                return;
            Changed(nameof(MarkedText));
            Changed(nameof(MarkedSize));
            SelectionChanged();
        }
    }

    /// <summary>
    /// Always says what the button would delete, because the picture's own line can be about the entry under the pointer
    /// or scrolled away.
    /// </summary>
    public string MarkedText => _marked is { } index ? $"Marked: {Texts.Name(Tree.Name(index))}" : "";

    /// <summary>On its own, so that no long name can push it off the screen.</summary>
    public string MarkedSize => _marked is { } index ? _scan.SizeText(index) : "";

    public bool CanGoUp => _scan.Folder != FileTree.Root;

    public bool CanDelete => _scan.IsFromThisSystem;

    /// <summary>Marked rows of the list, or what is marked in the picture.</summary>
    public int SelectedCount
    {
        get => IsList ? _selected : _marked is null ? 0 : 1;
        set
        {
            if (Set(ref _selected, value))
                SelectionChanged();
        }
    }

    /// <summary>The entry of the marked row, when it is exactly one.</summary>
    public int? OnlyRow
    {
        set
        {
            if (Set(ref _onlyRow, value))
                SelectionChanged();
        }
    }

    /// <summary>No folder is marked.</summary>
    public bool AreFiles
    {
        set
        {
            if (Set(ref _areFiles, value))
                SelectionChanged();
        }
    }

    public bool HasSelection => SelectedCount > 0;

    /// <summary>Names a single entry, so that nobody deletes the wrong one.</summary>
    public string DeleteText => !HasSelection ? "Delete"
        : SelectedCount == 1 && (IsList ? _onlyRow : _marked) is { } index ? $"Delete {Texts.Name(Tree.Name(index))}"
        : $"Delete {Texts.Marked(SelectedCount, _areFiles)}";

    /// <summary>For a phone, where the button shares its line with the switch.</summary>
    public string ShortDeleteText => HasSelection ? $"Delete {Texts.Number(SelectedCount)}" : "Delete";

    public Task ToggleAsync(TreeRow row)
    {
        if (!row.IsOpen)
            return OpenAsync(row);
        Close(row);
        return Task.CompletedTask;
    }

    public async Task OpenAsync(TreeRow row)
    {
        if (row.IsOpen || !row.CanOpen)
            return;
        row.IsOpen = true;
        var turn = ++row.Openings;
        var children = await ChildrenAsync(row.Index, row);
        // it can be closed, opened once more or gone by now
        if (row.IsOpen && turn == row.Openings && Rows.IndexOf(row) is >= 0 and var at)
            Rows.InsertRange(at + 1, children);
    }

    public void Close(TreeRow row)
    {
        row.IsOpen = false;
        var from = Rows.IndexOf(row) + 1;
        var to = from;
        while (to < Rows.Count && Rows[to].Depth > row.Depth)
            to++;
        Rows.RemoveRange(from, to - from);
    }

    /// <summary>Tells the other pages where the user is: inside an open folder, or at a closed folder or file.</summary>
    public void LookAt(TreeRow row)
    {
        // the row that stands for the current place, for example after a change of the view
        if (row.Index == (_scan.Selected ?? _scan.Folder))
            return;
        if (row.IsOpen)
            LookAt(row.Index);
        else
            LookAt(Tree.Parent(row.Index), row.Index);
    }

    public void LookAt(int folder, int? selected = null)
    {
        _scan.LookAt(folder, selected);
        Changed(nameof(Place));
        Changed(nameof(CanGoUp));
    }

    /// <summary>In a picture, to the folder around this one, at the entry the user came from.</summary>
    public override bool Back()
    {
        if (IsList || !CanGoUp)
            return false;
        LookAt(Tree.Parent(_scan.Folder), _scan.Folder);
        return true;
    }

    /// <summary>Opens the folders down to the place the user came from. Null when that is the top.</summary>
    public async Task<TreeRow?> RevealAsync()
    {
        await Loaded;
        var (folder, selected) = (_scan.Folder, _scan.Selected);
        var path = new Stack<int>();
        for (var i = selected ?? folder; i != FileTree.Root; i = Tree.Parent(i))
            path.Push(i);
        TreeRow? row = null;
        while (path.TryPop(out var index))
        {
            if (row is not null)
                await OpenAsync(row);
            if (Rows.FirstOrDefault(item => item.Index == index) is not { } next)
                break;
            row = next;
        }

        // the user was inside it
        if (selected is null && row?.Index == folder)
            await OpenAsync(row);
        return row;
    }

    /// <summary>The row of the folder around a row, or null at the top.</summary>
    public TreeRow? ParentOf(TreeRow row)
    {
        var at = Rows.IndexOf(row);
        while (at >= 0 && Rows[at].Depth >= row.Depth)
            at--;
        return at < 0 ? null : Rows[at];
    }

    public Task DeleteAsync(IEnumerable<TreeRow> rows) =>
        DeleteFlow.RunAsync(Shell, _scan, rows.Select(row => row.Index).ToArray());

    public Task DeleteMarkedAsync() => _marked is { } index ? DeleteFlow.RunAsync(Shell, _scan, [index]) : Task.CompletedTask;

    private void SelectionChanged()
    {
        Changed(nameof(SelectedCount));
        Changed(nameof(HasSelection));
        Changed(nameof(DeleteText));
        Changed(nameof(ShortDeleteText));
    }

    private async Task LoadAsync() => Rows.AddRange(await ChildrenAsync(FileTree.Root, null));

    private Task<TreeRow[]> ChildrenAsync(int folder, TreeRow? parent)
    {
        // sorting a few thousand rows takes less than a frame, and the next key press can already use them
        return Tree.Children(folder).Count < 5000 ? Task.FromResult(Children()) : Task.Run(Children);

        TreeRow[] Children() => [.. TreeQueries.ChildrenBySize(Tree, folder).Select((index, position) => new TreeRow(this, index, parent, position))];
    }

    /// <summary>Keeps the order, so rows don't jump away under the pointer.</summary>
    private void TakeOutDeleted()
    {
        for (var end = Rows.Count; end > 0; end--)
        {
            var start = end;
            while (start > 0 && Tree.Has(Rows[start - 1].Index, EntryFlags.Removed))
                start--;
            if (start == end)
                continue;
            Rows.RemoveRange(start, end - start);
            end = start + 1;
        }

        foreach (var row in Rows)
            row.Refresh();
        Changed("");
    }
}

/// <summary>One visible file or folder. Texts are made when a row is drawn, so a million rows stay small.</summary>
public sealed class TreeRow(FoldersPage page, int index, TreeRow? parent, int position) : Observable
{
    public const double Step = 24;
    public const double SmallStep = 12;

    private const int DeepestStep = 12;
    private const int DeepestSmallStep = 6;

    private static readonly string[] _colours = ["Branch0", "Branch1", "Branch2", "Branch3"];

    private readonly TreeRow? _parent = parent;
    // never the one of the folder around it, or of the folder right before or after it
    private readonly byte _colour = (byte)(parent is null ? position % _colours.Length
        : (parent._colour + 1 + position % (_colours.Length - 1)) % _colours.Length);
    private bool _isOpen;

    public int Index { get; } = index;

    public int Depth { get; } = parent is null ? 0 : parent.Depth + 1;

    /// <summary>How often it was opened, so that only the last time adds rows.</summary>
    public int Openings { get; set; }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!Set(ref _isOpen, value))
                return;
            Changed(nameof(Arrow));
            Changed(nameof(ArrowLabel));
            Changed(nameof(Icon));
            Changed(nameof(Colour));
            Changed(nameof(Label));
        }
    }

    /// <summary>Very deep folders stop moving to the right, so their names keep some room.</summary>
    public Thickness Indent => new(Math.Min(Depth, DeepestStep) * Step, 0, 0, 0);

    public Thickness SmallIndent => new(Math.Min(Depth, DeepestSmallStep) * SmallStep, 0, 0, 0);

    public bool CanOpen => page.Tree.Children(Index).Count > 0;

    public string Arrow => IsOpen ? "IconDown" : "IconNext";

    public string ArrowLabel => $"{(IsOpen ? "Close" : "Open")} {Name}";

    /// <summary>Only an open folder has one, and the lines to its content have the same.</summary>
    public string? Colour => IsOpen ? _colours[_colour] : null;

    /// <summary>Colours of the folders around it, the nearest one first.</summary>
    public IReadOnlyList<string> LineColours
    {
        get
        {
            var colours = new List<string>(Depth);
            for (var folder = _parent; folder is not null; folder = folder._parent)
                colours.Add(_colours[folder._colour]);
            return colours;
        }
    }

    public string Icon => IsOpen ? "IconFolderOpen" : Badge.IconOf(page.Tree, Index);

    public string Name => page.Tree.Name(Index);

    public string SizeText => IsUnknown && IsFolder && page.IsCancelled ? "not scanned" : page.Scan.SizeText(Index);

    public string OnDiskText => IsUnknown ? "" : Texts.Size(page.Tree.Allocated(Index), page.Scan.IsIncomplete(Index));

    public bool HasOnDisk => page.HasSizeOnDisk;

    public string FilesText => HasContent ? Texts.Number(page.Tree.FileCount(Index)) : "";

    /// <summary>Part of the folder around it. Another name of a counted file adds nothing.</summary>
    public double Share => Has(EntryFlags.HardLinkCopy) ? 0
        : Texts.Share(page.Tree.Size(Index), page.Tree.Size(page.Tree.Parent(Index)));

    public string ShareText => IsUnknown ? "" : Texts.Percent(Share);

    public IReadOnlyList<Badge> Badges => Badge.For(page.Scan, Index);

    /// <summary>Second line on narrow screens.</summary>
    public string Details => string.Join(", ", Badges.Select(badge => badge.Text)
        .Append(HasContent ? Texts.Files(page.Tree.FileCount(Index)) : "")
        .Append(HasOnDisk && !IsUnknown && OnDiskText != SizeText ? $"{OnDiskText} on disk" : "")
        .Where(part => part.Length > 0));

    /// <summary>What a screen reader says.</summary>
    public string Label => string.Join(", ", new[] { Name, CanOpen ? IsOpen ? "open folder" : "closed folder" : IsFolder ? "folder" : "file", SizeText, ShareText }
        .Concat(Badges.Select(badge => badge.Text)).Where(part => part.Length > 0));

    private bool IsFolder => Has(EntryFlags.Folder);

    /// <summary>A link leads to another place, so nothing in it is counted here.</summary>
    private bool HasContent => IsFolder && !IsUnknown && !Has(EntryFlags.Link);

    private bool IsUnknown => page.Tree.Size(Index) == 0 && page.Scan.IsIncomplete(Index);

    public Task Toggle() => page.ToggleAsync(this);

    public void Refresh() => Changed("");

    private bool Has(EntryFlags flags) => page.Tree.Has(Index, flags);
}

/// <summary>A short mark for something special about a file or folder.</summary>
public sealed record Badge(string Text, string Hint)
{
    private static readonly (EntryFlags Flag, Badge Badge)[] All =
    [
        (EntryFlags.Protected, new("Protected", "Belongs to the system or needs extra access")),
        (EntryFlags.Hidden, new("Hidden", "Hidden from normal view")),
        (EntryFlags.System, new("System", "Marked as a system file")),
        (EntryFlags.Link, new("Link", "Leads to another place, which is not counted here")),
        (EntryFlags.CloudOnly, new("Online only", "Stored online and takes no space here")),
        (EntryFlags.Unreadable, new("Incomplete", "The size of this, or of something inside, is unknown")),
        (EntryFlags.HardLinkCopy, new("Counted elsewhere", "Another name of a file that is already counted")),
    ];

    public static string IconOf(FileTree tree, int index) =>
        tree.Has(index, EntryFlags.Link) ? "IconLink" : tree.IsFolder(index) ? "IconFolder" : "IconFile";

    public static IReadOnlyList<Badge> For(OpenScan scan, int index)
    {
        var flags = scan.Tree.Flags(index) | (scan.IsIncomplete(index) ? EntryFlags.Unreadable : EntryFlags.None);
        if ((flags & ~EntryFlags.Folder) == 0)
            return [];
        // protected files are always hidden system files, one mark says it all
        if ((flags & EntryFlags.Protected) != 0)
            flags &= ~(EntryFlags.Hidden | EntryFlags.System);
        return [.. All.Where(mark => (flags & mark.Flag) != 0).Select(mark => mark.Badge)];
    }
}
