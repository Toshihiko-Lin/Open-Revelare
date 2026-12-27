using Avalonia;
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
    protected abstract void Grab();
    protected abstract void Drag(Vector delta, bool fine);
    protected abstract void Reset();
    protected void Commit(Action action)
    {
        InteractionStarted?.Invoke();
        action();
        InteractionEnded?.Invoke();
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (_pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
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
        InvalidateVisual();
    }
    protected override void Grab() => _start = _lights;
    protected override void Reset() => PrinterLightsChanging?.Invoke(0, 0, 0);
    protected override void Drag(Vector delta, bool fine)
    {
        var (r, g, b) = PrinterLightWheelMath.Drag(_start.R, _start.G, _start.B, delta.X / Radius, -delta.Y / Radius, fine);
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
    }
}
