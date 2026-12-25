namespace Sukod.UI;

/// <summary>A question on top of everything else.</summary>
public class Dialog(string title, string text, string confirm) : Observable
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Title { get; } = title;

    public string Text { get; } = text;

    public string Confirm { get; } = confirm;

    public bool IsDangerous { get; init; }

    public Task<bool> Answer => _answer.Task;

    public void Yes() => _answer.TrySetResult(true);

    public void No() => _answer.TrySetResult(false);
}
