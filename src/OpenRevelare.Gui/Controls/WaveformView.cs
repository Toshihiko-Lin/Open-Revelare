using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Core;

using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Controls;

/// <summary>
/// A waveform: for each COLUMN of the picture, how its samples are distributed from black to white.
///
/// WHY IT EARNS ITS PLACE NEXT TO THE HISTOGRAM. A histogram throws away where a value is. That is
/// exactly what you need for "is anything clipped" and exactly what you do not have for the two
/// questions a roll of negatives raises constantly: is this frame's cast uniform or does it drift
/// across the frame (an uneven light board, a corner of the copy stand), and does the sky in THIS
/// frame sit where the sky in the last one did. Both are visible at a glance here and invisible in
/// a histogram — a gradient across the frame and a uniform tint produce the same histogram.
///
/// It reads like a video waveform monitor: x is the frame's own x, y is level with white at the top,
/// brightness is how many samples landed there, and the three channels are drawn additively, so a
/// neutral is grey and a cast shows as the channels separating vertically.
/// </summary>
public sealed class WaveformData
{
    public bool IsCineonLog { get; init; }
    public int UnderflowCount { get; init; }
    public int OverflowCount { get; init; }
    public int TotalSamples { get; init; }
    public float UnderflowPercent => TotalSamples > 0 ? UnderflowCount * 100f / TotalSamples : 0;
    public float OverflowPercent => TotalSamples > 0 ? OverflowCount * 100f / TotalSamples : 0;

    public static WaveformData FromCineonLog(ImageBuffer rawLog, int columns = DefaultColumns,
        int levels = DefaultLevels, bool includeLuma = false)
    {
        columns = Math.Clamp(columns, 1, Math.Min(DefaultColumns, rawLog.Width));
        levels = Math.Max(2, levels);
        var channels = new[] { new float[columns * levels], new float[columns * levels], new float[columns * levels] };
        var luma = includeLuma ? new float[columns * levels] : null;
        int under = 0, over = 0, total = 0;
        var data = rawLog.Data;
        // Invert the old ceil((x + 1) * columns / width) - 1 mapping. Each
        // worker owns whole columns, including when width is not divisible by columns.
        int width = rawLog.Width, height = rawLog.Height;
        Parallel.For(0, columns, column =>
        {
            int x0 = (int)((long)column * width / columns);
            int x1 = (int)((long)(column + 1) * width / columns);
            int cell = column * levels;
            int low = 0, high = 0, finite = 0;
            for (int y = 0; y < height; ++y)
            {
                int i = (y * width + x0) * 3;
                for (int x = x0; x < x1; ++x, i += 3)
                {
                    for (int c = 0; c < 3; ++c)
                    {
                        float v = data[i + c];
                        if (!float.IsFinite(v)) continue;
                        finite++;
                        if (v < 0) low++;
                        if (v > 1) high++;
                        channels[c][cell + Level(v, levels)]++;
                    }
                    if (luma != null && float.IsFinite(data[i] + data[i + 1] + data[i + 2]))
                        luma[cell + Level((float)Luma(data[i], data[i + 1], data[i + 2]), levels)]++;
                }
            }
            Interlocked.Add(ref under, low);
            Interlocked.Add(ref over, high);
            Interlocked.Add(ref total, finite);
        });
        return new()
        {
            R = channels[0], G = channels[1], B = channels[2], L = luma, Columns = columns, Levels = levels,
            ColumnSamples = Math.Max(1f, (float)rawLog.PixelCount / columns), IsCineonLog = true,
            UnderflowCount = under, OverflowCount = over, TotalSamples = total,
        };
    }

    /// <summary>Cells, column-major: <c>channel[column * Levels + level]</c>.</summary>
    public required float[] R { get; init; }
    public required float[] G { get; init; }
    public required float[] B { get; init; }
    public float[]? L { get; init; }

