using Android.App;
using Android.Content;
using Android.OS;
using IO.Github.Ralphchr.Sukod;
using Microsoft.Win32.SafeHandles;
using Rikka.Shizuku;
using Sukod.Core;
using Sukod.Droid.Shell;
using ShizukuApi = Rikka.Shizuku.Shizuku;

namespace Sukod.Droid;

/// <summary>Starts the listing program through Shizuku, which has the rights of adb.</summary>
internal sealed class ShizukuAccess(Context context)
{
    private const string App = "moe.shizuku.privileged.api";

    private readonly object _gate = new();
    private Connection? _connection;

    public AccessState State =>
        ShizukuApi.PingBinder()
            ? ShizukuApi.IsPreV11 ? AccessState.Unavailable
            : ShizukuApi.CheckSelfPermission() == (int)Android.Content.PM.Permission.Granted ? AccessState.Granted
            : AccessState.NeedsApproval
        : StartPage is null ? AccessState.Unavailable
        : AccessState.NeedsApproval;

    public string Explanation =>
        "Also finds what other apps keep in Android/data and Android/obb. You can look at it, but not delete it. "
        + (State == AccessState.Granted ? "Shizuku lets Sukod read these folders."
            : ShizukuApi.PingBinder() ? "Shizuku will ask you to allow it."
            : StartPage is not null ? "Shizuku is installed but not running. Start it in its app first."
            : "This needs the free app Shizuku, which isn't installed.");

    private Intent? StartPage => context.PackageManager!.GetLaunchIntentForPackage(App);

    public async Task<AccessRequestResult> RequestAsync()
    {
        switch (State)
        {
            case AccessState.Granted:
                return AccessRequestResult.Granted;
            case AccessState.Unavailable:
                return AccessRequestResult.Declined;
        }

        if (!ShizukuApi.PingBinder())
        {
            // installed but not started, which only the user can do
            context.StartActivity(StartPage!.AddFlags(ActivityFlags.NewTask));
            return AccessRequestResult.SettingsOpened;
        }

        var application = (Application)context.ApplicationContext!;
        var answer = new Answer(() => State == AccessState.Granted);
        ShizukuApi.AddRequestPermissionResultListener(answer);
        application.RegisterActivityLifecycleCallbacks(answer);
        try
        {
            ShizukuApi.RequestPermission(1);
            return await answer.Granted.Task ? AccessRequestResult.Granted : AccessRequestResult.Declined;
        }
        finally
        {
            application.UnregisterActivityLifecycleCallbacks(answer);
            ShizukuApi.RemoveRequestPermissionResultListener(answer);
        }
    }

    /// <summary>Must not be called on the main thread, because that one receives the connection.</summary>
    public ShellSession Open()
    {
        try
        {
            return Open(Connect());
        }
        catch (Exception e) when (e is Java.Lang.Exception or TimeoutException)
        {
            throw new IOException("Shizuku has stopped or took the access back.", e);
        }
    }

    private IBinder Connect()
    {
        lock (_gate)
        {
            if (_connection is { Service: { IsCompletedSuccessfully: true, Result.IsBinderAlive: true } service })
                return service.Result;
            _connection = new Connection();
            ShizukuApi.BindUserService(
                new ShizukuApi.UserServiceArgs(new ComponentName(context, Java.Lang.Class.FromType(typeof(ListerService))))
                    .Daemon(false)!.ProcessNameSuffix("lister")!.Version(1)!,
                _connection);
            return _connection.Service.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        }
    }

    private static ShellSession Open(IBinder service)
    {
        var paths = ParcelFileDescriptor.CreatePipe()!;
        var answers = ParcelFileDescriptor.CreatePipe()!;
        var requests = new FileStream(new SafeFileHandle(paths[1].DetachFd(), true), FileAccess.Write, 0);
        var results = new FileStream(new SafeFileHandle(answers[0].DetachFd(), true), FileAccess.Read, 0);
        var data = Parcel.Obtain();
        var reply = Parcel.Obtain();
        try
        {
            data.WriteFileDescriptor(paths[0].FileDescriptor!);
            data.WriteFileDescriptor(answers[1].FileDescriptor!);
            service.Transact(ListerService.List, data, reply, 0);
            reply.ReadException();
            return new ShellSession(requests, results);
        }
        catch
        {
            requests.Dispose();
            results.Dispose();
            throw;
        }
        finally
        {
            // the service has its own copies; while these stay open, the end of a pipe would never be noticed
            paths[0].Close();
            answers[1].Close();
            data.Recycle();
            reply.Recycle();
        }
    }

    private sealed class Connection : Java.Lang.Object, IServiceConnection
    {
        private readonly TaskCompletionSource<IBinder> _service = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IBinder> Service => _service.Task;

        public void OnServiceConnected(ComponentName? name, IBinder? service) => _service.TrySetResult(service!);

        public void OnServiceDisconnected(ComponentName? name)
        {
            // Open notices that the process is gone
        }
    }

    /// <summary>Shizuku says nothing when the user leaves its question with the home key, so coming back counts as an answer too.</summary>
    private sealed class Answer(Func<bool> isGranted)
        : Java.Lang.Object, ShizukuApi.IOnRequestPermissionResultListener, Application.IActivityLifecycleCallbacks
    {
        public TaskCompletionSource<bool> Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnRequestPermissionResult(int requestCode, int grantResult) =>
            Granted.TrySetResult(grantResult == (int)Android.Content.PM.Permission.Granted);

        public async void OnActivityResumed(Activity activity)
        {
            // the real answer can arrive just after the app is back
            await Task.Delay(1000);
            Granted.TrySetResult(isGranted());
        }

        public void OnActivityCreated(Activity activity, Bundle? savedInstanceState)
        {
        }

        public void OnActivityStarted(Activity activity)
        {
        }

        public void OnActivityPaused(Activity activity)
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
}
