using System.Text.RegularExpressions;

namespace Sukod.UI.Pages;

/// <param name="IsPart">The name of a smaller part below a heading.</param>
public sealed record LicenceText(string Text, bool IsHeading = false, bool IsPart = false)
{
    public bool IsPlain => !IsHeading && !IsPart;
}

/// <summary>The app's own licence, then those of everything else that is in it.</summary>
public sealed partial class LicencesPage(Shell shell) : Page(shell)
{
    public override string Title => "Licences";

    /// <summary>One for each paragraph, because the whole text at once is too much for one layout.</summary>
    public IReadOnlyList<LicenceText> Texts { get; } = [new("Sukod", IsHeading: true), .. Read("LICENSE"), .. Read("THIRD-PARTY-NOTICES.md")];

    private static List<LicenceText> Read(string name)
    {
        using var file = new StreamReader(typeof(LicencesPage).Assembly.GetManifestResourceStream(name)!);
        return [.. file.ReadToEnd().ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(text => text.Trim('\n')).Where(text => text.Length > 0)
            // a heading of the file stands between two rulers
            .Select(text => text.Split('\n') is [_, ['#', '#', ' ', .. var heading], _] ? new LicenceText(heading, IsHeading: true)
                : text.StartsWith("# ") ? new LicenceText(text[2..], IsHeading: true)
                : text.StartsWith("### ") ? new LicenceText(text[4..], IsPart: true) : new LicenceText(WrappedLine().Replace(text, " ")))];
    }

    /// <summary>
    /// The end of a line that is long enough to be wrapped only for its width, or a phone would wrap it once more after
    /// a few words. Rulers, points of a list, comments, copyright lines and links keep their own line.
    /// </summary>
    [GeneratedRegex(@"(?<=[^\n]{54}[^\n=*#-])\n(?>[ \t]*)(?![-*=#+|/•]|\(?\w{1,4}[.)]\s|Copyright|https?:)")]
    private static partial Regex WrappedLine();
}
