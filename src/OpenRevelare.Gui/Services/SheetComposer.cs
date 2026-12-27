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
    // a different number of strips. Only raster dimensions use the requested maxLong.
    private const int LayoutReferenceSize = (int)RefWidth;

    private static readonly FontFamily Face =
        new("JetBrains Mono, Consolas, Menlo, monospace");

    public sealed record Options
    {
        public SheetTemplate Template { get; init; } = SheetTemplate.ClassicArchival;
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
    /// rows. On cut film, count only the occupied portion of the final strip.
    /// </summary>
    public static ContactSheet.Layout Plan(IReadOnlyList<ImageBuffer> thumbs, int maxLong, Options opt)
    {
        return PlanAt(thumbs, maxLong, ChooseColumns(thumbs, opt), opt.Template);
    }

    private static ContactSheet.Layout PlanAt(IReadOnlyList<ImageBuffer> thumbs, int maxLong, int cols, SheetTemplate template)
    {
        Metrics m = Metrics.Of(maxLong, template);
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
            ContactSheet.Layout l = PlanAt(thumbs, LayoutReferenceSize, cols, opt.Template);
            (int padX, int padY) = PadFor(l, opt);
            PixelSize page = Measure(l, opt.Template, padX, padY).Size;
            // A cut strip stops after its last exposure. Avoid crediting empty paper beside
            // it as film, which can otherwise leave a single frame on a 36-exposure roll.
            double area = (double)l.Width * l.Height;
            if (opt.Template == SheetTemplate.DarkroomStrip && n % cols != 0)
            {
                var last = l.Frame(n - 1);
                int rowTop = l.RowBottom(l.Rows - 2) + l.GapY;
                area -= (double)(l.Width - last.X - last.Width) * (l.Height - rowTop);
            }
            double coverage = area / ((double)page.Width * page.Height);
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
        PixelSize bare = Measure(l, opt.Template, 0, 0).Size;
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
            PixelSize p = Measure(l, opt.Template, widen ? pad : 0, widen ? 0 : pad).Size;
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
            PixelSize page = SizeOf(PlanAt(thumbs, limit, cols, opt.Template), opt);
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

    private static Page Measure(ContactSheet.Layout l, SheetTemplate template, int padX, int padY)
    {
        Metrics m = Metrics.Of(l.Width, template);
        int x = m.Margin + padX;
        int width = l.Width + 2 * x;
        int footer = template switch
        {
            SheetTemplate.DarkroomStrip => (int)Math.Round(SheetInfoBar.HeightFor(width) * .45),
            SheetTemplate.GalleryEditorial => (int)Math.Round(210 * width / RefWidth),
            _ => SheetInfoBar.HeightFor(width),
        };
        int y = m.Margin + padY + m.Header + m.Rebate;
        int height = y + l.Height + m.NumberBand + m.Margin + padY + footer;
        return new Page(new PixelSize(width, height), x, y, footer, m);
    }

    private static Page Fit(ContactSheet.Layout layout, Options opt)
    {
        var (padX, padY) = PadFor(layout, opt);
        return Measure(layout, opt.Template, padX, padY);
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
        if (opt.Template == SheetTemplate.DarkroomStrip)
        {
            // The strip is continuous even behind mixed-height frames. Copy just the actual
            // frame rectangles at 1:1, leaving the dark base visible in every gap.
            DrawStrips(ctx, l, page, opt.Theme, notes, metadataOnly: false);
            for (int i = 0; i < l.Count; i++)
            {
                var c = l.Frame(i);
                ctx.DrawImage(bitmap, new Rect(c.X, c.Y, c.Width, c.Height),
                    new Rect(page.X + c.X, page.Y + c.Y, c.Width, c.Height));
            }
        }
        else
        {
            ctx.DrawImage(bitmap, new Rect(page.X, page.Y, l.Width, l.Height));
            DrawCellAnnotations(ctx, page.Metrics, l, page.X, page.Y, opt.Theme);
        }
        DrawMetadata(ctx, page, l, notes, opt);
        return rtb;
    }

    internal static void RedrawMetadata(RenderTargetBitmap bitmap, ContactSheet.Layout layout,
                                        RollNotes notes, Options opt)
    {
        using var ctx = bitmap.CreateDrawingContext(clear: false);
        Page page = Fit(layout, opt);
        // The classic bar's fractional lower edge must blend against clean paper on each pass.
        if (opt.Template == SheetTemplate.ClassicArchival)
            ctx.FillRectangle(opt.Theme.Paper, new Rect(0, page.Size.Height - page.Footer,
                                                        page.Size.Width, page.Footer));
        if (opt.Template == SheetTemplate.DarkroomStrip)
            DrawStrips(ctx, layout, page, opt.Theme, notes, metadataOnly: true);
        DrawMetadata(ctx, page, layout, notes, opt);
    }

    private static readonly FontFamily RecordFace = new("Noto Serif SC, Source Han Serif SC, Songti SC, SimSun, serif");

    private static string JoinFields(params string[] fields) =>
        string.Join("  ·  ", fields.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()));

    private static void Print(DrawingContext ctx, string value, FontFamily face, IBrush ink,
                              double size, double left, double midY, double width,
                              TextAlignment align = TextAlignment.Left, FontStyle style = FontStyle.Normal)
    {
        if (string.IsNullOrWhiteSpace(value) || width <= 0) return;
        var text = new FormattedText(value.Trim().ReplaceLineEndings(" "),
            System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(face, style), size, ink);
        text.MaxTextHeight = text.Height;
        text.MaxTextWidth = width;
        text.Trimming = TextTrimming.CharacterEllipsis;
        text.TextAlignment = align;
        ctx.DrawText(text, new Point(left, midY - text.Height / 2));
    }

    private static void DrawStrips(DrawingContext ctx, ContactSheet.Layout l, Page page,
                                   SheetTheme theme, RollNotes notes, bool metadataOnly)
    {
        var film = new SolidColorBrush(Color.Parse(theme == SheetTheme.Light ? "#161616" : "#0E0E0E"));
        var amber = new SolidColorBrush(Color.Parse("#C4A277"));
        string stamp = JoinFields(notes.FilmStock, Iso(notes));
        int band = page.Metrics.Rebate;
        double em = band * .41;
        int tail = Math.Max(1, page.Metrics.Margin / 2);
        for (int row = 0; row < l.Rows; row++)
        {
            int first = row * l.Cols, end = Math.Min(l.Count, first + l.Cols);
            var last = l.Frame(end - 1);
            int left = page.X + l.Frame(first).X - tail;
            int right = page.X + last.X + last.Width + tail;
            int top = page.Y + (row == 0 ? 0 : l.RowBottom(row - 1) + l.GapY) - band;
            int bottom = page.Y + l.RowBottom(row);
            // Metadata edits only replace the upper edge. The perforations share its fill.
            ctx.FillRectangle(film, new Rect(left, top, right - left,
                metadataOnly ? band : bottom + band - top));
            int holes = Math.Max(1, (int)Math.Round((right - left) / (1.15 * band)));
            double pitch = (double)(right - left) / holes;
            double w = pitch * .32, h = band * .26;
            float radius = (float)(h * .21);
            for (int i = 0; i < holes; i++)
            {
                double x = left + (i + .5) * pitch - w / 2;
                ctx.FillRectangle(theme.Paper, new Rect(x, top + band * .1, w, h), radius);
                if (!metadataOnly)
                    ctx.FillRectangle(theme.Paper, new Rect(x, bottom + band * .64, w, h), radius);
            }
            using (ctx.PushClip(new Rect(left, top, right - left, band)))
            {
                Print(ctx, JoinFields($"STRIP {row + 1:D2}", stamp), Face, amber, em,
                      left + tail, top + band * .68, right - left - 2 * tail);
            }
            if (metadataOnly) continue;
            using var clip = ctx.PushClip(new Rect(left, bottom, right - left, band));
            for (int i = first; i < end; i++)
            {
                var cell = l.Frame(i);
                Print(ctx, $"{i + 1:D2}A", Face, amber, em, page.X + cell.X,
                      bottom + band * .32, cell.Width);
            }
        }
    }

    private static string Iso(RollNotes notes) => string.IsNullOrWhiteSpace(notes.FilmIso)
        ? "" : $"ISO {notes.FilmIso.Trim()}";

    private static void DrawMetadata(DrawingContext ctx, Page page, ContactSheet.Layout l,
                                     RollNotes notes, Options opt)
    {
        SheetTheme theme = opt.Theme;
        if (opt.Template == SheetTemplate.ClassicArchival)
        {
            DrawFooter(ctx, page.Size, notes, theme);
            return;
        }

        int left = page.X, width = l.Width;
        double s = width / RefWidth;
        int header = page.Y - page.Metrics.Rebate - page.Metrics.Header;
        int footer = page.Size.Height - page.Footer;
        ctx.FillRectangle(theme.Paper, new Rect(0, header, page.Size.Width, page.Metrics.Header));
        ctx.FillRectangle(theme.Paper, new Rect(0, footer, page.Size.Width, page.Footer));
        ctx.FillRectangle(theme.Rule, new Rect(left, header + Math.Round(page.Metrics.Header * .72),
                                              width, Math.Max(1, Math.Round(s))));
        double y = header + page.Metrics.Header * .28;
        string roll = string.IsNullOrWhiteSpace(notes.RollNumber) ? "" : $"ROLL {notes.RollNumber.Trim()}";
        if (opt.Template == SheetTemplate.DarkroomStrip)
        {
            Print(ctx, JoinFields(roll, notes.FilmStock), Face, theme.BarValue, 28 * s,
                  left, y, width * .48);
            Print(ctx, JoinFields(notes.CameraBody, notes.DevDate, notes.DevLab), Face, theme.FrameNumber,
                  23 * s, left + width * .5, y, width * .5, TextAlignment.Right);
            var mark = SheetInfoBar.Wordmark(theme);
            double markW = 242 * s, markH = markW * mark.PixelSize.Height / mark.PixelSize.Width;
            double mid = footer + page.Footer * .41;
            ctx.DrawImage(mark, new Rect(left, mid - markH / 2, markW, markH));
            Print(ctx, JoinFields(notes.DevLab, notes.DevProcess, notes.Location, notes.RollNote),
                  Face, theme.FrameNumber, 24 * s, left + 300 * s, mid, width - 300 * s, TextAlignment.Right);
            return;
        }

        string count = l.Count == 1 ? "01 FRAME" : $"{l.Count:D2} FRAMES";
        Print(ctx, notes.FilmStock, RecordFace, theme.BarValue, 41 * s, left, y, width * .63);
        Print(ctx, JoinFields(roll, count), Face, theme.FrameNumber, 22 * s,
              left + width * .65, y, width * .35, TextAlignment.Right);

        string camera = JoinFields(notes.CameraBody, notes.FilmStock, Iso(notes));
        string lab = JoinFields(notes.DevLab, notes.DevProcess, notes.DevDate, notes.Location);
        double step = page.Footer / 5.0;
        int lines = new[] { camera, lab, notes.RollNote }.Count(v => !string.IsNullOrWhiteSpace(v));
        double lineY = footer + (.6 + (3 - lines) * .5) * step;
        Center(camera, RecordFace, 32, theme.BarValue);
        Center(lab, Face, 23, theme.FrameNumber);
        Center(notes.RollNote, RecordFace, 25, theme.FrameNumber, FontStyle.Italic);
        Print(ctx, "R E V E L A R E", Face, theme.Wordmark, 18 * s, left, footer + 3.96 * step,
              width, TextAlignment.Center);

        void Center(string value, FontFamily face, double size, IBrush ink, FontStyle style = FontStyle.Normal)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            Print(ctx, value, face, ink, size * s, left, lineY, width, TextAlignment.Center, style);
            lineY += step;
        }
    }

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
        var pen = m.Hairline > 0 ? new Pen(theme.Keyline, m.Hairline) : null;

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
            if (pen is not null)
            {
                double h = m.Hairline / 2.0;
                ctx.DrawRectangle(null, pen, new Rect(x - h, y - h, cell.Width + m.Hairline,
                                                      cell.Height + m.Hairline));
            }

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
        public readonly int Margin, Hairline, Header, Rebate, GapXi, GapYi, NumberBand;
        public readonly double NumberSize;

        private Metrics(double s, SheetTemplate template)
        {
            int Px(double units) => (int)Math.Round(units * s);
            bool gallery = template == SheetTemplate.GalleryEditorial;
            bool strip = template == SheetTemplate.DarkroomStrip;
            Margin = Math.Max(1, Px(SheetDesign.PaperInset * (gallery ? 1.55 : 1)));
            Header = gallery ? Px(108) : strip ? Px(80) : 0;
            Hairline = gallery ? 0 : Math.Max(1, Px(2));
            Rebate = strip ? Math.Max(1, Px(38)) : 0;
            GapXi = Px(gallery ? 20 : SheetDesign.SpacingUnit);
            GapYi = strip ? 2 * Rebate + Px(18) : gallery ? Px(48) : GapXi + Px(18);
            NumberSize = (gallery ? 17 : 19) * s;
            NumberBand = strip ? Rebate : (int)Math.Ceiling(Px(4) + NumberSize * 1.5);
        }

        public static Metrics Of(int width, SheetTemplate template) => new(width / RefWidth, template);
    }
}
