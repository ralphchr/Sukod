namespace Sukod.UI.Pages;

public sealed class SettingsPage(Shell shell) : Page(shell)
{
    public override string Title => "Settings";

    public Settings Settings => Shell.Settings;

    public string Version { get; } =
        $"Version {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}";

    public void ShowLicences() => Shell.Open(new LicencesPage(Shell));
}
