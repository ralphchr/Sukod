using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Sukod.UI.Controls;

/// <summary>A line icon in the text colour, drawn from a 24 by 24 path.</summary>
public class Icon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

    public static readonly StyledProperty<string?> ColourProperty = AvaloniaProperty.Register<Icon, string?>(nameof(Colour));

    /// <summary>Finds an icon by its resource name.</summary>
    public static readonly IValueConverter FromKey = new FuncValueConverter<string?, Geometry?>(key =>
        key is not null && Application.Current!.TryGetResource(key, null, out var icon) ? icon as Geometry : null);

    private const double Grid = 24;
    private const double Line = 1.6;

    private IDisposable? _colour;

    static Icon()
    {
        AffectsRender<Icon>(DataProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<Icon>(20);
        HeightProperty.OverrideDefaultValue<Icon>(20);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>Name of a theme colour, for an icon that stands for something with a colour of its own.</summary>
    public string? Colour
    {
        get => GetValue(ColourProperty);
        set => SetValue(ColourProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ColourProperty)
            return;
        _colour?.Dispose();
        _colour = Colour is { } key ? Bind(ForegroundProperty, new DynamicResourceExtension(key)) : null;
    }

    public override void Render(DrawingContext context)
    {
        if (Data is null)
            return;
        var scale = Bounds.Width / Grid;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(null, new Pen(Foreground, Line / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Data);
    }
}
