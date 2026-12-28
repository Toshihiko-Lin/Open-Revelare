using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

/// <summary>
/// Assembles the finished contact sheet from paper, photographs, frame indices and roll metadata.
///
/// The grid itself comes from <see cref="ContactSheet"/> as pixels; everything drawn around it
/// needs a text rasteriser, so the surround is drawn here through Avalonia rather than in Core.
/// Every metric scales off a 2048 px reference width, so the dialog's cheap narrow preview is
/// the same design as the full-size export.
/// </summary>
public static class SheetComposer
{
    private const double RefWidth = SheetDesign.ReferenceWidth;

    // Choose the design at the export's reference scale. Integer rounding in gaps,
    // cells and page padding can change near-tie scores; output resolution must never choose
    // a different number of columns. Only raster dimensions use the requested maxLong.
    private const int LayoutReferenceSize = (int)RefWidth;

    private static readonly FontFamily Face =
        new("JetBrains Mono, Consolas, Menlo, monospace");

    public sealed record Options
    {
        public SheetStyle Style { get; init; } = SheetStyle.Light;

        /// <summary>Proportion the finished page is solved for. Lives here rather than in
        /// <see cref="ContactSheet"/> because only this class knows how much paper the surround
        /// adds, and the surround is what makes a grid-shaped answer the wrong one.</summary>
        public SheetAspect Aspect { get; init; } = SheetAspect.Auto;

        /// <summary>Which way round <see cref="Aspect"/> is read. Moot for
        /// <see cref="SheetAspect.Square"/>.</summary>
        public SheetOrientation Orientation { get; init; } = SheetOrientation.Landscape;

        public SheetTheme Theme => SheetTheme.For(Style);
    }

    /// <summary>Grid pixels and their matching frame rectangles.</summary>
    public sealed record Grid(ImageBuffer Image, ContactSheet.Layout Layout);

    /// <summary>Lay out and render the thumbnail grid. Pure CPU; safe off the UI thread.</summary>
    public static Grid BuildGrid(IReadOnlyList<ImageBuffer> thumbs, int maxLong, Options opt)
    {
        ContactSheet.Layout layout = Plan(thumbs, maxLong, opt);
        return new Grid(ContactSheet.Build(thumbs, layout, opt.Theme.GapRgb), layout);
    }

    /// <summary>
    /// Choose columns at a stable reference resolution, then rasterise at the requested size.
    /// </summary>
    public static ContactSheet.Layout Plan(IReadOnlyList<ImageBuffer> thumbs, int maxLong, Options opt)
        => PlanAt(thumbs, maxLong, ChooseColumns(thumbs, opt));

    private static ContactSheet.Layout PlanAt(IReadOnlyList<ImageBuffer> thumbs, int maxLong, int cols)
    {
        Metrics m = Metrics.Of(maxLong);
        return ContactSheet.Plan(thumbs, maxLong, m.GapXi, m.GapYi, cols, maxExtraGap: 3 * m.GapXi);
    }

    private static int ChooseColumns(IReadOnlyList<ImageBuffer> thumbs, Options opt)
    {
        int n = thumbs.Count;
        bool auto = opt.Aspect == SheetAspect.Auto;
        int best = 1;
        double bestScore = double.NegativeInfinity;
        int bestBalance = int.MaxValue;
        for (int cols = 1; cols <= n; cols++)
        {
            var layout = PlanAt(thumbs, LayoutReferenceSize, cols);
            var (padX, padY) = PadFor(layout, opt);
            PixelSize page = Measure(layout, padX, padY).Size;
            double pageArea = (double)page.Width * page.Height;
            double coverage = (double)layout.Width * layout.Height / pageArea;
            double occupied = layout.Cells?.Sum(c => (double)c.Width * c.Height)
                              ?? (double)n * layout.ThumbW * layout.ThumbH;
            // A bounding box also contains any vacant slots and the daylight above
            // short frames. Give actual picture area the larger share of the score.
            double score = .3 * coverage + .7 * occupied / pageArea - .05 * (2.0 * padX / page.Width);

            int rows = layout.Rows, rem = n % cols;
            if (rem == 0)
                score += auto ? .07 : .035;
            else if (rows > 1)
            {
                double fill = (double)rem / cols;
                double penalty = (1 - fill) * .14;
                if (rem == 1 && n >= 6) penalty += .05;
                score -= auto ? penalty : penalty / 2;
            }

            // Auto first looks for a compact factor pair, e.g. 6×6 ahead of 9×4.
            // Reject ribbon-like grids and extreme crops that would leave most of the
            // page empty. For fixed paper, fit and final-row fill always decide together.
            int longer = Math.Max(cols, rows);
            // A traditional six-across print can afford wider margins. Larger grids
            // need at least half the page for the grid to keep their frames legible.
            double minimum = longer <= 6 ? .32 : .50;
            bool compact = auto && rem == 0 && longer <= 2.5 * Math.Min(cols, rows) && coverage >= minimum;
            int balance = compact ? Math.Abs(cols - rows) : int.MaxValue;
            if (compact && (cols > rows) == (opt.Orientation == SheetOrientation.Landscape))
                score += .12;
            if (balance < bestBalance || (balance == bestBalance && score > bestScore))
            {
                best = cols;
                bestBalance = balance;
                bestScore = score;
            }
        }
        return best;
    }

