using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.Services;

/// <summary>
/// A fixed-height lab record. Editing the roll changes only the ink inside this bar.
/// </summary>
public static class SheetInfoBar
{
    private const double RefWidth = SheetDesign.ReferenceWidth;

    // A restrained CJK serif gives the lab record an archival/editorial voice while keeping
    // Chinese, Latin letters and numerals in one family rather than mixing per-glyph fallbacks.
    private static readonly FontFamily Face =
        new("Noto Serif SC, Source Han Serif SC, Songti SC, SimSun, serif");
    private static readonly Typeface ProvenanceTypeface = new(
        new FontFamily("Bahnschrift, DIN Alternate, Avenir Next Condensed, Inter, sans-serif"),
        FontStyle.Normal, FontWeight.SemiBold, FontStretch.SemiCondensed);

    private static ImageBrush? _wordmark;

    public static int HeightFor(int width) => (int)Math.Round(248 * width / RefWidth);

    public static RenderTargetBitmap Render(RollNotes n, int width, SheetTheme theme,
                                            int frameCount = 0, string? gridSummary = null)
    {
        var rtb = new RenderTargetBitmap(new PixelSize(width, HeightFor(width)), new Vector(96, 96));
        using (DrawingContext ctx = rtb.CreateDrawingContext())
            Draw(ctx, n, width, 0, theme, frameCount, gridSummary);
        return rtb;
    }

    private readonly record struct Field(string Label, string Value);

