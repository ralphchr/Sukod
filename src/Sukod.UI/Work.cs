namespace Sukod.UI;

/// <summary>Something that takes a while. It stays on screen with its stop button until it has really ended.</summary>
public sealed class Work(string text, string stopText = "Cancel") : Observable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _text = text;

    public string Text
    {
        get => _text;
        set => Set(ref _text, value);
    }

    public string StopText { get; } = stopText;

    /// <summary>Why other buttons are off.</summary>
    public string Reason => "Scanning, saving and deleting have to wait until this ends.";

    /// <summary>Saving reads the results on screen, and a running scan doesn't change those.</summary>
    public bool FitsWithScan { get; init; }

    public CancellationToken Token => _stop.Token;

    public bool IsStopping => _stop.IsCancellationRequested;

    /// <summary>Completes when nothing of it runs any more.</summary>
    public Task Ended => _ended.Task;

    public void Stop() => StopWith("Stopping");

    public void StopWith(string text)
    {
        _stop.Cancel();
        Text = text;
        Changed(nameof(IsStopping));
    }

    internal void End() => _ended.SetResult();
}
