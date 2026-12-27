using Sukod.UI;

namespace Sukod.Tests.UI;

public class NoticesTests
{
    /// <summary>These licences ask for their text in every copy of the app.</summary>
    [Fact]
    public void The_app_carries_the_licences_of_everything_it_contains()
    {
        using var reader = new StreamReader(typeof(App).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.md")!);
        var text = reader.ReadToEnd();

        Assert.All(
            ["AvaloniaUI", "Nikita Tsukanov", "Xamarin, Inc.", "HarfBuzz", ".NET Foundation", "Outfit Project Authors", "ANGLE Project",
                "Tom Deseyn", "2021 RikkaW", "Apache License", "SIL OPEN FONT LICENSE"],
            (string owner) => Assert.Contains(owner, text));
    }
}
