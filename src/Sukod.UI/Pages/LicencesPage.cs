namespace Sukod.UI.Pages;

public sealed record LicenceText(string Text, bool IsHeading);

/// <summary>The licences of everything that is in the app.</summary>
public sealed class LicencesPage(Shell shell) : Page(shell)
{
    public override string Title => "Licences";

    /// <summary>One for each paragraph, because the whole text at once is too much for one layout.</summary>
    public IReadOnlyList<LicenceText> Texts { get; } = Read();

    private static List<LicenceText> Read()
    {
        using var file = new StreamReader(typeof(LicencesPage).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.md")!);
        return [.. file.ReadToEnd().ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(text => text.Trim('\n')).Where(text => text.Length > 0)
            // a heading of the file stands between two rulers
            .Select(text => text.Split('\n') is [_, ['#', '#', ' ', .. var heading], _] ? new LicenceText(heading, true)
                : text.StartsWith("# ") ? new LicenceText(text[2..], true) : new LicenceText(text, false))];
    }
}
