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

    public AccessState State
    {
        get
        {
            try
            {
                if (ShizukuApi.PingBinder())
                    return ShizukuApi.IsPreV11 ? AccessState.Unavailable
                        : ShizukuApi.CheckSelfPermission() == (int)Android.Content.PM.Permission.Granted ? AccessState.Granted
                        : AccessState.NeedsApproval;
            }
            catch (Java.Lang.Exception)
            {
                // it ended after it had answered, which must not hide the other ways to scan
            }

            return StartPage is null ? AccessState.Unavailable : AccessState.NeedsApproval;
        }
    }

    public string Explanation =>
        "Also finds what other apps keep in Android/data and Android/obb. You can look at it, but not delete it. "
        + (State == AccessState.Granted ? "Shizuku lets Sukod read these folders."
            : ShizukuApi.PingBinder() ? "Shizuku will ask you to allow it."
            : StartPage is not null ? "Shizuku is installed but not running. Start it in its app first."
            : "This needs the free app Shizuku, which isn't installed.")
        + " So far this was only tested on an emulator.";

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

        var answer = new Answer();
        ShizukuApi.AddRequestPermissionResultListener(answer);
        try
        {
            ShizukuApi.RequestPermission(1);
            await ReturnToApp.OrAsync(context, answer.Given);
            return State == AccessState.Granted ? AccessRequestResult.Granted : AccessRequestResult.Declined;
        }
        finally
        {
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

    private sealed class Answer : Java.Lang.Object, ShizukuApi.IOnRequestPermissionResultListener
    {
        private readonly TaskCompletionSource _given = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Given => _given.Task;

        public void OnRequestPermissionResult(int requestCode, int grantResult) => _given.TrySetResult();
    }
}
