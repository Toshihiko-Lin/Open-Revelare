using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Core;
using OpenRevelare.Presentation;
using PixelSize = Avalonia.PixelSize;

using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Controls;

public sealed class VectorscopeData
{
    internal const int Radius = 128;
    internal const int Size = 2 * Radius + 1;
    internal const int ZoomFactor = 2;
    private const float ChromaRadius = 0.60f;
    private const int SampleBudget = 200_000;

    private readonly int[] _normal = new int[Size * Size];
    private readonly int[] _zoomed = new int[Size * Size];
    internal int SampleCount { get; private set; }
    internal ReadOnlySpan<int> Counts(bool zoomed) => zoomed ? _zoomed : _normal;

    public static VectorscopeData FromScene(PresentationScene scene)
    {
        var result = new VectorscopeData();
        var pixels = scene.LinearExtendedSrgbRgba.AsSpan();
        var transfer = Srgb.ForwardLut;
        if (scene.Size.PixelCount <= SampleBudget)
        {
            for (int i = 0; i < pixels.Length; i += 4) result.Accumulate(pixels, i, transfer);
            return result;
        }

        int width = scene.Size.Width, height = scene.Size.Height;
        int gridX = Math.Clamp((int)Math.Sqrt((double)SampleBudget * width / height), 1, Math.Min(width, SampleBudget));
        int gridY = Math.Min(height, SampleBudget / gridX);
        // Jitter within each cell so periodic image detail cannot synchronize with the sampling grid.
        for (int cy = 0; cy < gridY; cy++)
        {
            int y0 = (int)((long)cy * height / gridY);
            int cellHeight = (int)((long)(cy + 1) * height / gridY) - y0;
            int x0 = 0;
            for (int cx = 0; cx < gridX; cx++)
            {
                int x1 = (int)((long)(cx + 1) * width / gridX);
                ulong hash = HashCell((uint)(cy * gridX + cx));
                int x = x0 + (int)(unchecked((uint)hash) % (uint)(x1 - x0));
                int y = y0 + (int)((hash >> 32) % (uint)cellHeight);
                result.Accumulate(pixels, (y * width + x) * 4, transfer);
                x0 = x1;
            }
        }
        return result;
    }

    private static ulong HashCell(uint cell)
    {
        // SplitMix64 provides separate jitter for both axes from one cell index.
        unchecked
        {
            ulong hash = cell + 0x9E3779B97F4A7C15UL;
            hash = (hash ^ (hash >> 30)) * 0xBF58476D1CE4E5B9UL;
            hash = (hash ^ (hash >> 27)) * 0x94D049BB133111EBUL;
            return hash ^ (hash >> 31);
        }
    }

    private void Accumulate(ReadOnlySpan<Half> pixels, int i, float[] transfer)
    {
        float alpha = (float)pixels[i + 3];
        if (alpha <= 0f || !float.IsFinite(alpha)) return;
        float r = Encode((float)pixels[i] / alpha, transfer);
        float g = Encode((float)pixels[i + 1] / alpha, transfer);
        float b = Encode((float)pixels[i + 2] / alpha, transfer);
        Point chroma = PlotCoordinates(r, g, b);
        Plot(_normal, chroma, 1);
        Plot(_zoomed, chroma, ZoomFactor);
        SampleCount++;
    }

    private static float Encode(float value, float[] transfer)
    {
        if (float.IsNaN(value) || value <= 0f) return transfer[0];
        if (value >= 1f) return transfer[^1];
        return transfer[(int)(value * (transfer.Length - 1) + 0.5f)];
    }

    // Rec.709 luma coefficients on the sRGB-encoded preview. Cr increases upward.
    internal static Point PlotCoordinates(float r, float g, float b)
    {
        float y = g + 0.2126f * (r - g) + 0.0722f * (b - g);
        return new Point((b - y) / (1.8556f * ChromaRadius), (y - r) / (1.5748f * ChromaRadius));
    }

    private static void Plot(int[] counts, Point chroma, int scale)
    {
        double x = scale * chroma.X, y = scale * chroma.Y;
        // Samples outside the magnified view disappear. Clamping them onto the rim would
        // create a false concentration of saturated color at the edge of the plot.
        if (x * x + y * y <= 1)
            counts[(Radius + (int)Math.Round(y * Radius)) * Size + Radius + (int)Math.Round(x * Radius)]++;
    }
}

/// <summary>Cb/Cr distribution with fixed color targets so 2× magnifies the trace against the same reference.</summary>
public sealed class VectorscopeView : Control
{
    public static readonly StyledProperty<VectorscopeData?> DataProperty =
        AvaloniaProperty.Register<VectorscopeView, VectorscopeData?>(nameof(Data));
    public static readonly StyledProperty<bool> IsZoomedProperty =
        AvaloniaProperty.Register<VectorscopeView, bool>(nameof(IsZoomed));

    public VectorscopeData? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public bool IsZoomed { get => GetValue(IsZoomedProperty); set => SetValue(IsZoomedProperty, value); }

