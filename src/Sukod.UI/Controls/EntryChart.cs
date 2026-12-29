using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>
/// A picture of one folder. Folders open with a click or Enter, and the arrow keys move between entries. The way back is up
/// to the page. A line below always says in words what is under the pointer or marked.
/// </summary>
public abstract class EntryChart : Panel
{
    public static readonly StyledProperty<FileTree?> TreeProperty = AvaloniaProperty.Register<EntryChart, FileTree?>(nameof(Tree));

    public static readonly StyledProperty<int> FolderProperty = AvaloniaProperty.Register<EntryChart, int>(nameof(Folder));

    public static readonly StyledProperty<int?> SelectedProperty = AvaloniaProperty.Register<EntryChart, int?>(nameof(Selected));

    public static readonly StyledProperty<EntryFilter> FilterProperty =
        AvaloniaProperty.Register<EntryChart, EntryFilter>(nameof(Filter), EntryFilter.Everything);

    public static readonly StyledProperty<Func<int, bool>?> IsIncompleteProperty =
        AvaloniaProperty.Register<EntryChart, Func<int, bool>?>(nameof(IsIncomplete));

    public static readonly DirectProperty<EntryChart, int?> MarkedProperty =
        AvaloniaProperty.RegisterDirect<EntryChart, int?>(nameof(Marked), chart => chart.Marked);

    private const double Gap = 12;

    private readonly TextBlock _details = new() { Classes = { "small", "cut", "wrap" }, MaxLines = 2 };
    private CancellationTokenSource? _cancel;
    // kept for as long as it is right, because with a filter it takes a pass through the whole tree
    private Task<FolderContent>? _content;
    private CancellationTokenSource? _cancelContent;
    // what the picture on screen was made from
    private FolderContent? _shown;
    private ChartItem? _pointed;
    private int? _marked;
    private int? _place;
    private string _summary = "";
    // the summary has more to say than the total
    private bool _isNews;
    // the entries of the last folder are still on screen
    private bool _isStale = true;

    protected EntryChart()
    {
        Focusable = true;
        // Tab leaves the chart from any entry, also on a page with its own tab order
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        FocusAdorner = new FuncTemplate<Control>(() => new Border
        {
            Margin = new Thickness(-4), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("Ink"), [AdornerLayer.IsClipEnabledProperty] = false,
        });
        Children.Add(_details);
        ActualThemeVariantChanged += (_, _) =>
        {
            foreach (var child in Children)
                child.InvalidateVisual();
        };
        AddHandler(TappedEvent, (_, e) =>
        {
            if (ItemAt(e) is { } item)
                Activate(item);
        });
    }

    /// <summary>Raised after the user opened a folder or marked an entry, and when what was shown or marked is gone.</summary>
    public event EventHandler? PlaceChanged;

    /// <summary>Setting it goes to its root, so set the folder after it.</summary>
    public FileTree? Tree
    {
        get => GetValue(TreeProperty);
        set => SetValue(TreeProperty, value);
    }

    /// <summary>The folder whose content is shown.</summary>
    public int Folder
    {
        get => GetValue(FolderProperty);
        set => SetValue(FolderProperty, value);
    }

    /// <summary>The marked entry directly inside <see cref="Folder"/>, if any.</summary>
    public int? Selected
    {
        get => GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }

    /// <summary>
    /// <see cref="Selected"/> as soon as the picture on screen shows it, and null until then. Delete only this one, because
    /// the user can see what it is.
    /// </summary>
    public int? Marked
    {
        get => _marked;
        private set => SetAndRaise(MarkedProperty, ref _marked, value);
    }

    /// <summary>
    /// An entry that is only shown, with a ring and not marked, until the user marks something. Set it after
    /// <see cref="Folder"/>.
    /// </summary>
    public int? Place
    {
        get => _place;
        set
        {
            _place = value;
            Tell();
        }
    }

    public EntryFilter Filter
    {
        get => GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
    }

