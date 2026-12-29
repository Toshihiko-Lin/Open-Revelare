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
    private static readonly string[] Labels = ["A1", "A6", "D6", "D1"];
    private IPointer? _pointer;
    private (double X, double Y)[]? _beforeDrag;
    private Point _panStart;
    private Vector _pan, _beforePan;
    public int SelectedCorner { get; private set; }
    public double Zoom { get; private set; } = 1;

    public ColorCheckerCornerCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        SizeChanged += (_, _) => PanTo(_pan);
    }
    private (double X, double Y)[] _corners = DefaultCorners();
    public (double X, double Y)[] Corners => [.. _corners];
    public event Action? Changed;
    private static (double, double)[] DefaultCorners() => [(.05, .05), (.95, .05), (.95, .95), (.05, .95)];

    public void SetImage(Bitmap? image)
    {
        _thumbnail?.Dispose();
        _thumbnail = image;
        EndGesture(cancel: true);
        SelectedCorner = 0;
        ResetView();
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

    private double FitScale => _thumbnail == null ? 0 : Math.Max(0,
        Math.Min((Bounds.Width - 36) / _thumbnail.Size.Width, (Bounds.Height - 36) / _thumbnail.Size.Height));

    private Rect ImageRect => _thumbnail == null ? default :
        new Rect(Bounds.Size).CenterRect(new Rect(_thumbnail.Size * (FitScale * Zoom))).Translate(_pan);

    public void ResetView() => SetZoom(1);

    public void SetZoom(double zoom)
    {
        if (!double.IsFinite(zoom)) return;
        double previous = Zoom;
        Zoom = Math.Clamp(zoom, 1, 16);
        PanTo(_pan * (Zoom / previous));
    }

    public void SetPixelZoom(double factor)
    {
        if (_thumbnail != null && FitScale > 0)
            SetZoom(factor * _thumbnail.PixelSize.Width / _thumbnail.Size.Width / FitScale);
    }

    private void PanTo(Vector offset)
    {
        var r = ImageRect;
        double x = Math.Max(0, (r.Width - Bounds.Width + 36) / 2);
        double y = Math.Max(0, (r.Height - Bounds.Height + 36) / 2);
        _pan = new Vector(Math.Clamp(offset.X, -x, x), Math.Clamp(offset.Y, -y, y));
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (!HasImage) return;
        var anchor = (Vector)(e.GetPosition(this) - new Rect(Bounds.Size).Center);
        double old = Zoom;
        var pan = _pan;
        SetZoom(old * Math.Pow(1.25, e.Delta.Y));
        PanTo(anchor + (pan - anchor) * (Zoom / old));
        e.Handled = true;
    }

    private Point Screen((double X, double Y) p)
    {
        var r = ImageRect;
        return new Point(r.X + p.X * r.Width, r.Y + p.Y * r.Height);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_thumbnail == null || FitScale <= 0) return;
        context.DrawImage(_thumbnail, ImageRect);
        var project = ColorChecker24.Projection(_corners);
        Point At(double u, double v) => Screen(project(u, v));
        var halo = new Pen(new SolidColorBrush(Color.FromArgb(225, 0, 0, 0)), 3.5);
        void Line(Pen pen, Point from, Point to)
        {
            context.DrawLine(halo, from, to);
            context.DrawLine(pen, from, to);
        }
        var grid = new Pen(Brushes.White, 1.5);
        var sample = new Pen(Brushes.Cyan, 1.5);
        for (int u = 0; u <= 6; u++) Line(grid, At(u, 0), At(u, 4));
        for (int v = 0; v <= 4; v++) Line(grid, At(0, v), At(6, v));
        for (int v = 0; v < 4; v++)
            for (int u = 0; u < 6; u++)
            {
                var a = At(u + .3, v + .3); var b = At(u + .7, v + .3);
                var c = At(u + .7, v + .7); var d = At(u + .3, v + .7);
                Line(sample, a, b); Line(sample, b, c);
                Line(sample, c, d); Line(sample, d, a);
            }
        static FormattedText Caption(string value, IBrush brush) => new(value, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 11, brush);
        void Legend(int row, string caption, bool ramp)
        {
            var center = At(3, row);
            var edge = At(6, row) - At(0, row);
            double angle = Math.Atan2(edge.Y, edge.X);
            using var transform = context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y)
                * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(center.X, center.Y));
            var text = Caption(caption, Brushes.White);
            double x = center.X - (text.Width + (ramp ? 48 : 0)) / 2;
            context.FillRectangle(Brushes.Black, new Rect(x - 4, center.Y - 9, text.Width + (ramp ? 56 : 8), 18));
            context.DrawText(text, new Point(x, center.Y - text.Height / 2));
            if (!ramp) return;
            for (int i = 0; i < 6; i++)
            {
                byte level = (byte)(245 - 40 * i);
                context.FillRectangle(new SolidColorBrush(Color.FromRgb(level, level, level)),
                    new Rect(x + text.Width + 5 + i * 7, center.Y - 4, 7, 8));
            }
        }
        Legend(0, "A1 → A6", false);
        Legend(4, "D1–D6", true);
        for (int i = 0; i < 4; i++)
        {
            var center = Screen(_corners[i]);
            if (i == SelectedCorner)
            {
                context.DrawEllipse(null, new Pen(Brushes.Black, 4), center, 16, 16);
                context.DrawEllipse(null, new Pen(Brushes.White, 2), center, 16, 16);
            }
            context.DrawEllipse(i == 0 ? Brushes.Gold : Brushes.Cyan, new Pen(Brushes.Black, 2), center, 12, 12);
            var text = Caption(Labels[i], Brushes.Black);
            context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
        }
    }

    private void MoveCorner(double x, double y)
    {
        var next = Corners;
        next[SelectedCorner] = (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
        if (next[SelectedCorner] == _corners[SelectedCorner]) return;
        try { ColorChecker24.Projection(next); }
        catch (ArgumentException) { return; }
        _corners = next;
        InvalidateVisual();
        if (_beforeDrag == null) Changed?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!HasImage) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        double step = shift ? .015 : .002;
        var (x, y) = _corners[SelectedCorner];
        if (_pointer != null && e.Key != Key.Escape) return;
        switch (e.Key)
        {
            case Key.Tab:
                // At the ends let normal tab navigation leave the editor.
                int target = SelectedCorner + (shift ? -1 : 1);
                if (target is < 0 or > 3) return;
                SelectedCorner = target;
                break;
            case >= Key.D1 and <= Key.D4: SelectedCorner = e.Key - Key.D1; break;
            case Key.Left: MoveCorner(x - step, y); break;
            case Key.Right: MoveCorner(x + step, y); break;
            case Key.Up: MoveCorner(x, y - step); break;
            case Key.Down: MoveCorner(x, y + step); break;
            case Key.R: Rotate(); break;
            case Key.Escape when _pointer != null: EndGesture(cancel: true); break;
            default: return;
        }
        if (Zoom > 1 && e.Key != Key.Escape)
        {
            var point = Screen(_corners[SelectedCorner]);
            if (!new Rect(Bounds.Size).Deflate(18).Contains(point))
                PanTo(_pan + (Vector)(new Rect(Bounds.Size).Center - point));
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private void Place(Point point)
    {
        var r = ImageRect;
        if (r.Width > 0 && r.Height > 0) MoveCorner((point.X - r.X) / r.Width, (point.Y - r.Y) / r.Height);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!HasImage || _pointer != null) return;
        var point = e.GetPosition(this);
        var buttons = e.GetCurrentPoint(this).Properties;
        Focus();
        if (Zoom > 1 && (buttons.IsMiddleButtonPressed || buttons.IsRightButtonPressed))
        {
            _panStart = point;
            _beforePan = _pan;
        }
        else if (buttons.IsLeftButtonPressed)
        {
            double Distance(int i) => ((Vector)(Screen(_corners[i]) - point)).Length;
            int nearest = Enumerable.Range(0, 4).MinBy(Distance);
            if (Distance(nearest) > 20)
            {
                if (ImageRect.Contains(point)) Place(point);
                e.Handled = true;
                return;
            }
            SelectedCorner = nearest;
            _beforeDrag = Corners;
            InvalidateVisual();
        }
        else return;
        _pointer = e.Pointer;
        _pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        var point = e.GetPosition(this);
        if (_beforeDrag != null) Place(point);
        else PanTo(_beforePan + (Vector)(point - _panStart));
        e.Handled = true;
    }

    private void EndGesture(bool cancel)
    {
        if (_pointer is not { } pointer) return;
        _pointer = null;
        var original = _beforeDrag;
        _beforeDrag = null;
        if (pointer.Captured == this) pointer.Capture(null);
        if (original == null)
        {
            if (cancel) PanTo(_beforePan);
        }
        else if (cancel) _corners = original;
        else if (!original.SequenceEqual(_corners)) Changed?.Invoke();
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        EndGesture(cancel: false);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => EndGesture(cancel: true);
}