    /// <summary>
    /// Add symmetric paper to reach the target without stretching cells or gaps.
    /// Bisect the padding because the footer height depends on the finished page width.
    /// </summary>
    private static (int X, int Y) PadFor(ContactSheet.Layout l, Options opt)
    {
        PixelSize bare = Measure(l, 0, 0).Size;
        double got = (double)bare.Width / Math.Max(1, bare.Height);
        if (TargetAspect(opt.Aspect, opt.Orientation, got) is not { } target) return (0, 0);

        bool widen = got < target;
        // One side's worth. The page grows by twice this, centred, so the grid stays in the middle.
        int lo = 0, hi = Math.Max(bare.Width, bare.Height);
        while (hi - lo > 1)
        {
            int mid = lo + (hi - lo) / 2;
            if (Reached(mid)) hi = mid; else lo = mid;
        }
        int pad = Reached(lo) ? lo : hi;
        return widen ? (pad, 0) : (0, pad);

        bool Reached(int pad)
        {
            PixelSize p = Measure(l, widen ? pad : 0, widen ? 0 : pad).Size;
            double a = (double)p.Width / Math.Max(1, p.Height);
            return widen ? a >= target : a <= target;
        }
    }

    /// <summary>
    /// The exact proportion the page should be brought to, or null when it already satisfies the
    /// request. <see cref="SheetAspect.Auto"/> asks for a BAND, so anything inside it is already
    /// right and only a page outside gets pulled to the nearer edge — which is why an auto sheet
    /// usually carries no extra margin at all.
    /// </summary>
    private static double? TargetAspect(SheetAspect want, SheetOrientation orient, double got)
    {
        const double Square = 1.0, FourThree = 4.0 / 3.0, ThreeTwo = 1.5;
        double Face(double landscape) =>
            orient == SheetOrientation.Portrait ? 1.0 / landscape : landscape;

        if (want != SheetAspect.Auto)
        {
            double t = Face(want switch
            {
                SheetAspect.Square => Square,
                SheetAspect.FourThree => FourThree,
                _ => ThreeTwo,
            });
            return Math.Abs(Math.Log(got / t)) < 1e-6 ? null : t;
        }

        double lo = Math.Min(Face(Square), Face(FourThree));
        double hi = Math.Max(Face(Square), Face(FourThree));
        if (got < lo) return lo;
        if (got > hi) return hi;
        return null;   // already in the band
    }

    /// <summary>Size the export will be, without rendering a pixel of it — the planner alone
    /// decides the geometry, so the dialog can label the button without doing the work.</summary>
    public static PixelSize SizeFor(IReadOnlyList<ImageBuffer> thumbs, int maxLong, Options opt)
        => SizeOf(Plan(thumbs, maxLong, opt), opt);

