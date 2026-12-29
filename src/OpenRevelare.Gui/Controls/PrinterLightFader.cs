using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Media;

namespace OpenRevelare.Gui.Controls;

public sealed class PrinterLightFader : PrinterLightControl
{
    public static readonly StyledProperty<IBrush> ChannelProperty =
        AvaloniaProperty.Register<PrinterLightFader, IBrush>(nameof(Channel), Brushes.Gray);
    public IBrush Channel { get => GetValue(ChannelProperty); set => SetValue(ChannelProperty, value); }
    public double HoverKeyStep { get; set; } = .5;
    private double _start, _value;
    private double Travel => Math.Max(1, Bounds.Height - 12);
    public event Action<double>? Changing;
    public void SetLight(double value)
    {
        _value = value;
        AutomationProperties.SetHelpText(this, value.ToString("0.0"));
        InvalidateVisual();
    }
    static PrinterLightFader() => AffectsRender<PrinterLightFader>(ChannelProperty);
    protected override void Grab() => _start = _value;
    protected override void Reset() => Changing?.Invoke(0);
    protected override void Drag(Vector delta, bool fine) =>
        Changing?.Invoke(Math.Clamp(_start - delta.Y * (fine ? 12 : 48) / Travel, -24, 24));
    protected override bool Nudge(Key key, bool fine)
    {
        if (key is not (Key.Up or Key.Down)) return false;
        Step(key == Key.Up ? 1 : -1, fine);
        return true;
    }

    private void Step(double direction, bool fine)
    {
        double step = fine ? .1 : HoverKeyStep;
        Commit(() => Changing?.Invoke(Math.Clamp(_value + direction * step, -24, 24)));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        Step(Math.Sign(e.Delta.Y), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Handled = true;
    }
    public override void Render(DrawingContext c)
    {
        double x = Bounds.Width / 2, mid = Bounds.Height / 2;
        double y = mid - Math.Clamp(_value, -24, 24) * Travel / 48;
        c.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        for (int i = -6; i <= 6; i++)
        {
            double tick = mid + i * Travel / 12, w = i == 0 ? 17 : i % 3 == 0 ? 13 : 9;
            c.DrawLine(new Pen(i == 0 ? Channel : Brushes.Gray), new(x-w, tick), new(x+w, tick));
        }
        c.FillRectangle(Brushes.Black, new Rect(x-4, 4, 8, Travel+4), 3);
        c.FillRectangle(Channel, new Rect(x-2, Math.Min(mid,y), 4, Math.Abs(mid-y)));
        c.DrawRectangle(Brushes.Silver, new Pen(Brushes.Black), new Rect(x-12,y-5,24,10), 2, 2);
        c.DrawLine(new Pen(Brushes.White), new(x-10,y-3), new(x+10,y-3));
        c.DrawLine(new Pen(Brushes.Black), new(x-11,y), new(x+11,y));
        DrawFocusRing(c);
    }
}
