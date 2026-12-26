using Android.App;
using Android.Content;
using Android.OS;

namespace Sukod.Droid;

/// <summary>
/// Waits for the answer to a question that another app asks. That app may never answer, for example when the user
/// leaves the question with the home key, so coming back to Sukod ends the wait as well.
/// </summary>
internal sealed class ReturnToApp : Java.Lang.Object, Application.IActivityLifecycleCallbacks
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    private readonly TaskCompletionSource _back = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _inFront;

    /// <summary>Must be called on the main thread. The answer may still be missing afterwards.</summary>
    public static async Task OrAsync(Context context, Task answer)
    {
        var application = (Application)context.ApplicationContext!;
        var callbacks = new ReturnToApp();
        application.RegisterActivityLifecycleCallbacks(callbacks);
        try
        {
            await Task.WhenAny(answer, callbacks._back.Task, Task.Delay(Limit));
        }
        finally
        {
            application.UnregisterActivityLifecycleCallbacks(callbacks);
        }
    }

    public async void OnActivityResumed(Activity activity)
    {
        // the answer can arrive just after the app is back, and turning the phone brings it to the front only for a moment
        _inFront = true;
        await Task.Delay(1000);
        if (_inFront)
            _back.TrySetResult();
    }

    public void OnActivityPaused(Activity activity) => _inFront = false;

    public void OnActivityCreated(Activity activity, Bundle? savedInstanceState)
    {
    }

    public void OnActivityStarted(Activity activity)
    {
    }

    public void OnActivityStopped(Activity activity)
    {
    }

    public void OnActivitySaveInstanceState(Activity activity, Bundle outState)
    {
    }

    public void OnActivityDestroyed(Activity activity)
    {
    }
}
