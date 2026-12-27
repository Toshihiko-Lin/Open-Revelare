using System.Numerics;
using static OpenRevelare.Gui.Controls.RigCamera3D;
using SkiaSharp;
using Avalonia.Media.Imaging;
using OpenRevelare.Gui.Services;
using static OpenRevelare.Gui.Controls.DarkroomEnlargerRigMath;
using static OpenRevelare.Gui.Controls.EnlargerHotZone;
using static System.FormattableString;

namespace OpenRevelare.Gui.Controls;
internal sealed class DarkroomEnlargerRigRenderer : IDisposable
{
    readonly SKPaint paint = new()
    {
        IsAntialias = true,
        FilterQuality = SKFilterQuality.Low,
        TextAlign = SKTextAlign.Center,
        SubpixelText = true
    };
    // A repeatable brushed finish. Tile once in instrument space to keep machining marks stable.
    readonly SKShader brush = BrushedMetal();
    static SKShader BrushedMetal()
    {
        using var tile = new SKBitmap(96, 96);
        var rng = new Random(501);
        for (int y = 0; y < 96; y++)
        {
            int value = rng.Next(18);
            for (int x = 0; x < 96; x++)
            {
                int grain = value + rng.Next(12);
                byte level = (byte)(grain > 14 ? 255 : 0);
                tile.SetPixel(x, y, new SKColor(level, level, level, (byte)Math.Abs(grain - 14)));
            }
        }

        tile.SetImmutable();
        return SKShader.CreateBitmap(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
    }

    readonly SKPath path = new();
    readonly SKTypeface face = SKFontManager.Default.MatchCharacter('镜') ?? SKTypeface.FromFamilyName("Arial");
    readonly SKTypeface symbols = SKFontManager.Default.MatchCharacter('⇄') ?? SKTypeface.FromFamilyName("Segoe UI Symbol");
    readonly SKTypeface mono = SKTypeface.FromFamilyName("Consolas");
    readonly SKPathEffect dash = SKPathEffect.CreateDash([3, 2], 0);
    SKCanvas c = null!;
    SKImage? chassis, negative;
    Bitmap? source;
    (int, int, bool) key;
    bool disposed;
    RigFrame s;
    Mechanics k;
    Light light;
    SKColor tint;
    static readonly SKColor Amber = 0xffffc17c;
    const uint White = 0xfff4f5f6;
    static readonly SKColor[] Steel = [0xff121416, 0xff63686b, 0xffb0b5b6, 0xff515659, 0xff282b2e, 0xff161719, 0xff484b4e, 0xff111214];


    public void Dispose()
    {
        lock (paint)
        {
            if (disposed)
                return;
            disposed = true;
            chassis?.Dispose();
            negative?.Dispose();
            source = null;
            paint.Dispose();
            brush.Dispose();
            path.Dispose();
            face.Dispose();
            symbols.Dispose();
            mono.Dispose();
            dash.Dispose();
        }
    }

    internal void Draw(SKCanvas canvas, int width, int height, bool day, RigFrame frame, Bitmap? bitmap = null)
    {
        lock (paint)
        {
            if (disposed || width < 1 || height < 1)
                return;
            s = frame;
            k = Linkage(s.Magnification);
            light = Beam(s);
            static byte Byte(double v) => (byte)Math.Clamp(v * 255, 0, 255);
            tint = new(Byte(light.R), Byte(light.G), Byte(light.B));
            var fit = Fit(width, height);
            void Stage()
            {
                c.Translate((float)fit.X, (float)fit.Y);
                c.Scale((float)fit.Scale);
                c.Translate(18, 40);
            }

            if (chassis == null || key != (width, height, day))
            {
                using var surface = SKSurface.Create(new SKImageInfo(width, height));
                c = surface.Canvas;
                Backdrop(width, height, day);
                Stage();
                new RigScene(s, this, default).Chassis();
                chassis?.Dispose();
                chassis = surface.Snapshot();
                key = (width, height, day);
            }

            if (negative == null || source != bitmap)
            {
                var next = Negative(bitmap);
                negative?.Dispose();
                negative = next;
                source = bitmap;
            }

            c = canvas;
            using var restore = new SKAutoCanvasRestore(c);
            c.ClipRect(SKRect.Create(width, height));
            c.DrawImage(chassis, 0, 0);
            Stage();
            new RigScene(s, this, default).MovingParts();
            Labels();
        }
    }

    static SKImage Negative(Bitmap? bmp)
    {
        if (bmp != null)
        {
            var size = bmp.PixelSize;
            using var pixels = new SKBitmap(size.Width, size.Height, bmp.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888, SKAlphaType.Premul);
            bmp.CopyPixels(new Avalonia.PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
            // Pre-filter each axis separately before projecting onto the shallow easel plane.
            // Isotropic mipmaps at this angle discard most horizontal detail.
            if (size.Width > 480 || size.Height > 400)
            {
                double ratio = Math.Min(480d / size.Width, 400d / size.Height);
                using var reduced = pixels.Resize(new SKImageInfo(Math.Max(1, (int)(size.Width * ratio)), Math.Max(1, (int)(size.Height * ratio * .4))), SKFilterQuality.Medium);
                reduced.SetImmutable();
                return SKImage.FromBitmap(reduced);
            }

            pixels.SetImmutable();
            return SKImage.FromBitmap(pixels);
        }

        using var film = new SKBitmap(240, 160);
        var random = new Random(217);
        for (int x = 0; x < 240; x++)
        {
            int ridge = (int)(85 + 16 * Math.Sin(x * .047) + 5 * Math.Cos(x * .14) + random.Next(4));
            for (int y = 0; y < 160; y++)
            {
                int d = random.Next(13) + (y < ridge ? y / 2 : y < ridge + 19 ? 89 : 60 + (int)(18 * Math.Sin(y * 1.3 + x * .02)));
                if ((x - 62) * (x - 62) + (y - 43) * (y - 43) < 170)
                    d = 0;
                film.SetPixel(x, y, new((byte)(131 + d), (byte)(51 + d), (byte)(27 + d * .72)));
            }
        }

        film.SetImmutable();
        return SKImage.FromBitmap(film);
    }

    SKPaint Ink(SKColor color, float stroke = 0)
    {
        paint.Color = color;
        paint.Style = stroke == 0 ? SKPaintStyle.Fill : SKPaintStyle.Stroke;
        paint.StrokeWidth = stroke;
        return paint;
    }

    void Box(float x, float y, float w, float h, SKColor color, float r = 0, float stroke = 0) => c.DrawRoundRect(SKRect.Create(x, y, w, h), r, r, Ink(color, stroke));
    void Oval(float x, float y, float w, float h, SKColor color, float stroke = 0) => c.DrawOval(x, y, w, h, Ink(color, stroke));
    void Line(float x, float y, float u, float v, SKColor color, float stroke = 1) => c.DrawLine(x, y, u, v, Ink(color, stroke));
    void Text(string text, float x, float y, float size, SKColor color, bool label = false, float limit = 200)
    {
        paint.Typeface = label ? face : mono;
        paint.TextSize = size;
        Ink(color);
        if (label)
            paint.TextSize *= Math.Min(1, limit / paint.MeasureText(text));
        int arrow = text.IndexOfAny(['⇄', '↕']);
        if (arrow < 0)
        {
            c.DrawText(text, x, y, paint);
            return;
        }

        string left = text[..arrow], right = text[(arrow + 1)..];
        float a = paint.MeasureText(left), b = paint.MeasureText(right), middle = x + (a - b) / 2;
        c.DrawText(left, middle - 7 - a / 2, y, paint);
        c.DrawText(right, middle + 7 + b / 2, y, paint);
        if (text[arrow] == '↕')
        {
            Line(middle, y - 9, middle, y + 1, color);
            for (int i = -1; i <= 1; i += 2)
            {
                Line(middle, y - 9, middle + i * 3, y - 6, color);
                Line(middle, y + 1, middle + i * 3, y - 2, color);
            }

            return;
        }

        paint.Typeface = symbols;
        c.DrawText(text[arrow].ToString(), middle, y, paint);
    }

    void Gradient(float x, float y, float w, float h, SKColor[] colors)
    {
        using var shader = SKShader.CreateLinearGradient(new(x, y), new(x + w, y + h), colors, null, SKShaderTileMode.Clamp);
        paint.Shader = shader;
    }

    void Flat() => paint.Shader = null;
    internal void Glow(float x, float y, float w, float h, SKColor color)
    {
        c.Save();
        c.Translate(x, y);
        c.Scale(w, h);
        using var shader = SKShader.CreateRadialGradient(new(0, 0), 1, new SKColor[] { color, color.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
        paint.Shader = shader;
        Oval(0, 0, 1, 1, White);
        Flat();
        c.Restore();
    }

    void Backdrop(int w, int h, bool day)
    {
        Gradient(0, 0, 0, h, day ? [0xffcecece, 0xfff2f2f2, 0xffd7d7d7] : [0xff141414, 0xff242424, 0xff141414]);
        Box(0, 0, w, h, White);
        Flat();
        Glow(w * .46f, h * .43f, w * .55f, h * .55f, 0x10ffffff);
    }

    readonly SKPoint[] cap = new SKPoint[32], wall = new SKPoint[34];
    SKPath Shape(ReadOnlySpan<SKPoint> points)
    {
        path.Rewind();
        if (points.Length is 32 or 34)
        {
            var buffer = points.Length == 32 ? cap : wall;
            points.CopyTo(buffer);
            path.AddPoly(buffer, true);
            return path;
        }
        path.MoveTo(points[0]);
        for (int i = 1; i < points.Length; i++) path.LineTo(points[i]);
        path.Close();
        return path;
    }

    internal void Face(ReadOnlySpan<SKPoint> points, SKColor color, EnlargerHotZone zone, bool brushed = false)
    {
        c.DrawPath(Shape(points), Ink(color));
        if (brushed)
        {
            paint.Shader = brush;
            c.DrawPath(path, Ink(White));
            Flat();
        }
        if (zone != None && zone == s.Hover) c.DrawPath(path, Ink(0x30ffba69));
    }

    internal void Metal(SKPoint a, SKPoint b) => Gradient(a.X, a.Y, b.X - a.X, b.Y - a.Y, Steel);
    internal void EndMetal() => Flat();
    internal void Stroke(SKPoint a, SKPoint b, SKColor color, float width) => c.DrawLine(a, b, Ink(color, width));
    internal void Footprint(ReadOnlySpan<SKPoint> points)
    {
        paint.PathEffect = dash;
        c.DrawPath(Shape(points), Ink(Amber, 1));
        paint.PathEffect = null;
    }

    internal void Engrave(Vector3 p, string value, float size, SKColor color)
    {
        var a = Project(p); var b = Project(p + Vector3.UnitX * 20);
        c.Save();
        c.Translate(a.X, a.Y);
        c.RotateRadians(MathF.Atan2(b.Y - a.Y, b.X - a.X));
        Text(value, 0, 0, size, color);
        c.Restore();
    }

    internal void Print()
    {
        var image = negative!;
        float aspect = source is null ? (float)image.Width / image.Height : (float)source.PixelSize.Width / source.PixelSize.Height;
        float w = Math.Min(244, 174 * aspect), h = w / aspect;
        var (x, y, cw, ch) = CropRect(s.Magnification, s.OffsetX, s.OffsetY);
        var paper = SKRect.Create(-w / 2, -h / 2, w, h);
        var plane = ProjectPlaneHomography(EaselCenter, Vector3.UnitX, Vector3.UnitZ);
        c.Save();
        c.Concat(ref plane);
        if (s.Magnification > 1.001)
        {
            c.Save();
            c.ClipRect(new(-230, -210, 230, 210));
            c.ClipRect(new(-148, -111, 148, 111), SKClipOperation.Difference);
            c.ClipRect(new(117, -205, 220, -98), SKClipOperation.Difference);
            c.DrawImage(image, SKRect.Create((float)(-w / 2 - w * x / cw), (float)(-h / 2 - h * y / ch), (float)(w / cw), (float)(h / ch)), Ink(SKColors.White.WithAlpha((byte)(48 * s.Dip))));
            c.Restore();
        }
        c.DrawImage(image, SKRect.Create((float)x * image.Width, (float)y * image.Height, (float)cw * image.Width, (float)ch * image.Height), paper, Ink(White));
        c.DrawRect(paper, Ink(new SKColor(0, 0, 0, (byte)(240 * (1 - s.Dip)))));
        c.Restore();
    }

    internal void BeamCone()
    {
        var p = Project(new(0, k.LensY - 70, 0));
        var a = Project(new(-122, 0, 86)); var b = Project(new(122, 0, -86));
        var color = s.Safe > 0 ? new SKColor(248, (byte)(tint.Green * (1 - s.Safe)), (byte)(tint.Blue * (1 - s.Safe))) : tint;
        var alpha = (byte)(65 * light.Power * s.Dip);
        Gradient(p.X, p.Y, 0, a.Y - p.Y, [color.WithAlpha(alpha), color.WithAlpha(9)]);
        Face([Project(new(-17, k.LensY - 70, 0)), a, Project(new(122, 0, 86)), b, Project(new(17, k.LensY - 70, 0))], White, None);
        Flat();
    }

    string Grade => s.Grade switch
    {
        0 => "00",
        .5 => "00/0",
        _ => Invariant($"{s.Grade - 1:0.#}")
    };

    internal static string Tr(string zh, string en) => Loc.Current == "en" ? en : Loc.T(zh);
    void Tag(EnlargerHotZone zone, string text, Vector3 target, bool active = false)
    {
        var (x, y, w) = Badge(zone, k, s.Picked);
        bool hot = active || zone != None && s.Hover == zone;
        var p = Project(target);
        Line(p.X, p.Y, Math.Clamp(p.X, x + 5, x + w - 5), y + 11, hot ? Amber : 0xff929ba3, .85f);
        Oval(p.X, p.Y, 1.65f, 1.65f, hot ? Amber : White);
        Box(x, y, w, 22, 0xf516191c, 5);
        Box(x, y, w, 22, hot ? Amber : 0xff535961, 5, 1);
        Text(text, x + w / 2, y + 15, 11, hot ? Amber : White, true, w - 10);
    }

    void Labels()
    {
        bool mg = s.Mode == EnlargerHeadMode.CondenserMultigrade;
        bool led = s.Mode == EnlargerHeadMode.AdditiveRgbLed;
        Tag(mg ? MultigradeFilter : HeadMode, mg ? Tr("聚光多反差 MG ", "Condenser MG ") + Grade : led ? Tr("冷光 RGB ⇄ YMC", "LED RGB ⇄ YMC") : Tr("二向色 YMC ⇄ RGB", "Dichroic YMC ⇄ RGB"), new(-72, k.HeadSeat + (mg ? 59 : led ? 34 : 109), mg ? 69 : led ? 66 : 70));
        Tag(LiftCarriage, Tr("↕ 放大裁切 ", "↕ Crop ") + Invariant($"{s.Magnification:F2}×"), Wheel(k), s.Magnification > 1.001);
        Tag(RubySafeFilter, Tr("红滤片", "Ruby filter"), k.Ruby(s.Safe) + new Vector3(32, 0, 0), s.Safe > .5);
        Tag(FocusingLoupe, s.Picked ? Tr("对焦镜 · 使用中", "Loupe · in use") : Tr("对焦镜", "Loupe"), LoupeBase + new Vector3(29, s.Picked ? 35 : 7, 48), s.Picked);
        if (s.Flash > 0) Tag(None, Tr("预闪 ", "Preflash ") + Invariant($"{s.Flash:F1}%"), new(-24, k.LensY - 72, 0));
    }
}
