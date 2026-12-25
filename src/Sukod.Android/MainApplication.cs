using Android.App;
using Android.Runtime;
using Avalonia.Android;
using Sukod.UI;

namespace Sukod.Droid;

[Application]
public class MainApplication(nint javaReference, JniHandleOwnership transfer)
    : AvaloniaAndroidApplication<App>(javaReference, transfer)
{
    public override void OnCreate()
    {
        App.Platform = new AndroidPlatform(this);
        base.OnCreate();
    }
}
