using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenRevelare.Core;

namespace OpenRevelare.Gui.Views;

internal sealed class ColorCheckerCornerCanvas : Control
{
    private Bitmap? _thumbnail;
    public bool HasImage => _thumbnail != null;
    private int _drag = -1;
    private (double X, double Y)[] _corners = DefaultCorners();
    public (double X, double Y)[] Corners => [.. _corners];
    public event Action? Changed;
    private static (double, double)[] DefaultCorners() => [(.05, .05), (.95, .05), (.95, .95), (.05, .95)];

    public void SetImage(Bitmap? image)
    {
        _thumbnail?.Dispose();
        _thumbnail = image;
        IsVisible = image != null;
        _drag = -1;
        _corners = DefaultCorners();
        InvalidateVisual();
        if (HasImage) Changed?.Invoke();
    }

    public void ResetCorners()
    {
        if (HasImage) SetCorners(DefaultCorners());
    }

    public void Rotate()
    {
        if (HasImage) SetCorners([_corners[3], _corners[0], _corners[1], _corners[2]]);
    }

    private void SetCorners((double X, double Y)[] next)
    {
        _corners = next;
        InvalidateVisual();
        Changed?.Invoke();
    }

    private Rect ImageRect
    {
        get
        {
            if (_thumbnail == null) return default;
            var size = _thumbnail.Size;
            double scale = Math.Max(0, Math.Min((Bounds.Width - 24) / size.Width, (Bounds.Height - 24) / size.Height));
            return new Rect(Bounds.Size).CenterRect(new Rect(size * scale));
        }
    }

    private Point Screen((double X, double Y) p)
    {
        var r = ImageRect;
        return new Point(r.X + p.X * r.Width, r.Y + p.Y * r.Height);
    }

    public override void Render(DrawingContext context)
    {
        if (_thumbnail == null) return;
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        context.DrawImage(_thumbnail, ImageRect);
        var project = ColorChecker24.Projection(_corners);
        Point At(double u, double v) => Screen(project(u, v));
        var grid = new Pen(Brushes.White, 1);
        var sample = new Pen(Brushes.Cyan, 1.5);
        for (int u = 0; u <= 6; u++) context.DrawLine(grid, At(u, 0), At(u, 4));
        for (int v = 0; v <= 4; v++) context.DrawLine(grid, At(0, v), At(6, v));
        for (int v = 0; v < 4; v++)
            for (int u = 0; u < 6; u++)
            {
                var a = At(u + .3, v + .3); var b = At(u + .7, v + .3);
                var c = At(u + .7, v + .7); var d = At(u + .3, v + .7);
                context.DrawLine(sample, a, b); context.DrawLine(sample, b, c);
                context.DrawLine(sample, c, d); context.DrawLine(sample, d, a);
            }
        string[] labels = ["TL", "TR", "BR", "BL"];
        for (int i = 0; i < 4; i++)
        {
            var center = Screen(_corners[i]);
            context.DrawEllipse(i == 0 ? Brushes.Gold : Brushes.Cyan, new Pen(Brushes.Black), center, 12, 12);
            var text = new FormattedText(labels[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Typeface.Default, 11, Brushes.Black);
            context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var point = e.GetPosition(this);
        _drag = Array.FindIndex(_corners, p => ((Vector)(Screen(p) - point)).Length <= 20);
        if (_drag < 0) return;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_drag < 0) return;
        var r = ImageRect;
        var p = e.GetPosition(this);
        var next = Corners;
        next[_drag] = (Math.Clamp((p.X - r.X) / r.Width, 0, 1), Math.Clamp((p.Y - r.Y) / r.Height, 0, 1));
        try { ColorChecker24.Projection(next); }
        catch (ArgumentException) { return; }
        SetCorners(next);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => _drag = -1;
}
