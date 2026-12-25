namespace Sukod.UI;

/// <summary>A question on top of everything else.</summary>
/// <param name="confirm">Text of the button that agrees, or null when there is nothing to agree to.</param>
public class Dialog(string title, string text, string? confirm) : Observable
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Title { get; } = title;

    public string Text { get; } = text;

    public string? Confirm { get; } = confirm;

    public bool CanConfirm => Confirm is not null;

    public string NoText => CanConfirm ? "Cancel" : "Close";

    /// <summary>Warnings, each on its own line.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>A list that belongs to the last note.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    public bool HasItems => Items.Count > 0;

    public bool IsDangerous { get; init; }

    public Task<bool> Answer => _answer.Task;

    public void Yes() => _answer.TrySetResult(true);

    public void No() => _answer.TrySetResult(false);
}
