using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace OpenRevelare.Gui.Controls;

// The gate and full-frame negative use the same normalized mask, including non-square legacy crops.
public sealed class NegativeCarrierWindow : Control
{
    private static readonly IBrush Shade = new SolidColorBrush(Color.Parse("#90000000"));
    private static readonly Pen Amber = new(new SolidColorBrush(Color.Parse("#E6AA57")), 1.4, new DashStyle([4, 3], 0));
    private static readonly Pen Guide = new(new SolidColorBrush(Color.Parse("#90FFFFFF")), 1);
    private Bitmap? _film;
    private Rect? _image;
    private Rect? _crop;
    private bool _guides;
    private double? _angle;

    internal void Update(Bitmap? film, Rect? image, Rect? crop, bool guides = false, double? angle = null)
    {
        if ((_film, _image, _crop, _guides, _angle) == (film, image, crop, guides, angle)) return;
        (_film, _image, _crop, _guides, _angle) = (film, image, crop, guides, angle);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        Rect box;
        if (_image is { } image) box = image;
        else
        {
            context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
            if (_film == null || Bounds.Width <= 16 || Bounds.Height <= 4) return;
            double k = Math.Min((Bounds.Width - 16) / _film.Size.Width, (Bounds.Height - 4) / _film.Size.Height);
            box = new Rect(Bounds.Size).CenterRect(new Rect(_film.Size * k));
            context.DrawImage(_film, box);
            for (int y = 4; y < Bounds.Height - 3; y += 7)
            {
                context.FillRectangle(Brushes.Gray, new Rect(2, y, 3, 3));
                context.FillRectangle(Brushes.Gray, new Rect(Bounds.Width - 5, y, 3, 3));
            }
        }
        if (_guides)
        {
            int divisions = _angle == null ? 3 : 12;
            for (int i = 1; i < divisions; i++)
            {
                double x = box.X + box.Width * i / divisions, y = box.Y + box.Height * i / divisions;
                context.DrawLine(Guide, new(x, box.Top), new(x, box.Bottom));
                context.DrawLine(Guide, new(box.Left, y), new(box.Right, y));
            }
        }
        if (_angle is double angle)
        {
            var label = new FormattedText($"{angle:+0.0;-0.0;0.0}°", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Typeface.Default, 14, Brushes.White);
            var pill = new Rect(box.Center.X - 36, box.Top + 14, 72, 28);
            context.DrawRectangle(Brushes.Black, null, pill, 14, 14);
            context.DrawText(label, new Point(pill.Center.X - label.Width / 2, pill.Center.Y - label.Height / 2));
        }
        if (_crop is not { } r) return;
        var c = new Rect(box.X + r.X * box.Width, box.Y + r.Y * box.Height, r.Width * box.Width, r.Height * box.Height).Intersect(box);
        context.FillRectangle(Shade, new Rect(box.X, box.Y, box.Width, c.Top - box.Top));
        context.FillRectangle(Shade, new Rect(box.X, c.Bottom, box.Width, box.Bottom - c.Bottom));
        context.FillRectangle(Shade, new Rect(box.X, c.Y, c.Left - box.Left, c.Height));
        context.FillRectangle(Shade, new Rect(c.Right, c.Y, box.Right - c.Right, c.Height));
        context.DrawRectangle(null, Amber, c);
    }
}

public sealed class EaselBladesOverlay : Decorator
{
    internal const double Blade = 16;
    internal int RulerRenderCount { get; private set; }
    private readonly Pen _edge = new(Brushes.DimGray);
    private readonly Pen _tick = new(Brushes.DarkGray);
    private static readonly IBrush Metal = new SolidColorBrush(Color.FromRgb(26, 26, 26));

    // Avalonia invalidates the translated visual's own draw list on every transform change.
    // Translate the decorator so the ruler's retained drawing survives a pan.
    public EaselBladesOverlay() => Child = new Ruler(this);

    private sealed class Ruler(EaselBladesOverlay owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            owner.RulerRenderCount++;
            owner.DrawBlades(context, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        }
    }

    internal void DrawBlades(DrawingContext context, double scale)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 2 * Blade || h < 2 * Blade) return;
        double pixel = 1 / scale;
        if (_edge.Thickness != pixel) _edge.Thickness = _tick.Thickness = pixel;
        for (int side = 0; side < 4; side++)
        {
            bool vertical = side >= 2, far = (side & 1) != 0;
            double length = vertical ? h : w;
            double start = far ? (vertical ? w : h) - Blade : 0;
            var blade = vertical ? new Rect(start, 0, Blade, length) : new Rect(0, start, length, Blade);
            // Inset the stroke, leaving the full metal backing right up to the paper.
            context.FillRectangle(Metal, blade);
            context.DrawRectangle(null, _edge, blade.Deflate(pixel / 2));
            double edge = start + (far ? 2 : Blade - 2);
            for (int i = 0; i * 5 < length - 2 * Blade; i++)
            {
                double p = (Math.Floor((Blade + i * 5) * scale) + .5) * pixel;
                double end = edge + (far ? 1 : -1) * (i % 10 == 0 ? 8 : i % 5 == 0 ? 5 : 3);
                context.DrawLine(_tick, vertical ? new(edge, p) : new(p, edge), vertical ? new(end, p) : new(p, end));
            }
        }
    }
}
