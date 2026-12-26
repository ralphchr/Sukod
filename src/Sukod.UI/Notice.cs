namespace Sukod.UI;

/// <summary>A short message at the bottom of the screen, with at most one action.</summary>
public sealed record Notice(string Text, string? ActionText = null, Action? Action = null)
{
    public bool HasAction => Action is not null;

    public void Act() => Action?.Invoke();
}
