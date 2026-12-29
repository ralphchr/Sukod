using Sukod.Core;

namespace Sukod.UI.Pages;

public sealed record IssueRow(string Path, string Reason)
{
    public string Label => $"{Path}, {Reason}";

    /// <summary>The scan that knows what the path is, if there is one.</summary>
    public FileTree? Tree { get; init; }

    public string Icon => Tree?.Find(Path) is { } index ? Badge.IconOf(Tree, index) : "IconWarning";
}

/// <summary>Everything that couldn't be read or deleted, and why.</summary>
public sealed class IssuesPage(Shell shell, string title, string explanation, IReadOnlyList<IssueRow> rows) : Page(shell)
{
    public override string Title { get; } = title;

    public string Explanation { get; } = explanation;

    public IReadOnlyList<IssueRow> Rows { get; } = [.. rows.Select(row => row with { Tree = shell.Scan?.Tree })];
}