    public required int Columns { get; init; }
    public required int Levels { get; init; }

    /// <summary>
    /// What a full cell would hold: the number of samples one output column covers. The trace is
    /// normalised against THIS rather than against the busiest cell in the frame, so a cell's
    /// brightness means "this fraction of the column sits at this level" — a reading that does not
    /// change when another part of the picture happens to contain a large flat area. Peak-relative
    /// normalising failed exactly there: one blown sky or a strip of clear film leader owns the
    /// maximum, and every real trace in the frame is then divided into the dark.
    /// </summary>
    public required float ColumnSamples { get; init; }

    /// <summary>Columns are the horizontal resolution of the plot. 256 is finer than the panel is
    /// wide, so the plot is never the limiting factor, and coarse enough to stay cheap.</summary>
    public const int DefaultColumns = 256;

    /// <summary>Levels are the vertical resolution. 160 over a ~70 px plot means every drawn row
    /// has samples behind it rather than being interpolated.</summary>
    public const int DefaultLevels = 160;

    /// <summary>
    /// Bin a display-referred [0,1] RGB buffer. Values above white (an extended render) are pinned
    /// to the top row: the waveform is a diagnostic of the picture's SHAPE, and an HDR frame's
    /// headroom belongs to the histogram, which has an axis for it.
    ///
    /// Parallelised by output COLUMN, so no two tasks touch the same cell and nothing has to be
    /// merged afterwards.
    /// </summary>
    public static WaveformData FromBuffer(float[] data, int width, int height,
                                          int columns = DefaultColumns, int levels = DefaultLevels,
                                          bool includeLuma = false)
    {
        columns = Math.Clamp(Math.Min(columns, Math.Max(1, width)), 1, DefaultColumns);
        levels = Math.Max(2, levels);

        var r = new float[columns * levels];
        var g = new float[columns * levels];
        var b = new float[columns * levels];
        var luma = includeLuma ? new float[columns * levels] : null;

        Parallel.For(0, columns, column =>
        {
            int x0 = (int)((long)column * width / columns);
            int x1 = (int)((long)(column + 1) * width / columns);
            if (x1 <= x0) x1 = Math.Min(width, x0 + 1);
            int cell = column * levels;

            for (int x = x0; x < x1; x++)
                for (int y = 0; y < height; y++)
                {
                    int i = (y * width + x) * 3;
                    float red = data[i], green = data[i + 1], blue = data[i + 2];
                    r[cell + Level(red, levels)]++;
                    g[cell + Level(green, levels)]++;
                    b[cell + Level(blue, levels)]++;
                    if (luma is not null)
                        luma[cell + Level((float)Luma(red, green, blue), levels)]++;
                }
        });

        return new WaveformData
        {
            R = r, G = g, B = b, L = luma, Columns = columns, Levels = levels,
            ColumnSamples = Math.Max(1f, (float)width * height / columns),
        };
    }

    /// <summary>Convenience overload for a rendered frame's pixels.</summary>
    public static WaveformData FromBuffer(ImageBuffer image, bool includeLuma = false)
        => FromBuffer(image.Data, image.Width, image.Height, includeLuma: includeLuma);

    internal static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    private static int Level(float value, int levels)
    {
        // NaN is not a level and goes to the floor; +INFINITY is brighter than white and belongs at
        // the top with the rest of the clipped samples, not at the bottom with black.
        if (float.IsNaN(value) || value <= 0f) return 0;
        if (value >= 1f) return levels - 1;
        int level = (int)(value * levels);
        return level >= levels ? levels - 1 : level;
    }
}

