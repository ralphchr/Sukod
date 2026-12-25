using Android.App;
using Android.Content.PM;
using Avalonia.Android;

namespace Sukod.Droid;

[Activity(
    Label = "Sukod",
    Theme = "@style/SukodTheme",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity;
