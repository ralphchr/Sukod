using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Sukod.Core;

namespace Sukod.UI.Controls;

/// <summary>A size with a large light number and a smaller, fainter unit.</summary>
public class SizeText : TextBlock
{
    public static readonly StyledProperty<long> BytesProperty = AvaloniaProperty.Register<SizeText, long>(nameof(Bytes));

    public static readonly StyledProperty<IBrush?> UnitBrushProperty = AvaloniaProperty.Register<SizeText, IBrush?>(nameof(UnitBrush));

    private const double UnitScale = 0.5;

    private readonly Run _number = new();
    private readonly Run _unit = new();

    public SizeText()
    {
        Inlines = [_number, _unit];
        Update();
    }

    public long Bytes
    {
        get => GetValue(BytesProperty);
        set => SetValue(BytesProperty, value);
    }

    public IBrush? UnitBrush
    {
        get => GetValue(UnitBrushProperty);
        set => SetValue(UnitBrushProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BytesProperty || change.Property == UnitBrushProperty || change.Property == FontSizeProperty)
            Update();
    }

    private void Update()
    {
        var (number, unit) = ByteSize.Split(Bytes);
        _number.Text = number;
        // a narrow no-break space keeps the unit on the same line
        _unit.Text = "\u202F" + unit;
        _unit.FontSize = FontSize * UnitScale;
        _unit.FontWeight = FontWeight.Regular;
        _unit.Foreground = UnitBrush;
    }
}