/// <summary>
/// Draws a <see cref="WaveformData"/>. The cells are painted into a bitmap of exactly the data's
/// own size and stretched to the control: at 256×160 cells that is one image draw instead of forty
/// thousand rectangles, which matters because this repaints on every drag frame.
/// </summary>
public sealed class WaveformView : Control
{
    public static readonly StyledProperty<IBrush> BackgroundProperty = HistogramView.BackgroundProperty.AddOwner<WaveformView>();
    public static readonly StyledProperty<IBrush> GridBrushProperty = HistogramView.GridBrushProperty.AddOwner<WaveformView>();
    public static readonly StyledProperty<IBrush> AxisBrushProperty = HistogramView.AxisBrushProperty.AddOwner<WaveformView>();
    public static readonly StyledProperty<IBrush> ReferenceBrushProperty =
        AvaloniaProperty.Register<WaveformView, IBrush>(nameof(ReferenceBrush), Brushes.Goldenrod);
    public IBrush Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public IBrush GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public IBrush AxisBrush { get => GetValue(AxisBrushProperty); set => SetValue(AxisBrushProperty, value); }
    public IBrush ReferenceBrush { get => GetValue(ReferenceBrushProperty); set => SetValue(ReferenceBrushProperty, value); }
    public static readonly StyledProperty<WaveformData?> DataProperty =
        AvaloniaProperty.Register<WaveformView, WaveformData?>(nameof(Data));

    public WaveformData? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public static readonly StyledProperty<bool> IsParadeProperty =
        AvaloniaProperty.Register<WaveformView, bool>(nameof(IsParade));

    public bool IsParade { get => GetValue(IsParadeProperty); set => SetValue(IsParadeProperty, value); }

