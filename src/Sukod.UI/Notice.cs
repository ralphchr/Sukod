namespace Sukod.UI;

/// <summary>A short message at the bottom of the screen, with at most one action.</summary>
public sealed record Notice(string Text, string? ActionText = null, Action? Action = null)
{
    /// <summary>
    /// Everything went well, or it only says what to do now. There is no need to close it: it goes when another page opens.
    /// </summary>
    public bool IsDone { get; init; }

    public bool HasAction => Action is not null;

    public void Act() => Action?.Invoke();
}
