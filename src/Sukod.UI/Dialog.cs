namespace Sukod.UI;

/// <summary>A question on top of everything else.</summary>
/// <param name="confirm">Text of the button that agrees, or null when there is nothing to agree to.</param>
public class Dialog(string title, string text, string? confirm) : Observable
{
    private static readonly TimeSpan LockTime = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _isUnlocked;

    public string Title { get; } = title;

    public string Text { get; } = text;

    public string? Confirm { get; } = confirm;

    public bool CanConfirm => Confirm is not null;

    public string NoText => CanConfirm ? "Cancel" : "Close";

    /// <summary>Warnings, each on its own line.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>What the question is about, with full paths.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    public bool HasItems => Items.Count > 0;

    /// <summary>
    /// Agreeing can't be undone. The button is in another place than usual and locked for a moment, so that a double
    /// click on the question before can't answer this one too.
    /// </summary>
    public bool IsDangerous { get; init; }

    public bool IsUnlocked => _isUnlocked || !IsDangerous;

    public bool ShowsYes => CanConfirm && !IsDangerous;

    public bool ShowsDangerousYes => CanConfirm && IsDangerous;

    public Task<bool> Answer => _answer.Task;

    /// <summary>Call when the question is on screen.</summary>
    public async Task UnlockAsync()
    {
        if (IsUnlocked)
            return;
        await Task.Delay(LockTime);
        _isUnlocked = true;
        Changed(nameof(IsUnlocked));
    }

    public void Yes()
    {
        if (IsUnlocked)
            _answer.TrySetResult(true);
    }

    public void No() => _answer.TrySetResult(false);
}
