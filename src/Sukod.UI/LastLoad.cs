namespace Sukod.UI;

/// <summary>
/// Reads something for a page in the background. When a new load starts before the last one has ended, only the new one
/// is shown, whatever becomes of the other.
/// </summary>
public sealed class LastLoad
{
    private CancellationTokenSource _last = new();

    /// <param name="show">Gets the result, on the thread that called.</param>
    /// <param name="fail">Has to put the error on screen, because nothing else would notice it.</param>
    public async Task RunAsync<T>(Func<CancellationToken, T> read, Action<T> show, Action<Exception> fail)
    {
        _last.Cancel();
        var cancel = (_last = new CancellationTokenSource()).Token;
        T result;
        try
        {
            result = await Task.Run(() => read(cancel));
        }
        catch (Exception e)
        {
            if (!cancel.IsCancellationRequested)
                fail(e);
            return;
        }

        if (!cancel.IsCancellationRequested)
            show(result);
    }
}