    public static void Draw(DrawingContext ctx, RollNotes n, int width, double top, SheetTheme theme,
                            int frameCount = 0, string? gridSummary = null)
    {
        double s = width / RefWidth;
        int height = HeightFor(width);
        var bounds = new Rect(0, top, width, height);
        // LCD subpixel antialiasing would bake coloured fringes into the print.
        using var ink = ctx.PushRenderOptions(new RenderOptions { TextRenderingMode = TextRenderingMode.Antialias });
        using var clip = ctx.PushClip(bounds);
        // Cover the same integer rectangle on every edit, including the last scanline.
        ctx.FillRectangle(theme.BarBg, bounds);
        double rule = Math.Max(1, Math.Round(2 * s));
        ctx.FillRectangle(theme.Rule, new Rect(0, top, width, rule));

        Field[][] rows =
        [
            Filled(new(Loc.T("卷号"), n.RollNumber), new(Loc.T("胶卷"), n.FilmStock),
                   new(Loc.T("画幅"), n.Format)),
            Filled(new(Loc.T("相机"), n.CameraBody), new("ISO / EI", n.FilmIso), new(Loc.T("日期"), n.DevDate)),
            Filled(new(Loc.T("冲洗店"), n.DevLab), new(Loc.T("工艺"), n.DevProcess), new(Loc.T("地点"), n.Location)),
        ];
        rows = rows.Where(row => row.Length > 0).ToArray();
        bool hasNote = !string.IsNullOrWhiteSpace(n.RollNote);
        int count = rows.Sum(row => row.Length) + (hasNote ? 1 : 0);
        string spec = string.Join("  ·  ", new[] { frameCount > 0 ? $"{frameCount} EXP" : null, gridSummary }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        double mid = top + height / 2.0;
        double pad = SheetDesign.PaperInset * s;
        double divider = 456 * s;
        double left = divider + 40 * s;
        double available = width - left - pad;
        DrawBrandLockup(ctx, theme, count == 0 ? width / 2.0 : divider / 2, mid, s, spec);
        if (count == 0) return;
        ctx.FillRectangle(theme.Rule, new Rect(divider, top + 36 * s, rule, 176 * s));

        const double gap = 32;
        double noteOffset = 0;
        if (count <= 4)
        {
            double track = (available + gap * s) / Math.Max(1, count - (hasNote ? 1 : 0));
            double center = mid - (hasNote ? 35 * s : 0);
            int col = 0;
            foreach (var field in rows.SelectMany(row => row))
            {
                double x = left + col++ * track;
                Line(ctx, Label(field, s, theme), x, center - 25 * s, track - gap * s);
                Line(ctx, Value(field.Value, 36 * s, theme), x, center + 21 * s, track - gap * s);
            }
        }
        else
        {
            // Align values under the widest label in each column. A short row's last
            // entry inherits the unused tracks, without reserving any empty fields.
            double track = (available + gap * s) / 3;
            double[] offsets = new double[3];
            foreach (var row in rows)
            for (int i = 0; i < row.Length; i++)
                offsets[i] = Math.Max(offsets[i], Label(row[i], s, theme).Width + 16 * s);

            noteOffset = offsets[0];
            double first = mid - (rows.Length - 1 + (hasNote ? 1 : 0)) * 28 * s;
            for (int r = 0; r < rows.Length; r++)
            for (int i = 0; i < rows[r].Length; i++)
            {
                double x = left + i * track;
                double w = i == rows[r].Length - 1 ? available - i * track : track - gap * s;
                Pair(rows[r][i], x, first + r * 56 * s, w, offsets[i]);
            }
        }
        if (hasNote)
        {
            double y = count == 1 ? mid : mid + (count <= 4 ? 62 : rows.Length * 28) * s;
            var note = new Field(Loc.T("备注"), n.RollNote);
            Pair(note, left, y, available, Math.Max(noteOffset, Label(note, s, theme).Width + 16 * s));
        }

        void Pair(Field field, double x, double y, double w, double offset)
        {
            offset = Math.Min(offset, w * .44);
            Line(ctx, Label(field, s, theme), x, y, offset - 16 * s);
            Line(ctx, Value(field.Value, 31 * s, theme), x + offset, y, w - offset);
        }
    }

    private static Field[] Filled(params Field[] fields) =>
        fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToArray();

    private static FormattedText Label(Field field, double s, SheetTheme theme) =>
        Text(field.Label.ToUpperInvariant(), ProvenanceTypeface, 22 * s, theme.BarLabel);

    private static FormattedText Value(string value, double size, SheetTheme theme) =>
        Text(value.Trim().ReplaceLineEndings(" "), new Typeface(Face, FontStyle.Normal, FontWeight.Bold),
             size, theme.BarValue);

    private static void Line(DrawingContext ctx, FormattedText text, double x, double mid, double width)
    {
        text.MaxTextHeight = text.Height;
        text.MaxTextWidth = width;
        text.Trimming = TextTrimming.CharacterEllipsis;
        ctx.DrawText(text, new Point(x, mid - text.Height / 2));
    }

    private static void DrawBrandLockup(DrawingContext ctx, SheetTheme theme, double center,
                                        double mid, double s, string spec)
    {
        // Use only the original artwork's alpha. The embedded colour ramp would
        // otherwise introduce chroma into the neutral print.
        _wordmark ??= new ImageBrush(new Bitmap(AssetLoader.Open(
            new Uri("avares://OpenRevelare/Assets/branding/contact-sheet-wordmark.png"))));
        double w = 336 * s, h = w / 3;
        const string provenance = "NEGATIVE CONVERSION BY";
        double size = 19 * s, tracking = 1.8 * s;
        double captionW = TrackedWidth(provenance, size, theme.Wordmark, tracking);
        double y = mid - h / 2 + (spec.Length == 0 ? 17 : -2) * s;
        DrawTrackedText(ctx, provenance, center - captionW / 2, y - 28 * s, size, theme.Wordmark, tracking);
        var mark = new Rect(center - w / 2, y, w, h);
        using (ctx.PushOpacityMask(_wordmark, mark))
            ctx.FillRectangle(theme.Wordmark, mark);
        if (spec.Length == 0) return;
        var text = Text(spec, ProvenanceTypeface, 23 * s, theme.BarLabel);
        text.TextAlignment = TextAlignment.Center;
        Line(ctx, text, center - 200 * s, y + h + 25 * s, 400 * s);
    }

    private static FormattedText Text(string s, Typeface typeface, double size, IBrush brush) =>
        new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, size, brush);

    private static double TrackedWidth(string text, double size, IBrush brush, double tracking)
    {
        double width = 0;
        for (int i = 0; i < text.Length; i++)
        {
            width += text[i] == ' '
                ? size * 0.36
                : Text(text[i].ToString(), ProvenanceTypeface, size, brush).Width;
            if (i < text.Length - 1) width += tracking;
        }
        return width;
    }

    private static void DrawTrackedText(DrawingContext ctx, string text, double x, double y,
                                        double size, IBrush brush, double tracking)
    {
        double cursor = x;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == ' ')
                cursor += size * 0.36;
            else
            {
                FormattedText glyph = Text(text[i].ToString(), ProvenanceTypeface, size, brush);
                ctx.DrawText(glyph, new Point(cursor, y));
                cursor += glyph.Width;
            }
            if (i < text.Length - 1) cursor += tracking;
        }
    }
}
