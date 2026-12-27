namespace Sukod.UI;

/// <summary>One screen. The matching view is chosen by type in MainView.</summary>
public abstract class Page(Shell shell) : Observable
{
    public Shell Shell { get; } = shell;

    /// <summary>Heading of the page, and what a screen reader says when the page opens.</summary>
    public abstract string Title { get; }

    /// <summary>Called every time the page comes on screen.</summary>
    public virtual void Shown()
    {
    }

    /// <summary>Goes one step back inside the page. False when there is none.</summary>
    public virtual bool Back() => false;
}