    /// <summary>Choose the grid resolution from the FINISHED page's pixel budget. The surround
    /// and footer count towards it, so square and landscape pages deliver the same megapixels.
    /// Column selection remains independent of this raster size.</summary>
    public static int ExportGridLimit(IReadOnlyList<ImageBuffer> thumbs, Options opt, SheetExportSize size)
    {
        int targetPixels = size switch
        {
            SheetExportSize.Small => 6_000_000,
            SheetExportSize.Medium => 12_000_000,
            SheetExportSize.Large => 24_000_000,
            _ => throw new ArgumentOutOfRangeException(nameof(size)),
        };
        int cols = ChooseColumns(thumbs, opt);
        int limit = LayoutReferenceSize;
        int bestLimit = limit;
        double bestError = double.PositiveInfinity;
        // Refine after rounding the actual cells, gaps and padding. No image allocation here.
        for (int i = 0; i < 8; i++)
        {
            PixelSize page = SizeOf(PlanAt(thumbs, limit, cols), opt);
            double pixels = (double)page.Width * page.Height;
            double error = Math.Abs(pixels / targetPixels - 1);
            if (error < bestError) { bestError = error; bestLimit = limit; }
            if (error < 0.002) break;
            int next = Math.Max(1, (int)Math.Round(limit * Math.Sqrt(
                targetPixels / pixels)));
            if (next == limit) break;
            limit = next;
        }
        return bestLimit;
    }

    // These integer measurements are shared by the aspect solver, SDR raster and HDR overlay.
    private readonly record struct Page(PixelSize Size, int X, int Y, int Footer, Metrics Metrics);

    private static Page Measure(ContactSheet.Layout l, int padX, int padY)
    {
        Metrics m = Metrics.Of(l.Width);
        int x = m.Margin + padX;
        int width = l.Width + 2 * x;
        int footer = SheetInfoBar.HeightFor(width);
        int y = m.Margin + padY;
        int height = y + l.Height + m.NumberBand + m.Margin + padY + footer;
        return new Page(new PixelSize(width, height), x, y, footer, m);
    }

    private static Page Fit(ContactSheet.Layout layout, Options opt)
    {
        var (padX, padY) = PadFor(layout, opt);
        return Measure(layout, padX, padY);
    }

    private static PixelSize SizeOf(ContactSheet.Layout l, Options opt) => Fit(l, opt).Size;

    public static (int X, int Y) GridOrigin(ContactSheet.Layout layout, Options opt)
    {
        Page page = Fit(layout, opt);
        return (page.X, page.Y);
    }

    /// <summary>Compose the finished sheet. Must run on the UI thread (Avalonia rasteriser).</summary>
    public static RenderTargetBitmap Compose(Grid grid, RollNotes notes, Options opt)
    {
        var l = grid.Layout;
        Page page = Fit(l, opt);
        var rtb = new RenderTargetBitmap(page.Size, new Vector(96, 96));
        using var ctx = rtb.CreateDrawingContext();
        ctx.FillRectangle(opt.Theme.Paper, new Rect(0, 0, page.Size.Width, page.Size.Height));
        using WriteableBitmap bitmap = BitmapConvert.ToBitmap(grid.Image);
        ctx.DrawImage(bitmap, new Rect(page.X, page.Y, l.Width, l.Height));
        DrawCellAnnotations(ctx, page.Metrics, l, page.X, page.Y, opt.Theme);
        DrawFooter(ctx, page, l, notes, opt.Theme);
        return rtb;
    }

    internal static void RedrawFooter(RenderTargetBitmap bitmap, ContactSheet.Layout layout,
                                      RollNotes notes, Options opt)
    {
        using var ctx = bitmap.CreateDrawingContext(clear: false);
        DrawFooter(ctx, Fit(layout, opt), layout, notes, opt.Theme);
    }

    private static void DrawFooter(DrawingContext ctx, Page page, ContactSheet.Layout layout,
                                   RollNotes notes, SheetTheme theme) =>
        SheetInfoBar.Draw(ctx, notes, page.Size.Width, page.Size.Height - page.Footer, theme,
                          layout.Count, $"{layout.Cols}×{layout.Rows}");

