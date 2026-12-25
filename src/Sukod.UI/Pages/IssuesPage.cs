using Sukod.Core;

namespace Sukod.UI.Pages;

public sealed record IssueRow(string Path, string Reason, string Detail);

/// <summary>Everything a scan couldn't read, and why.</summary>
public sealed class IssuesPage(Shell shell, OpenScan scan) : Page(shell)
{
    public string Title { get; } = $"{Texts.Items(scan.Result.Issues.Count)} couldn't be read";

    public string Explanation { get; } = scan.Result.IsLimited
        ? "Their size is unknown and missing from all totals. A scan with more access can read most of them."
        : "Their size is unknown and missing from all totals.";

    public IReadOnlyList<IssueRow> Rows { get; } = scan.Result.Issues
        .Select(issue => new IssueRow(issue.Path, Texts.Reason(issue.Reason), issue.Detail)).ToList();
}
