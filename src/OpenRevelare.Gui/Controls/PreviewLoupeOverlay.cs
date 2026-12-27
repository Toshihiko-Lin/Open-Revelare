using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Controls;

public sealed class PreviewLoupeOverlay : Control
{
    public Bitmap? Source { get; set; }
    public Bitmap? Patch { get; set; }
    public ColorSpaceDef ImageColorSpace => Source is { } image ? ColorManagedImage.SpaceOf(image) : ColorSpaces.Srgb;
    public Rect ImageBoundsInViewport { get; set; }
    public Rect PatchBoundsInViewport { get; set; }
    public Point PointerPosition { get; set; }
    public bool IsDarkroomMode { get; set; }
    public bool IsLightTheme { get; set; }
    private double _size = 224, _magnification = 2.6;
    public double ApertureSize
    {
        get => _size;
        set { _size = Math.Clamp(value, 150, 360); InvalidateVisual(); }
    }
    public double Magnification
    {
        get => _magnification;
        set { _magnification = Math.Clamp(value, 1.8, 6); InvalidateVisual(); }
    }

    internal Rect Aperture
    {
        get
        {
            double side = Math.Min(ApertureSize, Math.Min(Bounds.Width, Bounds.Height) - 8);
            if (side < 20) return default;
            return new Rect(Math.Clamp(PointerPosition.X - side / 2, 4, Bounds.Width - side - 4),
                Math.Clamp(PointerPosition.Y - side / 2, 4, Bounds.Height - side - 4), side, side);
        }
    }

    private static readonly IBrush Matte = Brush.Parse("#111111");
    private static readonly Pen Reticle = new(Brush.Parse("#CDFFFFFF"));
    private static readonly Pen Bezel = new(new LinearGradientBrush
    {
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Color.Parse("#888888"), 0), new(Color.Parse("#222222"), .45),
            new(Color.Parse("#555555"), .7), new(Color.Parse("#181818"), 1) }
    }, 8);

    public override void Render(DrawingContext context)
    {
        var frame = Aperture;
        if (Source is not { } source || frame.Width == 0) return;
        var center = frame.Center;
        double radius = frame.Width / 2;
        using var clip = context.PushClip(new RoundedRect(frame, IsDarkroomMode ? radius : 8));
        context.FillRectangle(Matte, frame);
        DrawRegion(source, ImageBoundsInViewport, ImageColorSpace);
        if (Patch is { } patch) DrawRegion(patch, PatchBoundsInViewport, ColorManagedImage.SpaceOf(patch));

        var rim = new Pen(IsLightTheme ? Brushes.LightGray : Brushes.DimGray);
        if (IsDarkroomMode)
        {
            context.DrawEllipse(null, Bezel, center, radius - 4, radius - 4);
            context.DrawEllipse(null, rim, center, radius - .5, radius - .5);
        }
        else context.DrawRectangle(null, rim, frame.Deflate(.5), 8, 8);
        double start = IsDarkroomMode ? radius - 18 : 2;
        foreach (Vector axis in new Vector[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) })
            context.DrawLine(Reticle, center + axis * start, center + axis * (start + 8));

        string prefix = IsDarkroomMode ? Loc.T("对焦镜") + " " : "";
        var badge = new FormattedText($"{prefix}{Magnification:F1}×", CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White);
        var origin = new Point(IsDarkroomMode ? center.X - badge.Width / 2 : frame.Right - badge.Width - 10,
            frame.Bottom - (IsDarkroomMode ? 36 : 21));
        context.DrawRectangle(Matte, null, new Rect(origin, new Size(badge.Width, badge.Height)).Inflate(3), 4, 4);
        context.DrawText(badge, origin);

        // Copy only the visible texels into the same tagged Skia operation used by the preview.
        void DrawRegion(Bitmap image, Rect bounds, ColorSpaceDef space)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            var topLeft = center + (bounds.TopLeft - PointerPosition) * Magnification;
            var size = image.PixelSize;
            double dx = bounds.Width * Magnification / size.Width, dy = bounds.Height * Magnification / size.Height;
            int x = Math.Max(0, (int)Math.Floor((frame.Left - topLeft.X) / dx));
            int y = Math.Max(0, (int)Math.Floor((frame.Top - topLeft.Y) / dy));
            int right = Math.Min(size.Width, (int)Math.Ceiling((frame.Right - topLeft.X) / dx));
            int bottom = Math.Min(size.Height, (int)Math.Ceiling((frame.Bottom - topLeft.Y) / dy));
            if (right <= x || bottom <= y) return;
            var dest = new Rect(topLeft.X + x * dx, topLeft.Y + y * dy, (right - x) * dx, (bottom - y) * dy);
            context.Custom(new ColorManagedImage.Op(dest, image, space, new PixelRect(x, y, right - x, bottom - y)));
        }
    }
}