    private static void DrawCellAnnotations(DrawingContext ctx, Metrics m, ContactSheet.Layout l,
                                            double gridX, double gridY, SheetTheme theme)
    {
        // LCD subpixel antialiasing would bake coloured fringes into the print.
        using var ink = ctx.PushRenderOptions(new RenderOptions { TextRenderingMode = TextRenderingMode.Antialias });
        var pen = new Pen(theme.Keyline, m.Hairline);

        // Repaint paper wherever film would not actually be: the bands between rows (which carry
        // the frame numbers) and any empty cells in a short last row. Core fills those from a
        // float triple while everything here is painted with the brush, so this also guarantees
        // the two agree exactly rather than to within a rounding step.
        for (int r = 0; r < l.Rows - 1; r++)
        {
            double bandY = gridY + l.RowBottom(r);
            ctx.FillRectangle(theme.Paper, new Rect(gridX, bandY, l.Width, l.GapY));
        }
        for (int i = l.Count; l.Cells is null && i < l.Rows * l.Cols; i++)
        {
            (int ex, int ey) = l.Origin(i);
            ctx.FillRectangle(theme.Paper, new Rect(gridX + ex, gridY + ey, l.ThumbW, l.ThumbH));
        }

        for (int i = 0; i < l.Count; i++)
        {
            ContactSheet.Layout.Cell cell = l.Frame(i);
            double x = gridX + cell.X, y = gridY + cell.Y;

            // Offset by half the stroke so the hairline sits just outside the frame rather than
            // straddling the edge and eating a pixel of the photo.
            double h = m.Hairline / 2.0;
            ctx.DrawRectangle(null, pen, new Rect(x - h, y - h, cell.Width + m.Hairline,
                                                  cell.Height + m.Hairline));

            // Frame numbers are 1-based, like the edge printing on a roll.
            string label = (i + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
            FormattedText num = Text(label, m.NumberSize, theme.FrameNumber, FontWeight.Medium);
            int row = i / l.Cols;
            double band = row == l.Rows - 1 ? m.NumberBand : Math.Min(l.GapY, m.NumberBand);
            ctx.DrawText(num, new Point(x, gridY + l.RowBottom(row) + (band - num.Height) / 2));
        }
    }

    /// <summary>
    /// Read a composed sheet back out as an sRGB [0,1] buffer for the encoders.
    /// Call on the UI thread.
    ///
    /// The byte order is taken from the bitmap rather than assumed. A render target's layout is
    /// the platform's choice, not Avalonia's: Skia hands back Bgra8888 on Windows and Linux but
    /// Rgba8888 on macOS, and this used to unpack Bgra unconditionally. On macOS that swapped R
    /// and B in the EXPORTED file while the on-screen preview — which never goes through this
    /// method, it draws the RenderTargetBitmap directly — stayed correct, so a blue sky came out
    /// orange in the saved sheet and nowhere else.
    ///
    /// Anything other than the two 32-bit RGB orders would be a channel layout this loop cannot
    /// describe, so it is rejected rather than silently mis-unpacked.
    /// </summary>
    public static ImageBuffer ToBuffer(RenderTargetBitmap sheet)
    {
        int w = sheet.PixelSize.Width, h = sheet.PixelSize.Height;
        int stride = w * 4;
        byte[] px = new byte[stride * h];
        var buf = new ImageBuffer(w, h);
        float[] d = buf.Data;

        PixelFormat fmt = sheet.Format ?? PixelFormat.Bgra8888;
        if (fmt != PixelFormat.Bgra8888 && fmt != PixelFormat.Rgba8888)
            throw new NotSupportedException($"contact sheet render target has unsupported pixel format {fmt}");
        // Byte offsets of R and B within each 4-byte pixel; G and A sit in the same place either way.
        int rOff = fmt == PixelFormat.Rgba8888 ? 0 : 2;
        int bOff = fmt == PixelFormat.Rgba8888 ? 2 : 0;

        unsafe
        {
            fixed (byte* p = px)
                sheet.CopyPixels(new PixelRect(0, 0, w, h), (IntPtr)p, px.Length, stride);
        }

        for (int i = 0, o = 0; i < px.Length; i += 4, o += 3)
        {
            // Premultiplied, but the sheet is fully opaque so the straight channels
            // are already correct.
            d[o] = px[i + rOff] / 255f;
            d[o + 1] = px[i + 1] / 255f;
            d[o + 2] = px[i + bOff] / 255f;
        }
        return buf;
    }

    private static FormattedText Text(string s, double size, IBrush brush, FontWeight weight) =>
        new(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Face, FontStyle.Normal, weight), size, brush);

    /// <summary>The surround, scaled from the 2048 px reference design.</summary>
    private readonly struct Metrics
    {
        public readonly int Margin, Hairline, GapXi, GapYi, NumberBand;
        public readonly double NumberSize;

        private Metrics(double s)
        {
            int Px(double units) => Math.Max(1, (int)Math.Round(units * s));
            Margin = Px(SheetDesign.PaperInset);
            Hairline = Px(2);
            GapXi = Px(SheetDesign.SpacingUnit);
            NumberSize = 21 * s;
            NumberBand = Px(36);
            GapYi = NumberBand + Px(4);
        }

        public static Metrics Of(int width) => new(width / RefWidth);
    }
}