    static VectorscopeView() => AffectsRender<VectorscopeView>(DataProperty, IsZoomedProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DataProperty && change.Property != IsZoomedProperty) return;
        int zoom = IsZoomed ? VectorscopeData.ZoomFactor : 1;
        AutomationProperties.SetHelpText(this, Data is { } data
            ? Loc.F($"Rec.709 矢量示波器，{zoom} 倍，{data.SampleCount} 个采样")
            : null);
    }

    private static readonly IBrush Face = new SolidColorBrush(Color.Parse("#1B1C1F"));
    private static readonly IBrush Label = new SolidColorBrush(Color.Parse("#ACADB3"));
    private static readonly Pen Rim = new(new SolidColorBrush(Color.Parse("#6C6D73")), 1);
    private static readonly Pen Guide = new(new SolidColorBrush(Color.Parse("#66676D")), 1);
    private static readonly Pen ChromaRing = new(new SolidColorBrush(Color.Parse("#3D3E44")), 1);
    private static readonly Pen Crosshair = new(new SolidColorBrush(Color.Parse("#5B5C65")), 1, DashStyle.Dash);
    private static readonly (string Text, Point Chroma)[] Targets =
    {
        ("R", VectorscopeData.PlotCoordinates(0.75f, 0, 0)),
        ("MG", VectorscopeData.PlotCoordinates(0.75f, 0, 0.75f)),
        ("B", VectorscopeData.PlotCoordinates(0, 0, 0.75f)),
        ("CY", VectorscopeData.PlotCoordinates(0, 0.75f, 0.75f)),
        ("G", VectorscopeData.PlotCoordinates(0, 0.75f, 0)),
        ("YL", VectorscopeData.PlotCoordinates(0.75f, 0.75f, 0)),
    };
    private const int RingSegments = 96;
    private static readonly Point[] Ring = Enumerable.Range(0, RingSegments)
        .Select(i => new Point(Math.Cos(Math.Tau * i / RingSegments), Math.Sin(Math.Tau * i / RingSegments)))
        .ToArray();
    private static readonly Pen[] RingColors = Ring.Select(p => new Pen(new SolidColorBrush(TraceColor(p.X, p.Y, 1)), 1.5)).ToArray();

    private WriteableBitmap? _trace;
    private VectorscopeData? _painted;
    private bool _paintedZoom;

    public override void Render(DrawingContext context)
    {
        bool compact = Math.Min(Bounds.Width, Bounds.Height) <= 100;
        double radius = Math.Min(Bounds.Width, Bounds.Height) / 2 - 5;
        if (radius < 8) return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        Point At(Point p, double scale = 1) => new(center.X + p.X * radius * scale, center.Y + p.Y * radius * scale);

        context.DrawEllipse(Face, Rim, center, radius + 3, radius + 3);
        int edgePercent = IsZoomed ? 100 / VectorscopeData.ZoomFactor : 100;
        int ringStep = compact ? edgePercent / 2 : 10;
        for (int percent = ringStep; percent < edgePercent; percent += ringStep)
        {
            double ringRadius = radius * percent / edgePercent;
            context.DrawEllipse(null, ChromaRing, center, ringRadius, ringRadius);
        }
        context.DrawLine(Crosshair, At(new Point(-1, 0)), At(new Point(1, 0)));
        context.DrawLine(Crosshair, At(new Point(0, -1)), At(new Point(0, 1)));
        for (int i = 0; i < RingSegments; i++)
            context.DrawLine(RingColors[i], At(Ring[i]), At(Ring[(i + 1) % RingSegments]));

        // Approximate skin-tone hue on the Rec.709 chroma plane.
        context.DrawLine(Guide, center, At(new Point(-0.55, -0.835), 0.96));
        foreach (var (text, chroma) in Targets)
        {
            Point box = At(chroma);
            context.DrawRectangle(null, Guide, new Rect(box.X - 3, box.Y - 3, 6, 6));
            if (compact) continue;
            var label = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                          Typeface.Default, 10, Label);
            Point position = At(chroma, 0.76);
            context.DrawText(label, new Point(position.X - label.Width / 2, position.Y - label.Height / 2));
        }
        if (Data is { } data)
        {
            var bitmap = TraceBitmap(data);
            context.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height),
                              new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius));
        }
    }

    private unsafe WriteableBitmap TraceBitmap(VectorscopeData data)
    {
        const int size = VectorscopeData.Size, radius = VectorscopeData.Radius;
        _trace ??= new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96),
                                       PixelFormat.Bgra8888, AlphaFormat.Premul);
        if (ReferenceEquals(_painted, data) && _paintedZoom == IsZoomed) return _trace;

        ReadOnlySpan<int> counts = data.Counts(IsZoomed);
        float brightCount = Math.Max(2, data.SampleCount * 0.0015f);
        using ILockedFramebuffer frame = _trace.Lock();
        for (int y = 0; y < size; y++)
        {
            var row = new Span<uint>((byte*)frame.Address + y * frame.RowBytes, size);
            row.Clear();
            for (int x = 0; x < size; x++)
            {
                int count = counts[y * size + x];
                if (count == 0) continue;
                double cb = (x - radius) / (double)radius, down = (y - radius) / (double)radius;
                double saturation = Math.Clamp(Math.Sqrt(cb * cb + down * down) * (IsZoomed ? 1.3 : 2.6), 0, 1);
                Color color = TraceColor(cb, down, saturation);
                uint alpha = (uint)(255 * MathF.Pow(Math.Min(1, count / brightCount), 0.36f));
                row[x] = (alpha << 24) | (color.R * alpha / 255 << 16)
                         | (color.G * alpha / 255 << 8) | (color.B * alpha / 255);
            }
        }
        _painted = data;
        _paintedZoom = IsZoomed;
        return _trace;
    }

    private static Color TraceColor(double cb, double down, double saturation)
    {
        double r = -1.5748 * down, b = 1.8556 * cb;
        double g = -(0.2126 * r + 0.0722 * b) / 0.7152;
        double max = Math.Max(r, Math.Max(g, b));
        double span = max - Math.Min(r, Math.Min(g, b));
        if (span <= 0) return Colors.White;
        byte Ink(double channel) => (byte)(255 * Math.Clamp(1 - saturation * (max - channel) / span, 0.13, 1));
        return Color.FromRgb(Ink(r), Ink(g), Ink(b));
    }
}
