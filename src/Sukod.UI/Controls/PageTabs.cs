using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Sukod.UI.Controls;

/// <summary>A tab strip that can have no marked tab. The normal one marks its first tab then.</summary>
public class PageTabs : TabStrip
{
    public PageTabs() => SelectionMode = SelectionMode.Single;

    protected override Type StyleKeyOverride => typeof(TabStrip);
}
