using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>A flat list of files from different folders, for example the largest ones.</summary>
public sealed class FileList(Shell shell, OpenScan scan) : Observable
{
    private IReadOnlyList<FileRow> _rows = [];
    private int _selected;
    private FileRow? _onlyRow;
    private bool _areFiles;

    public IReadOnlyList<FileRow> Rows
    {
        get => _rows;
        set
        {
            if (Set(ref _rows, value))
                SelectedCount = 0;
        }
    }

    public bool CanDelete => scan.IsFromThisSystem;

    public int SelectedCount
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value))
                return;
            Changed(nameof(HasSelection));
            Changed(nameof(HasOneSelected));
            Changed(nameof(DeleteText));
            Changed(nameof(ShortDeleteText));
        }
    }

    /// <summary>The marked row, when it is exactly one.</summary>
    public FileRow? OnlyRow
    {
        set
        {
            if (Set(ref _onlyRow, value))
                Changed(nameof(DeleteText));
        }
    }

    /// <summary>No folder is marked.</summary>
    public bool AreFiles
    {
        set
        {
            if (Set(ref _areFiles, value))
                Changed(nameof(DeleteText));
        }
    }

    public bool HasSelection => _selected > 0;

    public bool HasOneSelected => _selected == 1;

    /// <summary>Names a single file, so that nobody deletes the wrong one.</summary>
    public string DeleteText => HasOneSelected && _onlyRow is { } row ? $"Delete {Texts.Name(row.Name)}"
        : HasSelection ? $"Delete {Texts.Marked(_selected, _areFiles)}" : "Delete";

    /// <summary>For a phone, which has no room for names in buttons.</summary>
    public string ShortDeleteText => HasSelection ? $"Delete {Texts.Number(_selected)}" : "Delete";

    /// <summary>Makes the rows for entries. Can run on any thread.</summary>
    public FileRow[] RowsFor(int[] entries) => Array.ConvertAll(entries, index => new FileRow(scan, index));

    public Task DeleteAsync(IEnumerable<FileRow> rows) => DeleteFlow.RunAsync(shell, scan, rows.Select(row => row.Index).ToArray());

    public void ShowInFolders(FileRow row)
    {
        scan.LookAt(scan.Tree.Parent(row.Index), row.Index);
        var folders = shell.Tabs.Select(tab => tab.Page).OfType<FoldersPage>().First();
        // a picture may have no room for it
        folders.View = FolderView.List;
        shell.Show(folders);
    }
}

/// <summary>One file or folder of a <see cref="FileList"/>. Texts are made when the row is drawn.</summary>
public sealed class FileRow(OpenScan scan, int index)
{
    private readonly FileTree _tree = scan.Tree;

    public int Index { get; } = index;

    public string Name => _tree.Name(Index);

    public bool IsFolder => _tree.IsFolder(Index);

    public string Folder => _tree.FullPath(_tree.Parent(Index));

    public string Icon => Badge.IconOf(_tree, Index);

    public string SizeText => scan.SizeText(Index);

    public string DateText => _tree.Modified(Index) is { } time ? Texts.Day(time) : "";

    public IReadOnlyList<Badge> Badges => Badge.For(scan, Index);

    /// <summary>Second line on narrow screens.</summary>
    public string Details => string.Join(", ", Badges.Select(badge => badge.Text).Append(Folder));

    /// <summary>What a screen reader says.</summary>
    public string Label => string.Join(", ", new[] { Name, SizeText, DateText, Folder }
        .Concat(Badges.Select(badge => badge.Text)).Where(part => part.Length > 0));
}
