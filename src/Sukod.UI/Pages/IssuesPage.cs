using Sukod.Core;

namespace Sukod.UI.Pages;

public sealed record IssueRow(string Path, string Reason);

/// <summary>Everything that couldn't be read or deleted, and why.</summary>
public sealed class IssuesPage(Shell shell, string title, string explanation, IReadOnlyList<IssueRow> rows) : Page(shell)
{
    public string Title { get; } = title;

    public string Explanation { get; } = explanation;

    public IReadOnlyList<IssueRow> Rows { get; } = rows;
}
