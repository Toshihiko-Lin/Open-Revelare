using Avalonia;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Media;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Controls;

public sealed class ColorBalanceWheel : PrinterLightControl
{
    // Avalonia measures clockwise from 12 o'clock. Start at positive warmth.
    private static readonly ConicGradientBrush Hue = new()
    {
        Angle = 90,
        GradientStops = new GradientStops
        {
            new(Color.Parse("#e3c06b"), 0), new(Color.Parse("#8fd175"), .125),
            new(Color.Parse("#5ec98c"), .25), new(Color.Parse("#56bccf"), .375),
            new(Color.Parse("#6a93ec"), .5), new(Color.Parse("#a57ce8"), .625),
            new(Color.Parse("#da74cf"), .75), new(Color.Parse("#e96760"), .875),
            new(Color.Parse("#e3c06b"), 1),
        },
    };
    private static readonly RadialGradientBrush Shade = new()
    {
        GradientStops = new GradientStops { new(Color.Parse("#292929"), 0), new(Color.Parse("#171717"), 1) },
    };
    private static readonly Pen Guide = new(Brush.Parse("#38ffffff"), .8);
    private static readonly Pen ActiveGuide = new(Brush.Parse("#55ffffff"), 1);
    private static readonly Pen Puck = new(Brushes.White, 1.5);

    private (double Warmth, double Tint) _start, _balance;
    private double Radius => Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) / 2 - 4);
    private double InnerRadius => Math.Max(1, Radius - Math.Clamp(Radius * .11, 3, 6));

    public event Action<double, double>? BalanceChanging;

    public void SetBalance(double warmth, double tint)
    {
        if (!double.IsFinite(warmth) || !double.IsFinite(tint)) return;
        _balance = ColorBalanceWheelMath.Clamp(warmth, tint);
        AutomationProperties.SetHelpText(this, ColorBalanceWheelMath.Readout(_balance.Warmth, _balance.Tint));
        InvalidateVisual();
    }

    protected override void Grab() => _start = _balance;
    protected override void Reset() => BalanceChanging?.Invoke(0, 0);

    protected override void Drag(Vector delta, bool fine)
    {
        double scale = (fine ? .25 : 1) / InnerRadius;
        Move(_start.Warmth + delta.X * scale, _start.Tint - delta.Y * scale);
    }

    protected override bool Nudge(Key key, bool fine)
    {
        Vector direction = key switch
        {
            Key.Left => new(-1, 0),
            Key.Right => new(1, 0),
            Key.Up => new(0, 1),
            Key.Down => new(0, -1),
            _ => default,
        };
        if (direction == default) return false;
        double step = fine ? .01 : .05;
        Commit(() => Move(_balance.Warmth + direction.X * step, _balance.Tint + direction.Y * step));
        return true;
    }

    private void Move(double warmth, double tint)
    {
        var (w, t) = ColorBalanceWheelMath.Clamp(warmth, tint);
        BalanceChanging?.Invoke(w, t);
    }

    public override void Render(DrawingContext context)
    {
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double radius = Radius, inner = InnerRadius;
        context.DrawEllipse(Hue, null, center, radius, radius);
        context.DrawEllipse(Shade, null, center, inner, inner);
        for (int i = 1; i <= 3; i++)
            context.DrawEllipse(null, Guide, center, inner * i / 3, inner * i / 3);
        if (_balance != default) context.DrawEllipse(null, ActiveGuide, center, inner, inner);
        context.DrawLine(Guide, center - new Vector(inner, 0), center + new Vector(inner, 0));
        context.DrawLine(Guide, center - new Vector(0, inner), center + new Vector(0, inner));
        var position = center + new Vector(_balance.Warmth, -_balance.Tint) * inner;
        context.DrawEllipse(Brushes.Black, Puck, position, 3.25, 3.25);
        DrawFocusRing(context);
    }
}