    /// <summary>
    /// Whether the size of an entry, or of anything inside it, is unknown, so that its size is only the least it can be.
    /// Until this is set, everything counts as incomplete: too careful, but never wrong. Also called on another thread.
    /// </summary>
    public Func<int, bool>? IsIncomplete
    {
        get => GetValue(IsIncompleteProperty);
        set => SetValue(IsIncompleteProperty, value);
    }

    /// <summary>Completes when the current folder is on screen.</summary>
    public Task Ready { get; private set; } = Task.CompletedTask;

    /// <summary>The folder on screen holds more than is known. Set before its entries are made.</summary>
    protected internal bool IsPartial { get; private set; }

    protected abstract IReadOnlyList<ChartItem> Items { get; }

    /// <summary>Room for the picture, without the line below it.</summary>
    protected Rect Area { get; private set; }

    /// <summary>Call it after entries were deleted.</summary>
    public void Refresh()
    {
        if (Tree is { } tree)
        {
            var folder = Folder;
            while (tree.Has(folder, EntryFlags.Removed))
                folder = tree.Parent(folder);
            var isMarkGone = Selected is { } selected && tree.Has(selected, EntryFlags.Removed);
            if (folder != Folder || isMarkGone)
                GoTo(folder, isMarkGone ? null : Selected);
        }

        ForgetContent();
        ShowAgain();
    }

    /// <summary>Runs in the background. The result puts everything on screen.</summary>
    protected abstract Action Prepare(FileTree tree, FolderContent content, int folder, Size area, CancellationToken cancel);

    /// <summary>Takes all entries off the screen.</summary>
    protected abstract void Clear();

    /// <summary>The entry an arrow key leads to, or null at the edge.</summary>
    protected abstract ChartItem? Next(ChartItem from, Key arrow);

    /// <summary>False when an entry is too small for the picture, so that the line below has to mention it.</summary>
    protected virtual bool CanSee(ChartItem item) => true;

    /// <summary>True when the picture itself shows the total, so that the line below doesn't have to repeat it.</summary>
    protected virtual bool ShowsTotal => false;

    /// <summary>True when the entries have to be prepared again for another size.</summary>
    protected virtual bool DependsOnSize => false;

    protected virtual ChartItem? ItemAt(RoutedEventArgs e) => (e.Source as Visual)?.FindAncestorOfType<ChartItem>(true);

    protected virtual void MarksChanged()
    {
        foreach (var item in Items)
            item.UpdateMark();
    }

    internal bool IsMarked(ChartItem item) =>
        (item.IsFocused && !IsPlace(item)) || (item.IsGroup ? item == GroupWith(Marked) : item.Index == Marked);

    internal bool IsPlace(ChartItem item) => item.IsGroup ? item == GroupWith(Place) : item.Index == Place;

    internal bool IsPointed(ChartItem item) => item == _pointed;

    internal void Activate(ChartItem item)
    {
        if (!IsCurrent(item))
            return;
        if (!item.IsGroup && Tree!.Children(item.Index).Count > 0)
            GoTo(item.Index, null);
        else
        {
            item.Focus();
            // it may have had the focus already, as the place
            if (item.IsFocused)
                Mark(item);
        }
    }

