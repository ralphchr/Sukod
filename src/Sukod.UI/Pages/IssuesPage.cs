using Sukod.Core;

namespace Sukod.UI.Pages;

public sealed record IssueRow(string Path, string Reason)
{
    public string Label => $"{Path}, {Reason}";
}

/// <summary>Everything a scan couldn't read, and why.</summary>
public sealed class IssuesPage(Shell shell, OpenScan scan) : Page(shell)
{
    public override string Title { get; } = $"{Texts.Items(scan.Result.Issues.Count)} couldn't be read";

    public string Explanation { get; } =
        "Whatever has an unknown size is missing from all totals. Files where only the date is invalid are counted."
        + (scan.Result.IsLimited ? " A scan with more access may read more." : "");

    public IReadOnlyList<IssueRow> Rows { get; } = scan.Result.Issues
        .Select(issue => new IssueRow(issue.Path, Texts.Reason(issue))).ToList();
}
