namespace Sukod.UI.Pages;

public sealed class SettingsPage(Shell shell) : Page(shell)
{
    public Settings Settings => Shell.Settings;

    public string Version { get; } =
        $"Version {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}";
}