    /// <summary>What most of the size is, for a folder or a group.</summary>
    internal static string Mostly(FileCategory category) => category switch
    {
        FileCategory.Other => "mostly other files",
        FileCategory.System => "mostly system files",
        _ => $"mostly {category.ToString().ToLowerInvariant()}",
    };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TreeProperty)
        {
            SetCurrentValue(FolderProperty, FileTree.Root);
            SetCurrentValue(SelectedProperty, null);
            // knows nothing about the new tree
            SetCurrentValue(IsIncompleteProperty, null);
        }

        if (change.Property == TreeProperty || change.Property == FilterProperty || change.Property == IsIncompleteProperty)
        {
            ForgetContent();
            ShowAgain();
        }
        else if (change.Property == FolderProperty)
        {
            _place = null;
            ShowAgain();
        }
        else if (change.Property == SelectedProperty)
        {
            if (Selected is not null)
                _place = null;
            // a new picture finds out whether it can stay marked, after the page also had time to change the folder
            if (!_isStale && Selected is { } marked && _shown?.SizeOf(Folder, marked) is null)
                Update();
            // an entry with the focus looks marked, so the focus goes along when the page marks another one
            if (!_isStale && Items.FirstOrDefault(item => item.IsFocused) is { } focused
                && (focused.IsGroup ? Selected is not null : focused.Index != Selected))
                FocusMark();
            Tell();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShowAgain();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _cancel?.Cancel();
        ForgetContent();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source is not ChartItem item || !IsCurrent(item))
            return;
        if (!IsPlace(item))
            Mark(item);
        Tell();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Tell();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || _isStale)
            return;
        var current = Items.FirstOrDefault(item => item.IsFocused);
        switch (e.Key)
        {
            case Key.Enter when current is not null:
                Activate(current);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                // at the edge the page may scroll
                if ((current is null ? Items.FirstOrDefault() : Next(current, e.Key)) is not { } next)
                    return;
                next.Focus(NavigationMethod.Directional);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point(ItemAt(e));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Point(null);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 640;
        // always the same room, or the picture would jump with every text
        _details.Measure(new Size(width, DetailsHeight(width)));
        var below = DetailsHeight(width) + Gap;
        var height = availableSize.Height - below;
        return new Size(width, MeasurePicture(new Size(width, Math.Max(height, 0))) + below);
    }

    /// <summary>Returns the height the picture wants. The room can be endless.</summary>
    protected abstract double MeasurePicture(Size room);

    protected override Size ArrangeOverride(Size finalSize)
    {
        var line = DetailsHeight(finalSize.Width);
        // an empty folder has only this text
        _details.Arrange(new Rect(0, Items.Count == 0 ? 0 : Math.Max(finalSize.Height - line, 0), finalSize.Width, line));
        var before = Area.Size;
        Area = new Rect(0, 0, finalSize.Width, Math.Max(finalSize.Height - line - Gap, 0));
        ArrangePicture(Area);
        // children can't change in the middle of a layout
        if (Area.Size != before && (DependsOnSize || before.Width == 0))
            Dispatcher.UIThread.Post(Update);
        return finalSize;
    }

    protected abstract void ArrangePicture(Rect area);

    private static double DetailsHeight(double width) => width < 700 ? 36 : 18;

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private void GoTo(int folder, int? selected)
    {
        SetCurrentValue(FolderProperty, folder);
        SetCurrentValue(SelectedProperty, selected);
        PlaceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Mark(ChartItem item)
    {
        _place = null;
        int? selected = item.IsGroup ? null : item.Index;
        if (selected == Selected)
            return;
        SetCurrentValue(SelectedProperty, selected);
        PlaceChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Until the next picture is ready, the old one stays on screen, but nothing in it can be marked or opened.</summary>
    private void ShowAgain()
    {
        (_isStale, Marked) = (true, null);
        Update();
    }

    private void Update() => Ready = UpdateAsync();

    private void ForgetContent()
    {
        _cancelContent?.Cancel();
        // both can take 8 bytes for each entry of the scan
        (_content, _shown, Marked) = (null, null, null);
    }

    /// <summary>False for what is left of an older picture, whose numbers can mean something else by now, and for deleted entries.</summary>
    private bool IsCurrent(ChartItem item) => !_isStale && Items.Contains(item) && !Tree!.Has(item.Index, EntryFlags.Removed);

    private async Task UpdateAsync()
    {
        _cancel?.Cancel();
        // the first layout asks again, and so does coming back to the page
        if (Tree is not { } tree || Area.Width == 0 || !this.IsAttachedToVisualTree())
            return;
        var cancel = _cancel = new CancellationTokenSource();
        var (folder, filter, area, isIncomplete) = (Folder, Filter, Area.Size, IsIncomplete ?? (_ => true));
        var hadFocus = false;
        try
        {
            // asked here first, so that whatever the answers need is ready before another thread asks
            var isPartial = isIncomplete(folder);
            if (_content is null)
            {
                var stop = _cancelContent = new CancellationTokenSource();
                _content = Task.Run(() => new FolderContent(tree, filter, isIncomplete, stop.Token), stop.Token);
            }

            var preparing = _content;
            // never goes on at once, however quick the work was, because the caller still has to set the mark after the folder
            var show = await Task.Run(async () => Prepare(tree, await preparing, folder, area, cancel.Token), cancel.Token)
                .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
            if (cancel.IsCancellationRequested)
                return;
            hadFocus = IsKeyboardFocusWithin;
            (_pointed, _shown, IsPartial) = (null, await preparing, isPartial);
            show();
            (_summary, _isNews) = Summary(tree, folder);
        }
        catch (Exception e)
        {
            if (cancel.IsCancellationRequested)
                return;
            hadFocus |= IsKeyboardFocusWithin;
            ForgetContent();
            Clear();
            (_pointed, _shown, _summary, _isNews) = (null, null, Texts.LoadFailed(e), true);
        }

        _isStale = false;
        InvalidateArrange();
        AutomationProperties.SetName(this, _summary);
        // it could be deleted without anybody seeing which one it is
        var isMarkGone = Selected is { } marked && _shown?.SizeOf(folder, marked) is null;
        if (isMarkGone)
            SetCurrentValue(SelectedProperty, null);
        if (_place is { } place && _shown?.SizeOf(folder, place) is null)
            _place = null;
        Tell();
        // the entry that had the focus is gone
        if (hadFocus)
            FocusMark();
        if (isMarkGone)
            PlaceChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FocusMark() =>
        (Items.FirstOrDefault(item => !item.IsGroup && item.Index == Selected) ?? Items.FirstOrDefault(IsPlace) ?? (Control)this)
            .Focus(NavigationMethod.Directional);

    private (string Text, bool IsNews) Summary(FileTree tree, int folder)
    {
        var name = folder == FileTree.Root ? tree.RootPath : tree.Name(folder);
        var isUnfiltered = Filter == EntryFilter.Everything;
        if (Items.Count == 0)
        {
            return (isUnfiltered ? IsPartial ? $"The content of {name} is unknown" : $"{name} is empty"
                : $"Nothing {(IsPartial ? "that was read " : "")}in {name} matches the filter", true);
        }

        var size = Texts.Size(Items.Sum(item => item.Size), IsPartial);
        var text = isUnfiltered ? $"{name} holds {size} in {Texts.Files(tree.FileCount(folder))}" : $"{size} in {name} match the filter";
        return Items.FirstOrDefault(item => !CanSee(item)) is { } tiny
            ? ($"{text}. Too small to draw: {tiny.Label}, {tiny.SizeText}", true)
            : (text, !isUnfiltered);
    }

    private void Point(ChartItem? item)
    {
        if (item == _pointed)
            return;
        _pointed = item;
        Tell();
    }

    private void Tell()
    {
        var size = !_isStale && Selected is { } selected ? _shown?.SizeOf(Folder, selected) : null;
        Marked = size is null ? null : Selected;
        var item = _pointed ?? Items.FirstOrDefault(IsMarked) ?? Items.FirstOrDefault(IsPlace);
        _details.Text = item is null || _isStale ? ShowsTotal && !_isNews ? "" : _summary
            : item == _pointed || item != GroupWith(Marked) ? item.Description
            : $"Marked: {Tree!.Name(Marked!.Value)}, {ChartItem.TextOf(size!.Value, IsIncomplete?.Invoke(Marked.Value) ?? true)}, in the group \"{item.Label}\"";
        MarksChanged();
    }

    /// <summary>The group with an entry that has no tile of its own.</summary>
    private ChartItem? GroupWith(int? entry) =>
        entry is { } index && Items.All(item => item.IsGroup || item.Index != index) ? Items.FirstOrDefault(item => item.IsGroup) : null;

    private sealed class Peer(EntryChart owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;

        protected override string GetClassNameCore() => nameof(EntryChart);
    }
}

/// <summary>One entry in a chart, or all small ones of a folder together.</summary>
public abstract class ChartItem : Decorator
{
    private readonly EntryChart _chart;
    // the chart may already have another one
    private readonly FileTree _tree;
    private readonly bool _isUnfiltered;
    private readonly string _whole;
    private (bool IsMarked, bool IsPlace, bool IsFocused, bool IsPointed) _drawn;

    protected ChartItem(
        EntryChart chart, FileTree tree, int index, long size, bool isIncomplete, int grouped, double share, FileCategory? category, string label)
    {
        (_tree, _isUnfiltered, _whole) = (tree, chart.Filter == EntryFilter.Everything, chart.IsPartial ? "what was read" : "this folder");
        (_chart, Index, Size, IsIncomplete, IsGroup, Share, Category, Label) =
            (chart, index, size, isIncomplete, grouped > 0, share, category, label);
        Focusable = true;
        // one stop for the whole chart, and the arrow keys inside it
        IsTabStop = false;
        FocusAdorner = null;
    }

    /// <summary>The entry, or for a group the folder around it.</summary>
    public int Index { get; }

    public long Size { get; }

    /// <summary>The size is only the least it can be.</summary>
    public bool IsIncomplete { get; }

    public string SizeText => TextOf(Size, IsIncomplete);

    /// <summary>Empty where nothing is known.</summary>
    public string ShareText => IsIncomplete && Size == 0 ? "" : Texts.Percent(Share);

    public bool IsGroup { get; }

    /// <summary>Part of the folder that is shown, from 0 to 1.</summary>
    public double Share { get; }

    public FileCategory? Category { get; }

    /// <summary>The name, or how many entries a group has.</summary>
    public string Label { get; }

    /// <summary>Everything the picture shows about the entry, in words.</summary>
    public string Description
    {
        get
        {
            var share = ShareText == "" ? "" : $", {ShareText} of {_whole}";
            if (!IsGroup && !_tree.IsFolder(Index))
                return $"{Label}, {TreeQueries.CategoryOf(Label)}, {SizeText}{share}";
            // an open folder shows its colours itself, so it has no single one
            var mostly = Category is { } category ? $", {EntryChart.Mostly(category)}" : "";
            if (IsGroup)
                return $"{Label}{mostly}, {SizeText}{share}";
            var files = _isUnfiltered ? $" in {Texts.Files(_tree.FileCount(Index))}" : "";
            return $"{Label}, folder{mostly}, {SizeText}{files}{share}";
        }
    }

    /// <summary>What a group is called. Its entries are not always small, only smaller than the ones beside it.</summary>
    protected static string Others(int count) => count == 1 ? "1 other item" : $"{Texts.Number(count)} other items";

    internal static string TextOf(long size, bool isIncomplete) => isIncomplete && size == 0 ? "unknown size" : Texts.Size(size, isIncomplete);

    internal bool IsMarked => _chart.IsMarked(this);

    internal bool IsPlace => _chart.IsPlace(this);

    internal bool IsPointed => _chart.IsPointed(this);

    /// <summary>Draws only what changed, because there can be thousands of entries.</summary>
    internal void UpdateMark()
    {
        var now = (IsMarked, IsPlace, IsFocused, IsPointed);
        if (_drawn == now)
            return;
        _drawn = now;
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ChartItem owner) : ControlAutomationPeer(owner), IInvokeProvider
    {
        public void Invoke() => owner._chart.Activate(owner);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

        protected override string GetClassNameCore() => nameof(ChartItem);

        protected override string GetNameCore() => owner.Description;

        // the name already says everything
        protected override IReadOnlyList<AutomationPeer> GetChildrenCore() => [];
    }
}
