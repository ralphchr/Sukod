using Sukod.Core;

namespace Sukod.UI.Pages;

/// <summary>A flat list of files from different folders, for example the largest ones.</summary>
public sealed class FileList(Shell shell, OpenScan scan) : Observable
{
    private IReadOnlyList<FileRow> _rows = [];
    private int _selected;

    public IReadOnlyList<FileRow> Rows
    {
        get => _rows;
        set => Set(ref _rows, value);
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
        }
    }

    public bool HasSelection => _selected > 0;

    public bool HasOneSelected => _selected == 1;

    public string DeleteText => HasSelection ? $"Delete {Texts.Items(_selected)}" : "Delete";

    /// <summary>Makes the rows for entries. Can run on any thread.</summary>
    public FileRow[] RowsFor(int[] entries) => Array.ConvertAll(entries, index => new FileRow(scan.Tree, index));

    public Task DeleteAsync(IEnumerable<FileRow> rows) => DeleteFlow.RunAsync(shell, scan, rows.Select(row => row.Index).ToArray());

    public void ShowInFolders(FileRow row)
    {
        scan.LookAt(scan.Tree.Parent(row.Index), row.Index);
        shell.Show(shell.Tabs.First(tab => tab.Page is FoldersPage).Page);
    }

    public void Mark(FileRow row) => scan.LookAt(scan.Tree.Parent(row.Index), row.Index);
}

/// <summary>One file or folder of a <see cref="FileList"/>. Texts are made when the row is drawn.</summary>
public sealed class FileRow(FileTree tree, int index)
{
    public int Index { get; } = index;

    public string Name => tree.Name(Index);

    public string Folder => tree.FullPath(tree.Parent(Index));

    public string Icon => tree.Has(Index, EntryFlags.Link) ? "IconLink" : tree.IsFolder(Index) ? "IconFolder" : "IconFile";

    public string SizeText => ByteSize.Format(tree.Size(Index));

    public string DateText => tree.Modified(Index) is { } time ? Texts.Day(time) : "";

    public IReadOnlyList<Badge> Badges => Badge.For(tree.Flags(Index));

    /// <summary>What a screen reader says.</summary>
    public string Label => string.Join(", ", new[] { Name, SizeText, DateText, Folder }
        .Concat(Badges.Select(badge => badge.Text)).Where(part => part.Length > 0));
}
