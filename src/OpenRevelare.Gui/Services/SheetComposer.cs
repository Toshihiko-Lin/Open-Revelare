using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Core;
using OpenRevelare.Gui.Interop;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

/// <summary>
/// Assembles the finished contact sheet: paper, the thumbnail grid with a frame number under
/// every cell, and a substantial lab-record footer — one image.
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
    // a different number of strips. Only raster dimensions use the requested maxLong.
    private const int LayoutReferenceSize = (int)RefWidth;

    private static readonly FontFamily Face =
        new("JetBrains Mono, Consolas, Menlo, monospace");

    /// <summary>What to print around the thumbnails. The palette and the page proportion are the
    /// choices — the lab-print furniture (header, keylines, frame numbers) is the house style,
    /// not a toggle.</summary>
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

    /// <summary>Grid pixels plus the geometry needed to annotate them. Built once per roll and
    /// reused across restyles — reprocessing the frames to change a colour would be absurd.</summary>
    public sealed record Grid(ImageBuffer Image, ContactSheet.Layout Layout);

    /// <summary>Lay out and render the thumbnail grid. Pure CPU; safe off the UI thread.</summary>
    public static Grid BuildGrid(IReadOnlyList<ImageBuffer> thumbs, int maxLong, Options opt)
    {
        ContactSheet.Layout layout = Plan(thumbs, maxLong, opt);
        return new Grid(ContactSheet.Build(thumbs, layout, opt.Theme.GapRgb), layout);
    }

    /// <summary>
    /// Pick the grid the requested proportion asks for. Every column count from 1 to n is planned
    /// and MEASURED as a finished sheet — the margins, header and footer are a fixed slab of
    /// paper the grid does not know about, and at 12 frames they are enough to turn what looks
    /// like a square grid into a portrait page — then scored against the target.
    ///
    /// Rank by the grid footprint first, with a smaller penalty for empty space in full mixed
    /// rows. A short final row is intentional and never incurs a completeness penalty.
    /// </summary>
    public static ContactSheet.Layout Plan(IReadOnlyList<ImageBuffer> thumbs, int maxLong, Options opt)
    {
        return PlanAt(thumbs, maxLong, ChooseColumns(thumbs, opt));
    }

    private static ContactSheet.Layout PlanAt(IReadOnlyList<ImageBuffer> thumbs, int maxLong, int cols)
    {
        Metrics m = Metrics.Of(maxLong);
        return ContactSheet.Plan(thumbs, maxLong, m.GapXi, m.GapYi, cols, maxExtraGap: 3 * m.GapXi);
    }

    private static int ChooseColumns(IReadOnlyList<ImageBuffer> thumbs, Options opt)
    {
        int n = thumbs.Count;

        ContactSheet.Layout? best = null;
        double bestScore = double.NegativeInfinity;

        for (int cols = 1; cols <= n; cols++)
        {
            // Rows are spaced wider than columns: the extra band is where the frame number goes.
            // GapY and the minimum GapX are design values; full mixed rows may justify GapX.
            ContactSheet.Layout l = PlanAt(thumbs, LayoutReferenceSize, cols);
            (int padX, int padY) = PadFor(l, opt);
            PixelSize page = PaddedSize(l, padX, padY);
            // Measure only the paper outside the rectangular grid. Unfilled positions in the
            // last strip are intentional and must not push the planner towards wider margins.
            double coverage = (double)l.Width * l.Height / ((double)page.Width * page.Height);
            // Horizontal ratio padding is especially conspicuous: it repeats beside every row and
            // pulls the header inward. Prefer a grid that spends the unavoidable ratio difference
            // vertically when the grid footprint is comparable.
            double sidePadding = (double)(padX * 2) / page.Width;
            double visual = coverage - sidePadding * 0.25;
            if (l.Cells is { } cells)
            {
                // Refine close footprint scores using only complete rows. This discourages
                // excessive holes in mixed rows without favouring divisors of the frame count.
                double pictureArea = 0, rowArea = 0;
                for (int first = 0; first + cols <= n; first += cols)
                {
                    int rowTop = int.MaxValue;
                    for (int i = first; i < first + cols; i++)
                    {
                        ContactSheet.Layout.Cell cell = cells[i];
                        pictureArea += (double)cell.Width * cell.Height;
                        rowTop = Math.Min(rowTop, cell.Y);
                    }
                    rowArea += (double)l.Width * (l.RowBottom(first / cols) - rowTop);
                }
                if (rowArea > 0) visual -= (1 - pictureArea / rowArea) * 0.08;
            }
            // A twelve-exposure roll can fill three strips without the three holes of 5×3.
            // Prefer that print when the paper fit is comparable, even for mixed negatives.
            if (opt.Aspect == SheetAspect.Auto && n == 12 && cols == 4) visual += 0.10;
            if (best is null || visual > bestScore)
            {
                best = l;
                bestScore = visual;
            }
        }
        return best!.Cols;
    }

    /// <summary>
    /// The extra margin, per side, that brings the page to the requested proportion — the ONLY
    /// thing the fit is allowed to move.
    ///
    /// The column count alone cannot deliver a shape: it is one candidate per integer, and on the
    /// tall side those are far apart — 36 frames of 3:2 can be 4×9 (0.47), 5×8 (0.69) or 6×6
    /// (1.18), so a portrait 4:3 (0.75) and a portrait 3:2 (0.67) both had to settle for 5×8 and
    /// came out as literally the same file.
    ///
    /// The requested page ratio never stretches the grid's gaps. Mixed rows may distribute a
    /// small amount of spare width for justification, but the remaining page-ratio difference
    /// belongs in the margins. Margin can widen the page as well as heighten it, so candidates
    /// on either side of the target proportion remain usable.
    ///
    /// Because it works in both directions every column count can reach every target, so the
    /// search above is free to pick the largest grid footprint rather than merely the
    /// closest nominal grid shape. Nothing is capped: margin is paper around a grid that keeps
    /// every pixel of its thumbnails; the compact base furniture keeps that paper subordinate.
    ///
    /// Bisected rather than solved: the metadata footer's height is derived from the page
    /// WIDTH, so the page is a fixed point of the margin, not a formula with a closed form.
    /// </summary>
    private static (int X, int Y) PadFor(ContactSheet.Layout l, Options opt)
    {
        PixelSize bare = BareSize(l);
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
            PixelSize p = PaddedSize(l, widen ? pad : 0, widen ? 0 : pad);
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

    /// <summary>The page at its design margins, before any is added to make the proportion.</summary>
    private static PixelSize BareSize(ContactSheet.Layout l) => PaddedSize(l, 0, 0);

    /// <summary>The page with <paramref name="padX"/> / <paramref name="padY"/> of extra margin on
    /// each side. Everything scales off the GRID's width, which the padding never touches, so the
    /// header and strip keep the proportions they were designed with however wide the border.</summary>
    private static PixelSize PaddedSize(ContactSheet.Layout l, int padX, int padY)
    {
        Metrics m = Metrics.Of(l.Width);
        int w = l.Width + (int)Math.Round(m.Margin * 2) + padX * 2;
        int h = (int)Math.Round(m.Margin + l.Height + m.NumberBand + m.Margin) + padY * 2
              + SheetInfoBar.HeightFor(w);
        return new PixelSize(w, h);
    }

    /// <summary>The finished page, margin included.</summary>
    private static PixelSize SizeOf(ContactSheet.Layout l, Options opt)
    {
        (int padX, int padY) = PadFor(l, opt);
        return PaddedSize(l, padX, padY);
    }

    /// <summary>
    /// The page pixel the grid's top-left lands on, as <see cref="Compose"/> places it. Whole
    /// pixels by construction — every metric it is built from is rounded — so the grid is drawn
    /// 1:1 and a second set of cells can be laid over the composed page at exactly the same spot
    /// (the HDR sheet, <see cref="ContactSheet.WithExtendedCells"/>).
    /// </summary>
    public static (int X, int Y) GridOrigin(ContactSheet.Layout layout, Options opt)
    {
        Metrics m = Metrics.Of(layout.Width);
        (int padX, int padY) = PadFor(layout, opt);
        return ((int)(m.Margin + padX), (int)(m.Margin + padY));
    }

    /// <summary>Compose the finished sheet. Must run on the UI thread (Avalonia rasteriser).</summary>
    public static RenderTargetBitmap Compose(Grid grid, RollNotes notes, Options opt)
    {
        SheetTheme theme = opt.Theme;
        PixelSize size = SizeOf(grid.Layout, opt);
        // Deliberately the same basis SizeOf used — deriving margins from the composed width
        // instead would shift them a few px and leave the bottom margin not matching the top.
        Metrics m = Metrics.Of(grid.Layout.Width);
        // The margin the requested proportion bought, on top of the design margin. Recomputed
        // from the layout rather than carried, for the same reason the metrics are: two
        // derivations of the same number cannot drift apart if there is only one of them.
        (int padX, int padY) = PadFor(grid.Layout, opt);
        double marginX = m.Margin + padX, marginY = m.Margin + padY;

        // Kept identical to GridOrigin: the HDR sheet pastes its cells where these say.
        double gridX = marginX;
        double gridY = marginY;

        var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        using (DrawingContext ctx = rtb.CreateDrawingContext())
        {
            ctx.FillRectangle(theme.Paper, new Rect(0, 0, size.Width, size.Height));

            using WriteableBitmap gridBmp = BitmapConvert.ToBitmap(grid.Image);
            ctx.DrawImage(gridBmp, new Rect(gridX, gridY, grid.Layout.Width, grid.Layout.Height));

            DrawCellAnnotations(ctx, m, grid.Layout, gridX, gridY, theme);

            DrawFooter(ctx, size, notes, theme);
        }
        return rtb;
    }

    internal static void RedrawFooter(RenderTargetBitmap page, RollNotes notes, SheetTheme theme)
    {
        using var ctx = page.CreateDrawingContext(clear: false);
        DrawFooter(ctx, page.PixelSize, notes, theme);
    }

    private static readonly FontFamily RecordFace = new("Noto Serif SC, Source Han Serif SC, Songti SC, SimSun, serif");

    private static void DrawFooter(DrawingContext ctx, PixelSize page, RollNotes notes, SheetTheme theme)
    {
        int height = SheetInfoBar.HeightFor(page.Width);
        int top = page.Height - height;
        (string Label, string Value)[] fields =
        [
            (Loc.T("卷号"), notes.RollNumber), (Loc.T("胶卷"), notes.FilmStock),
            (Loc.T("相机"), notes.CameraBody), ("ISO / EI", notes.FilmIso),
            (Loc.T("日期"), notes.DevDate), (Loc.T("冲洗店"), notes.DevLab),
            (Loc.T("工艺"), notes.DevProcess), (Loc.T("地点"), notes.Location),
            (Loc.T("备注"), notes.RollNote),
        ];
        var filled = fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToArray();
        if (filled.Length is not (3 or 4))
        {
            SheetInfoBar.Draw(ctx, notes, page.Width, top, theme);
            return;
        }

        // Keep the shared wordmark and rule. Sparse records get equal tracks with the label
        // above each value. A free-form note gets the full width of the last line.
        SheetInfoBar.Draw(ctx, new RollNotes(), page.Width, top, theme);
        double scale = page.Width / RefWidth;
        double left = 590 * scale; // SheetInfoBar's brand reserve
        double width = page.Width - left - SheetDesign.PaperInset * scale;
        bool hasNote = !string.IsNullOrWhiteSpace(notes.RollNote);
        int columns = filled.Length - (hasNote ? 1 : 0);
        double gap = 28 * scale, track = (width + gap) / columns;
        double mid = top + height / 2.0 - (hasNote ? 34 * scale : 0);
        for (int i = 0; i < columns; i++)
        {
            double x = left + i * track;
            DrawLine(filled[i].Label, x, mid - 26 * scale, track - gap, true);
            DrawLine(filled[i].Value, x, mid + 26 * scale, track - gap, false);
        }
        if (hasNote)
        {
            double y = mid + 106 * scale;
            double labelWidth = DrawLine(filled[^1].Label, left, y, width, true) + 16 * scale;
            DrawLine(filled[^1].Value, left + labelWidth, y, width - labelWidth, false);
        }

        double DrawLine(string value, double x, double y, double available, bool label)
        {
            var text = new FormattedText(value.Trim().ReplaceLineEndings(" "),
                System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(RecordFace, FontStyle.Normal, label ? FontWeight.Medium : FontWeight.Bold),
                35 * scale, label ? theme.BarLabel : theme.BarValue);
            text.MaxTextHeight = text.Height;
            text.MaxTextWidth = available;
            text.Trimming = TextTrimming.CharacterEllipsis;
            ctx.DrawText(text, new Point(x, y - text.Height / 2));
            return text.Width;
        }
    }

    private static void DrawCellAnnotations(DrawingContext ctx, Metrics m, ContactSheet.Layout l,
                                            double gridX, double gridY, SheetTheme theme)
    {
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
            double h = m.Hairline / 2;
            ctx.DrawRectangle(null, pen, new Rect(x - h, y - h, cell.Width + m.Hairline,
                                                  cell.Height + m.Hairline));

            // Frame numbers are 1-based, like the edge printing on a roll.
            string label = (i + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
            FormattedText num = Text(label, m.NumberSize, theme.FrameNumber, FontWeight.Medium);
            double band = i / l.Cols == l.Rows - 1 ? m.NumberBand : l.GapY;
            ctx.DrawText(num, new Point(x, y + cell.Height + (band - num.Height) / 2));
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
        public readonly double Margin, Hairline, GapX, GapYExtra, NumberSize, NumberGap;

        private Metrics(double s)
        {
            Margin = Math.Max(1, Math.Round(SheetDesign.PaperInset * s));
            Hairline = Math.Max(1, Math.Round(2 * s));
            GapX = Math.Round(SheetDesign.SpacingUnit * s);
            // Row gap = column gap plus the band the frame number sits in.
            GapYExtra = Math.Round(18 * s);
            NumberSize = 19 * s;
            NumberGap = Math.Round(4 * s);
        }

        public int GapXi => (int)GapX;
        public int GapYi => (int)(GapX + GapYExtra);

        // The last row needs the same label clearance as the inter-row bands. Include font
        // line-height rather than just em size, so CJK/fallback font metrics cannot hit the footer.
        public int NumberBand => (int)Math.Ceiling(NumberGap + NumberSize * 1.5);

        public static Metrics Of(int width) => new(width / RefWidth);
    }
}
