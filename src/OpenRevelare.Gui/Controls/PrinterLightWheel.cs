using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OpenRevelare.Gui.Controls;

public abstract class PrinterLightControl : Control
{
    private IPointer? _pointer;
    private Point _origin;
    public event Action? InteractionStarted;
    public event Action? InteractionEnded;
    protected PrinterLightControl() => Focusable = true;

    static PrinterLightControl() => AffectsRender<PrinterLightControl>(IsFocusedProperty);

    protected abstract void Grab();
    protected abstract bool Nudge(Key key, bool fine);
    protected abstract void Drag(Vector delta, bool fine);
    protected abstract void Reset();
    protected void Commit(Action action)
    {
        InteractionStarted?.Invoke();
        action();
        InteractionEnded?.Invoke();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _pointer != null || (e.KeyModifiers & ~KeyModifiers.Shift) != 0) return;
        if (e.Key is Key.Home or Key.D0 or Key.NumPad0 or Key.Delete)
        {
            Commit(Reset);
            e.Handled = true;
        }
        else e.Handled = Nudge(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    protected void DrawFocusRing(DrawingContext context)
    {
        if (!IsFocused || Bounds.Width < 3 || Bounds.Height < 3) return;
        var brush = this.TryFindResource("FocusRingBrush", ActualThemeVariant, out var value) && value is IBrush ink
            ? ink : Brushes.Gold;
        context.DrawRectangle(null, new Pen(brush, 2), new Rect(Bounds.Size).Deflate(1), 3, 3);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        Focus();
        if (e.ClickCount == 2) { Commit(Reset); return; }
        Grab();
        _origin = e.GetPosition(this);
        _pointer = e.Pointer;
        _pointer.Capture(this);
        InteractionStarted?.Invoke();
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_pointer == e.Pointer) Drag(e.GetPosition(this) - _origin, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_pointer == e.Pointer && e.InitialPressMouseButton == MouseButton.Left) e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer != e.Pointer) return;
        _pointer = null;
        InteractionEnded?.Invoke();
    }
}

public sealed class PrinterLightWheel : PrinterLightControl
{
    private static readonly ConicGradientBrush Hue = new()
    {
        Angle = 90,
        GradientStops = new GradientStops
        {
            new(Color.Parse("#e96760"), 0), new(Color.Parse("#da78d6"), 1d/6),
            new(Color.Parse("#7092ed"), 2d/6), new(Color.Parse("#56bccf"), .5),
            new(Color.Parse("#72cd86"), 4d/6), new(Color.Parse("#e3c06b"), 5d/6),
            new(Color.Parse("#e96760"), 1)
        }
    };
    private static readonly RadialGradientBrush Shade = new()
    {
        GradientStops = new GradientStops { new(Color.Parse("#252525"), 0), new(Color.Parse("#bb171717"), 1) }
    };
    private (double R, double G, double B) _start, _lights;
    private double Radius => Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) / 2 - 4);
    public event Action<double, double, double>? PrinterLightsChanging;
    public void SetLights(double r, double g, double b)
    {
        _lights = (r, g, b);
        AutomationProperties.SetHelpText(this, $"R {r:0.0} · G {g:0.0} · B {b:0.0}");
        InvalidateVisual();
    }
    protected override void Grab() => _start = _lights;
    protected override void Reset() => PrinterLightsChanging?.Invoke(0, 0, 0);
    protected override void Drag(Vector delta, bool fine) =>
        Move(_start, delta.X / Radius, -delta.Y / Radius, fine);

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
        double step = fine ? .1 / 3 : .5 / 12;
        Commit(() => Move(_lights, direction.X * step, direction.Y * step, fine));
        return true;
    }

    private void Move((double R, double G, double B) from, double x, double y, bool fine)
    {
        var (r, g, b) = PrinterLightWheelMath.Drag(from.R, from.G, from.B, x, y, fine);
        PrinterLightsChanging?.Invoke(r, g, b);
    }
    public override void Render(DrawingContext c)
    {
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Radius;
        c.DrawEllipse(Hue, null, center, radius, radius);
        radius = Math.Max(1, radius - 5);
        c.DrawEllipse(Shade, null, center, radius, radius);
        var pen = new Pen(Brush.Parse("#44ffffff"), .8);
        for (int i = 1; i <= 3; i++) c.DrawEllipse(null, pen, center, radius*i/3, radius*i/3);
        c.DrawLine(pen, center - new Vector(radius, 0), center + new Vector(radius, 0));
        c.DrawLine(pen, center - new Vector(0, radius), center + new Vector(0, radius));
        var (x, y) = PrinterLightWheelMath.Project(_lights.R, _lights.G, _lights.B);
        c.DrawEllipse(Brushes.Black, new Pen(Brushes.White, 2), center + new Vector(x, y) * radius, 4, 4);
        DrawFocusRing(c);
    }
}