    static WaveformView() => AffectsRender<WaveformView>(DataProperty, BackgroundProperty, GridBrushProperty,
                                                         AxisBrushProperty, ReferenceBrushProperty, IsParadeProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty || change.Property == IsParadeProperty)
            AutomationProperties.SetHelpText(this, Data switch
            {
                { IsCineonLog: true } => IsParade ? Loc.T("Cineon 分列波形，0–1023") : Loc.T("Cineon 波形，0–1023"),
                { } => IsParade ? Loc.T("RGB 与亮度分列波形，0–100%") : Loc.T("RGB 波形，0–100%"),
                null => null,
            });
    }

    private WriteableBitmap? _bitmap;
    private int _bitmapColumns, _bitmapLevels;
    private static readonly string[] ChannelLabels = { "R", "G", "B", "L" };
    private static readonly Color[] ChannelColors =
    {
        Color.FromRgb(255, 98, 105), Color.FromRgb(100, 225, 130),
        Color.FromRgb(102, 173, 255), Color.FromRgb(229, 232, 237),
    };
    private const int ParadeRampSteps = 1024;
    private static readonly uint[][] ParadeTraceRamps = ChannelColors.Select(BuildParadeTraceRamp).ToArray();
    private static readonly IBrush ParadeBackground = new SolidColorBrush(Color.FromRgb(15, 16, 18));
    private static readonly Pen ParadeGrid = new(new SolidColorBrush(Color.FromArgb(72, 125, 132, 145)), 1);

    /// <summary>
    /// Trace brightness against the fraction of a column sitting in that cell. A linear ramp would
    /// show only the densest cells — a flat sky puts thousands of samples in one while a face
    /// spreads its samples over hundreds — so the fraction is raised to a fractional power, the
    /// standard way a waveform monitor keeps thin traces visible without blowing out thick ones.
    /// At 0.3 a cell holding 1% of its column still reads at a quarter brightness.
    /// </summary>
    private const float TraceGamma = 0.3f;

    public override void Render(DrawingContext ctx)
    {
        const double left = 36, bottom = 8;
        bool compact = Bounds.Height <= 100;
        bool parade = IsParade;
        double top = parade ? 20 : 8;
        double plotHeight = Bounds.Height - top - bottom;
        double plotWidth = Bounds.Width - left - (parade || compact ? 0 : 34);
        ctx.FillRectangle(Background, new Rect(Bounds.Size));
        if (plotWidth <= 1 || plotHeight < 16) return;

        var plot = new Rect(left, top, plotWidth, plotHeight);
        if (parade) ctx.FillRectangle(ParadeBackground, plot);
        if (Data is { } data && (!parade || data.L is not null))
        {
            // The parade bitmap packs the four traces edge to edge. Drawing it once gives the
            // channels one shared plot and avoids seams between separately scaled images.
            var bitmap = Paint(data, parade);
            ctx.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height), plot);
        }

        if (Data?.IsCineonLog == true)
        {
            var guide = new Pen(ReferenceBrush, 1, DashStyle.Dash);
            foreach (int code in compact ? new[] { 0, 1023 } : new[] { 95, 470, 685, 1023 })
            {
                double y = plot.Bottom - plot.Height * code / 1023d;
                ctx.DrawLine(guide, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = ScopeLabel(code.ToString(), AxisBrush);
                ctx.DrawText(label, new Point(left - label.Width - 4, y - label.Height / 2));
            }
            if (parade) DrawChannelLabels(ctx, plot);
            return;
        }
        var grid = parade ? ParadeGrid : new Pen(GridBrush, 1);
        for (int percent = 0; percent <= 100; percent += compact ? 100 : 25)
        {
            double y = DrawLevel(ctx, plot, grid, percent);
            var label = ScopeLabel(PercentLabel(percent, sign: percent == 100), AxisBrush);
            ctx.DrawText(label, new Point(left - label.Width - 4, y - label.Height / 2));
        }

        if (parade) DrawChannelLabels(ctx, plot);
        else if (!compact) DrawReferenceLevels(ctx, plot);
    }

    private void DrawChannelLabels(DrawingContext ctx, Rect plot)
    {
        bool light = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;
        double channelWidth = plot.Width / ChannelLabels.Length;
        for (int channel = 0; channel < ChannelLabels.Length; channel++)
        {
            IBrush ink = light ? AxisBrush : new SolidColorBrush(ChannelColors[channel]);
            var label = ScopeLabel(ChannelLabels[channel], ink);
            double center = plot.Left + (channel + 0.5) * channelWidth;
            ctx.DrawText(label, new Point(center - label.Width / 2, plot.Top - label.Height - 3));
        }
    }

    private void DrawReferenceLevels(DrawingContext ctx, Rect plot)
    {
        // Keep these labels on the right so they can sit at the true levels without running
        // into the 0 and 100% labels on the left.
        var guide = new Pen(ReferenceBrush, 1, DashStyle.Dash);
        DrawReference(5);
        DrawReference(95);

        void DrawReference(int percent)
        {
            double y = DrawLevel(ctx, plot, guide, percent);
            var label = ScopeLabel(PercentLabel(percent, sign: true), ReferenceBrush);
            ctx.DrawText(label, new Point(plot.Right + 4, y - label.Height / 2));
        }
    }

    private static double DrawLevel(DrawingContext ctx, Rect plot, Pen pen, int percent)
    {
        double y = plot.Bottom - plot.Height * percent / 100d;
        ctx.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
        return y;
    }

    private static string PercentLabel(int percent, bool sign) =>
        percent.ToString(CultureInfo.InvariantCulture) + (sign ? "%" : "");

    private static FormattedText ScopeLabel(string value, IBrush brush) =>
        new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, brush);

    /// <summary>The cells as an image. The bitmap is kept and rewritten while the data keeps its
    /// shape, so a drag does not allocate one per frame.</summary>
    private WriteableBitmap Paint(WaveformData d, bool parade)
    {
        bool light = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;
        int bitmapColumns = parade ? ChannelLabels.Length * d.Columns : d.Columns;
        if (_bitmap is null || _bitmapColumns != bitmapColumns || _bitmapLevels != d.Levels)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(bitmapColumns, d.Levels), new Vector(96, 96),
                                          PixelFormat.Bgra8888, AlphaFormat.Premul);
            _bitmapColumns = bitmapColumns;
            _bitmapLevels = d.Levels;
        }

        using ILockedFramebuffer buffer = _bitmap.Lock();
        unsafe
        {
            var row = (byte*)buffer.Address;
            float inverseColumn = 1f / d.ColumnSamples;
            for (int level = 0; level < d.Levels; level++)
            {
                // Level 0 is black and belongs at the BOTTOM: a waveform is read the way the
                // picture is, white at the top.
                int y = d.Levels - 1 - level;
                byte* line = row + (long)y * buffer.RowBytes;
                if (parade)
                {
                    PaintParadeTrace(line, d, level, inverseColumn, 0, d.R);
                    PaintParadeTrace(line, d, level, inverseColumn, 1, d.G);
                    PaintParadeTrace(line, d, level, inverseColumn, 2, d.B);
                    PaintParadeTrace(line, d, level, inverseColumn, 3, d.L!);
                    continue;
                }
                for (int column = 0; column < d.Columns; column++)
                {
                    int cell = column * d.Levels + level;
                    byte r = Trace(d.R[cell], inverseColumn);
                    byte g = Trace(d.G[cell], inverseColumn);
                    byte b = Trace(d.B[cell], inverseColumn);
                    byte a = Math.Max(r, Math.Max(g, b));
                    // Premultiplied: the channels ARE the colour, and the strongest of them is how
                    // opaque the cell is, so a cell lit in one channel only reads as that colour.
                    // On a light panel, neutral traces need darker ink. Keep the density alpha
                    // and channel ratios unchanged; only the presentation ink changes.
                    line[column * 4 + 0] = light ? (byte)(b * 0.55f) : b;
                    line[column * 4 + 1] = light ? (byte)(g * 0.55f) : g;
                    line[column * 4 + 2] = light ? (byte)(r * 0.55f) : r;
                    line[column * 4 + 3] = a;
                }
            }
        }
        return _bitmap;
    }

    private static unsafe void PaintParadeTrace(byte* line, WaveformData data, int level, float inverseColumn,
                                                int channel, float[] counts)
    {
        var pixels = new Span<uint>(line + channel * data.Columns * 4, data.Columns);
        for (int column = 0; column < data.Columns; column++)
            pixels[column] = ParadeTracePixel(channel, counts[column * data.Levels + level] * inverseColumn);
    }

    internal static uint ParadeTracePixel(int channel, float fraction)
    {
        if (fraction <= 0f) return 0;
        // Index by the square root so rare samples get more of the lookup table's precision.
        int index = (int)(MathF.Sqrt(Math.Min(1f, fraction)) * (ParadeRampSteps - 1) + 0.5f);
        return ParadeTraceRamps[channel][index];
    }

    private static uint[] BuildParadeTraceRamp(Color ink)
    {
        var ramp = new uint[ParadeRampSteps];
        for (int i = 1; i < ramp.Length; i++)
        {
            float density = i / (ramp.Length - 1f);
            // Accumulating samples brighten toward a ceiling, with only the brightest cores
            // fading from the channel hue toward white. Use the same scale for every image.
            float opacity = 1f - MathF.Exp(-8f * density);
            float white = Math.Clamp((opacity - 0.46f) / 0.51f, 0f, 1f);
            white = white * white * (3f - 2f * white);
            uint Premultiplied(byte component) => (uint)((component + (255 - component) * white) * opacity + 0.5f);
            uint alpha = (uint)(255 * opacity + 0.5f);
            ramp[i] = (alpha << 24) | (Premultiplied(ink.R) << 16) | (Premultiplied(ink.G) << 8) | Premultiplied(ink.B);
        }
        return ramp;
    }

    private static byte Trace(float count, float inverseColumn)
    {
        if (count <= 0f) return 0;
        float v = MathF.Pow(Math.Min(1f, count * inverseColumn), TraceGamma);
        return (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
    }
}
