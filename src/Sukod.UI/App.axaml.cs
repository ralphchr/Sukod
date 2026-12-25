using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Sukod.Core;

namespace Sukod.UI;

public partial class App : Application
{
    /// <summary>Set by the app head before the interface starts.</summary>
    public static IPlatform Platform { get; set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            // Android can throw the view away at any time, the scan has to survive that
            var shell = new Shell(Platform);
            activity.MainViewFactory = () => new MainView(shell);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
