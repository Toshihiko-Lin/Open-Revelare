using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Views;

// Scene transforms this layer together with the image. All pen sizes are specified in screen DIPs.
internal sealed class SplitDialogOverlay : Control
{
    private static readonly IBrush Amber = Brush.Parse("#F3B96D");
    private static readonly IBrush Ink = Brush.Parse("#DB131313");
    private static readonly IBrush Wash = Brush.Parse("#12E7B477");
    private static readonly IBrush ActiveBadge = Brush.Parse("#EB684521");
    private readonly Dictionary<int, FormattedText> _badges = new();
    private StripPlan? _plan;
    private Rect _image;
    private double _margin, _zoom;
    private int _selected, _turns;

    public void Update(StripPlan plan, Rect image, double margin, int selected, int turns, double zoom)
    {
        _plan = plan;
        _image = image;
        _margin = margin;
        _selected = selected;
        _turns = turns;
        _zoom = zoom;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_plan is not { Skipped: false } plan) return;
        double dip = 1 / _zoom;
        Point At(double along, double cross) => plan.Vertical
            ? new(_image.X + cross * _image.Width, _image.Y + along * _image.Height)
            : new(_image.X + along * _image.Width, _image.Y + cross * _image.Height);
        var edge = new Pen(Brushes.LightGray, dip);
        var selected = new Pen(Amber, 2 * dip);
        var shadow = new Pen(Ink, 4 * dip);
        var dashed = new Pen(Brushes.LightGray, dip, new DashStyle([4, 3], 0));
        double low = plan.CrossLo, high = plan.CrossHi;
        for (int i = 0; i < plan.Edges.Count - 1; i++)
        {
            double a = plan.Edges[i], b = plan.Edges[i + 1];
            if (_margin > .0005)
            {
                double x = (b - a) * _margin, y = (high - low) * _margin;
                var pad = new Rect(At(Math.Max(0, a - x), Math.Max(0, low - y)),
                    At(Math.Min(1, b + x), Math.Min(1, high + y)));
                context.DrawRectangle(null, dashed, pad);
            }
            var cell = new Rect(At(a, low), At(b, high));
            bool active = i == _selected;
            context.DrawRectangle(null, shadow, cell);
            context.DrawRectangle(active ? Wash : null, active ? selected : edge, cell);
            int turn = plan.FrameQuarterTurns[i] & 3;
            bool side = (turn & 1) != 0;
            double inset = Math.Min(6 * dip, Math.Min(cell.Width, cell.Height) / 4);
            var top = turn switch
            {
                1 => new Point(cell.Left + inset, cell.Center.Y),
                2 => new Point(cell.Center.X, cell.Bottom - inset),
                3 => new Point(cell.Right - inset, cell.Center.Y),
                _ => new Point(cell.Center.X, cell.Top + inset),
            };
            double length = Math.Min(42 * dip, (side ? cell.Height : cell.Width) * .55);
            double thick = (active ? 6 : 5) * dip;
            var size = side ? new Size(thick, length) : new Size(length, thick);
            context.DrawRectangle(active ? Amber : Brushes.LightGray, new Pen(Ink, dip),
                new Rect(top.X - size.Width / 2, top.Y - size.Height / 2, size.Width, size.Height), thick / 2, thick / 2);

            // Counter-rotate the label and undo zoom so glyphs stay upright and legible.
            using var badge = context.PushTransform(Matrix.CreateScale(dip, dip) *
                Matrix.CreateRotation(-_turns * Math.PI / 2) * Matrix.CreateTranslation(cell.Center.X, cell.Center.Y));
            if (!_badges.TryGetValue(i, out var text))
                _badges[i] = text = new FormattedText($"#{i + 1}", CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
            context.DrawRectangle(active ? ActiveBadge : Ink, null, new Rect(-17, -10, 34, 20), 10, 10);
            context.DrawText(text, new Point(-text.Width / 2, -text.Height / 2));
        }

        var across = plan.Vertical ? new Vector(1, 0) : new Vector(0, 1);
        var along = new Vector(across.Y, across.X);
        for (int i = 1; i < plan.Edges.Count - 1; i++)
        {
            Point start = At(plan.Edges[i], low) - across * (4 * dip);
            Point end = At(plan.Edges[i], high) + across * (4 * dip);
            context.DrawLine(shadow, start, end);
            context.DrawLine(selected, start, end);
        }
        void Handle(Point center, Vector axis)
        {
            var half = axis * (11 * dip);
            context.DrawLine(new Pen(Ink, 5 * dip), center - half, center + half);
            context.DrawLine(new Pen(Amber, 3 * dip), center - half, center + half);
        }
        double middle = (plan.Edges[0] + plan.Edges[^1]) / 2;
        Handle(At(plan.Edges[0], (low + high) / 2), across);
        Handle(At(plan.Edges[^1], (low + high) / 2), across);
        Handle(At(middle, low), along);
        Handle(At(middle, high), along);
    }
}

// A second, clipped view of the same bitmap. It lives outside Scene's pan/zoom transform.
internal sealed class SplitLoupe : Control
{
    private const double Side = 128;
    private Bitmap? _image;
    private Rect _bounds;
    private Matrix _view;
    private double _tilt, _position;

    public SplitLoupe()
    {
        Width = Height = Side;
        IsVisible = IsHitTestVisible = false;
    }

    public void ShowAt(Point pointer, Size stage, Bitmap image, Rect bounds, Point sample,
        double zoom, int turns, double tilt, double position)
    {
        static double Offset(double p, double extent) => Math.Clamp(
            p + Side + 24 <= extent ? p + 24 : p - Side - 24, 0, Math.Max(0, extent - Side));
        Canvas.SetLeft(this, Offset(pointer.X, stage.Width));
        Canvas.SetTop(this, Offset(pointer.Y, stage.Height));
        _image = image;
        _bounds = bounds;
        _position = position;
        _tilt = tilt;
        _view = Matrix.CreateTranslation(-sample.X, -sample.Y) * Matrix.CreateScale(2.5 * zoom, 2.5 * zoom)
            * Matrix.CreateRotation(turns * Math.PI / 2) * Matrix.CreateTranslation(Side / 2, Side / 2);
        IsVisible = true;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_image is null) return;
        var box = new Rect(0, 0, Side, Side);
        using var clip = context.PushClip(new RoundedRect(box, 8));
        context.FillRectangle(Brushes.Black, box);
        var c = _bounds.Center;
        using (context.PushTransform(_view))
        using (context.PushClip(_bounds))
        using (context.PushTransform(Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateRotation(_tilt * Math.PI / 180)
            * Matrix.CreateTranslation(c.X, c.Y)))
            context.DrawImage(_image, _bounds);
        foreach (var pen in new[] { new Pen(Brushes.Black, 3), new Pen(Brushes.Orange, 1) })
        {
            context.DrawLine(pen, new Point(44, 64), new Point(84, 64));
            context.DrawLine(pen, new Point(64, 44), new Point(64, 84));
        }
        context.FillRectangle(Brushes.Black, new Rect(0, 106, Side, 22));
        var text = new FormattedText($"2.5×   {_position:P2}", CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
        context.DrawText(text, new Point((Side - text.Width) / 2, 108));
        context.DrawRectangle(null, new Pen(Brushes.LightGray), box.Deflate(.5), 8, 8);
    }
}
