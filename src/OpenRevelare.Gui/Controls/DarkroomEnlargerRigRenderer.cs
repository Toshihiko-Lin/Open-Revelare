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
    SKCanvas c = null !;
    SKImage? chassis, negative;
    Bitmap? source;
    (int, int, bool) key;
    bool disposed;
    RigFrame s;
    Mechanics k;
    Light light;
    SKColor tint;
    static readonly SKColor Amber = 0xffffc17c;
    const uint Black = 0xff090a0b, Edge = 0x88ffffff, White = 0xfff4f5f6;
    static readonly SKColor[] Steel = [0xff121416, 0xff63686b, 0xffb0b5b6, 0xff515659, 0xff282b2e, 0xff161719, 0xff484b4e, 0xff111214];
    static readonly SKColor[] Cast = [0xff878b8d, 0xff55595c, 0xff35383b, 0xff212325, 0xff121315];
    static readonly SKColor[] Opal = [0xff888e91, 0xfffaf8ed, 0xffdad9d1, 0xff888986];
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
                Chassis();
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
            Easel();
            Cone();
            c.Save();
            c.Translate(0, k.Lift);
            Carriage();
            switch (s.Mode)
            {
                case EnlargerHeadMode.DichroicYmc:
                    Dichroic();
                    break;
                case EnlargerHeadMode.AdditiveRgbLed:
                    Led();
                    break;
                default:
                    Condenser();
                    break;
            }

            Carrier();
            Lens();
            c.Restore();
            Ruby();
            Loupe();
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
    SKPath Shape(ReadOnlySpan<float> xy)
    {
        path.Rewind();
        path.MoveTo(xy[0], xy[1]);
        for (int i = 2; i < xy.Length; i += 2)
            path.LineTo(xy[i], xy[i + 1]);
        path.Close();
        return path;
    }

    void Poly(SKColor color, ReadOnlySpan<float> points, float stroke = 0) => c.DrawPath(Shape(points), Ink(color, stroke));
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
    void Plate(float x, float y, float w, float h, SKColor[]? colors = null)
    {
        if (colors == null)
            Gradient(x, y, w, 0, Steel);
        else
            Gradient(x, y, 0, h, colors);
        Box(x, y, w, h, White, 1);
        Flat();
        if (w >= 20 && h >= 8)
        {
            paint.Shader = brush;
            Box(x, y, w, h, White, 1);
            Flat();
        }

        Line(x + 1, y + .5f, x + w - 1, y + .5f, Edge);
        Line(x, y + h - .5f, x + w, y + h - .5f, 0xb0000000);
    }

    void Glow(float x, float y, float w, float h, SKColor color)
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

    void Bolt(float x, float y, float r = 2.4f)
    {
        Oval(x, y + .5f, r + .7f, r + .7f, Black);
        Gradient(x - r, y - r, r * 2, r * 2, Opal);
        Oval(x, y, r, r, White);
        Flat();
        Line(x - r * .65f, y + r * .4f, x + r * .65f, y - r * .4f, Black);
    }

    void Knurl(float x, float y, float w, float h, float step = 2)
    {
        for (float i = x + 1; i < x + w - 1; i += step)
        {
            Line(i, y, i, y + h, 0x99000000, .9f);
            Line(i + .8f, y, i + .8f, y + h, 0x45ffffff, .45f);
        }
    }

    void Wheel(float x, float y, float r, int teeth)
    {
        Oval(x + 1, y + 2, r + 1, r + 1, 0x99000000);
        Gradient(x - r, y - r, 2 * r, 2 * r, Steel);
        Oval(x, y, r, r, White);
        Flat();
        for (int i = 0; i < teeth; i++)
        {
            float a = i * MathF.Tau / teeth, dx = MathF.Cos(a), dy = MathF.Sin(a);
            Line(x + dx * (r - 3), y + dy * (r - 3), x + dx * r, y + dy * r, 0xcb080808);
        }

        Oval(x, y, r - 3, r - 3, Black);
        Oval(x, y, r - 4, r - 4, 0xff323437);
        Oval(x, y, r - 5, r - 5, 0xff181a1c);
        Bolt(x, y, 3);
    }

    void Backdrop(int w, int h, bool day)
    {
        Gradient(0, 0, 0, h, day ? [0xffcecece, 0xfff2f2f2, 0xffd7d7d7] : [0xff141414, 0xff242424, 0xff141414]);
        Box(0, 0, w, h, White);
        Flat();
        Glow(w * .46f, h * .43f, w * .55f, h * .55f, 0x10ffffff);
    }

    void Chassis()
    {
        for (int i = 0; i < 15; i++)
            Line(-18, 261 + i * 8, 362, 261 + i * 8, 0x09777777);
        for (int i = -8; i <= 8; i++)
            Line(170 + i * 12, 261, 170 + i * 54, 372, 0x10777777);
        Glow(169, 320, 177, 24, 0xdf000000);
        Poly(Black, [25, 299, 309, 313, 309, 324, 64, 334, 25, 319]);
        Gradient(0, 314, 0, 20, Cast);
        Poly(White, [64, 322, 309, 313, 309, 322, 64, 332]);
        Flat();
        Gradient(0, 276, 0, 52, Cast);
        Poly(White, [25, 299, 67, 276, 270, 280, 309, 313, 64, 322]);
        Flat();
        Line(25, 299, 64, 322, Edge);
        Line(64, 322, 309, 313, Edge);
        Line(65, 324, 308, 315, Black);
        Bolt(48, 301, 3);
        Bolt(287, 309, 3);
        Glow(261, 287, 67, 13, 0xcc000000);
        Plate(249, 0, 41, 282);
        Box(255, 0, 25, 280, 0xff242628);
        Box(281, 0, 8, 280, Black);
        for (int i = 0; i <= 60; i++)
        {
            float y = 25 + i * 4.08f;
            Line(256, y, i % 5 == 0 ? 263 : 259, y, 0xffeeeeee, .75f);
            Box(282, y, 6, 2.6f, 0xff686a6b);
            Line(282, y, 288, y, Edge, .7f);
            if (i % 10 == 0)
                Text((650 - i * 10).ToString(), 271, y + 3, 8, White);
        }

        Text("mm", 269, 278, 7, White);
        Plate(242, 278, 55, 14, Cast);
        for (int i = 0; i < 2; i++)
        {
            int x = 245 + 49 * i, d = i == 0 ? 1 : -1;
            Poly(0xff85888a, [x, 278, x + d * 6, 255, x + d * 9, 255, x + d * 9, 279]);
            Line(x, 278, x + d * 6, 255, Edge);
            Bolt(x + 3 * d, 285, 3);
        }

        Plate(237, -17, 53, 28, Cast);
        Wheel(261, -4, 22, 52);
        Gradient(248, -17, 26, 20, Steel);
        Oval(261, -4, 13, 13, White);
        Flat();
        Bolt(261, -4, 5);
    }

    void Easel()
    {
        Glow(165, 308, 124, 19, 0xcc000000);
        Poly(Black, [62, 294, 233, 287, 268, 312, 268, 315, 87, 322, 62, 298]);
        Poly(0xffeeeae1, [73, 295, 230, 289, 257, 310, 94, 317]);
        c.Save();
        c.ClipPath(Shape([25, 299, 67, 276, 270, 280, 309, 313, 64, 322]), antialias: true);
        var plane = new SKMatrix(1, .46f, 166, -.035f, .189f, 303, 0, 0, 1);
        c.Concat(ref plane);
        var image = negative!;
        float aspect = source is null ? (float)image.Width / image.Height : (float)source.PixelSize.Width / source.PixelSize.Height;
        float w = Math.Min(112, 94f * aspect), h = w / aspect;
        var(x, y, cw, ch) = CropRect(s.Magnification, s.OffsetX, s.OffsetY);
        var paper = SKRect.Create(-w / 2, -h / 2, w, h);
        if (s.Magnification > 1.001)
        {
            c.Save();
            c.ClipRect(paper, SKClipOperation.Difference);
            c.DrawImage(image, SKRect.Create((float)(-w / 2 - w * x / cw), (float)(-h / 2 - h * y / ch), (float)(w / cw), (float)(h / ch)), Ink(new SKColor(255, 255, 255, (byte)(56 * s.Dip))));
            c.Restore();
        }

        c.DrawImage(image, SKRect.Create((float)x * image.Width, (float)y * image.Height, (float)cw * image.Width, (float)ch * image.Height), paper, Ink(White));
        c.Restore();
        if (s.Blades)
        {
            Poly(0xff18191a, [62, 294, 233, 287, 239, 291, 73, 298]);
            Poly(0xff18191a, [78, 315, 263, 307, 268, 312, 87, 319]);
            Poly(0xff303134, [62, 294, 73, 298, 100, 315, 87, 319]);
            Poly(0xff292a2b, [226, 288, 233, 287, 268, 312, 254, 310]);
            for (int i = 0; i < 40; i++)
            {
                float a = 75 + i * 3.8f, b = 294 - i * .15f;
                Line(a, b, a, b + (i % 5 == 0 ? 3 : 1.5f), Edge, .6f);
                Line(a + 20, b + 22, a + 20, b + 24, Edge, .5f);
            }

            Plate(81, 291, 28, 4, Cast);
            Plate(194, 286, 28, 4, Cast);
        }

        if (s.Hover == MiniEasel)
            Poly(Amber, [62, 294, 233, 287, 268, 312, 87, 319], 1);
    }

    void Cone()
    {
        float top = 238 + k.Lens, w = k.HalfWidth;
        float coverage = (float)Math.Clamp((s.Safe - .78) / .22, 0, 1);
        byte Mix(byte from, byte to) => (byte)(from + (to - from) * coverage);
        var beam = new SKColor(Mix(tint.Red, 250), Mix(tint.Green, 31), Mix(tint.Blue, 33));
        byte alpha = (byte)(s.Dip * (s.Mode == EnlargerHeadMode.AdditiveRgbLed ? 145 * light.Power : 104));
        paint.BlendMode = SKBlendMode.Screen;
        Gradient(0, top, 0, 312 - top, [beam.WithAlpha(alpha), beam.WithAlpha((byte)(alpha * .32)), beam.WithAlpha((byte)(alpha * .7))]);
        Poly(White, [141, top, 174, top, 166 + w, 308, 166 - w, 312]);
        Flat();
        Glow(166, 303, w, 16, beam.WithAlpha((byte)(alpha * .48)));
        paint.BlendMode = SKBlendMode.SrcOver;
    }

    void Carriage()
    {
        Glow(266, 151, 39, 52, 0x99000000);
        Plate(239, 11 - k.Lift, 8, 98 + k.Lift);
        Poly(0xff45484b, [193, 141, 257, 109, 257, 161, 193, 165]);
        Plate(202, 139, 65, 19, Cast);
        Plate(234, 104, 65, 59);
        Plate(243, 111, 46, 45, Cast);
        Box(247, 117, 27, 32, 0xff25272a, 3);
        Line(249, 148, 272, 148, Edge, .5f);
        for (int i = 0; i < 5; i++)
        {
            Line(251, 123 + i * 5, 270, 123 + i * 5, Black, 1.6f);
            Line(251, 124 + i * 5, 270, 124 + i * 5, 0x55ffffff, .6f);
        }

        for (int x = 240; x <= 294; x += 54)
            for (int y = 110; y <= 157; y += 47)
                Bolt(x, y);
        Wheel(300, 133, 23, 52);
        Oval(300, 133, 4, 4, 0xff181a1c);
        Oval(300, 133, 15, 15, s.Hover == LiftCarriage ? Amber : 0xffc68d50, 2);
        Line(300, 125, 300, 141, Amber, 1.5f);
        for (int i = -1; i <= 1; i += 2)
        {
            Line(296, 133 + i * 4, 300, 133 + i * 8, Amber);
            Line(304, 133 + i * 4, 300, 133 + i * 8, Amber);
        }

        c.Save();
        c.Translate(300, 133);
        c.RotateRadians(k.Crank);
        Plate(13, -3, 17, 6, Cast);
        Gradient(25, 0, 10, 0, Steel);
        Oval(30, 0, 5, 7, White);
        Flat();
        c.Restore();
    }

    void Dichroic()
    {
        Gradient(0, 62, 0, 96, Cast);
        Poly(White, [78, 87, 98, 62, 209, 62, 237, 84, 237, 142, 219, 158, 93, 158, 78, 143]);
        Flat();
        Poly(0x33000000, [209, 62, 237, 84, 237, 142, 219, 158, 218, 86]);
        Line(79, 87, 235, 87, Edge);
        Line(79, 86, 98, 62, Edge);
        paint.Shader = brush;
        Poly(White, [78, 87, 98, 62, 209, 62, 237, 84, 237, 142, 219, 158, 93, 158, 78, 143]);
        Flat();
        Line(218, 87, 218, 145, 0x77ffffff, .8f);
        Line(80, 88, 97, 88, Black);
        Plate(109, 57, 91, 7, Cast);
        Knurl(114, 58, 81, 4, 3);
        for (int i = 0; i < 10; i++)
            for (int x = 84; x <= 220; x += 136)
            {
                float y = 98 + i * 4;
                Line(x, y, x + 10, y - 5, Black, 2);
                Line(x, y + 1, x + 10, y - 4, Edge, .65f);
            }

        Box(99, 89, 116, 63, Black, 3);
        Box(127, 68, 60, 24, Black, 4);
        path.Rewind();
        path.MoveTo(132, 88);
        path.QuadTo(157, 51, 182, 88);
        path.Close();
        Gradient(132, 0, 50, 0, Steel);
        c.DrawPath(path, Ink(White));
        Flat();
        Oval(157, 87, 23, 5, 0xffffce82);
        Glow(157, 86, 32, 22, 0xeeffb333);
        Oval(157, 84, 8, 5, 0xfffffddd);
        Line(152, 83, 162, 83, White, 2);
        Gradient(0, 89, 0, 57, [0xafffe6a1, 0x33fff2bb, tint.WithAlpha(128)]);
        Poly(White, [143, 89, 171, 89, 202, 144, 119, 144]);
        Flat();
        for (int i = 0; i < 3; i++)
        {
            double cc = i == 0 ? s.Yellow : i == 1 ? s.Magenta : s.Cyan;
            float y = 96 + 16 * i, end = 142 + (float)(cc + 100) * .32f;
            SKColor color = i == 0 ? 0xffffd32c : i == 1 ? 0xffec419f : 0xff33ceff;
            Box(103, y - 2, 30, 14, 0xff2b2c2c, 2);
            Text(Invariant($"{"YMC"[i]}{cc:+0;-0;+0}"), 118, y + 8, 9, color);
            Line(135, y - 1, 209, y - 1, 0xff767778);
            Gradient(0, y, 0, 10, [color.WithAlpha(245), color.WithAlpha(133), color.WithAlpha(222)]);
            Box(135, y, end - 135, 10, White);
            Flat();
            Line(end, y, end, y + 10, White, 1.3f);
            Line(135, y + 1, end, y + 1, Edge, .6f);
        }

        Plate(108, 144, 98, 12, Opal);
        Glow(157, 150, 50, 6, tint.WithAlpha(115));
        Bolt(99, 80);
        Bolt(211, 80);
    }

    void Led()
    {
        for (int i = 0; i < 21; i++)
            Plate(87 + i * 7, 99, 5, 16);
        Plate(77, 114, 160, 39, Cast);
        Box(90, 120, 134, 22, Black, 2);
        for (int i = 0; i < 3; i++)
        {
            float x = 94 + i * 43;
            double power = i == 0 ? light.R : i == 1 ? light.G : light.B;
            SKColor color = i == 0 ? 0xffff3427 : i == 1 ? 0xff43ff88 : 0xff448aff;
            Glow(x + 18, 131, 26, 15, color.WithAlpha((byte)(190 * power)));
            for (int j = 0; j < 9; j++)
                for (int r = 0; r < 3; r++)
                {
                    float a = x + j * 4.5f, b = 123 + r * 5;
                    Box(a, b, 3, 3, color.WithAlpha((byte)(35 + 220 * power)), .7f);
                    Oval(a + 1.5f, b + 1.4f, .8f, .8f, new SKColor(255, 255, 255, (byte)(200 * power)));
                }

            Oval(229, 123 + i * 7, 2, 2, color.WithAlpha((byte)(55 + 200 * power)));
        }

        Plate(93, 143, 128, 10, Opal);
        Box(94, 144, 126, 7, tint.WithAlpha(83));
        Plate(106, 152, 102, 5);
        Bolt(83, 131);
    }

    string Grade => s.Grade switch
    {
        0 => "00",
        .5 => "00/0",
        _ => Invariant($"{s.Grade - 1:0.#}")};

    void Condenser()
    {
        Plate(108, 76, 98, 82);
        Gradient(108, 0, 98, 0, Steel);
        Oval(157, 74, 49, 35, White);
        paint.Shader = brush;
        Oval(157, 74, 49, 35, White);
        Flat();
        Glow(140, 54, 26, 15, 0x55ffffff);
        Plate(137, 36, 40, 7);
        Plate(142, 32, 30, 5, Cast);
        Plate(108, 74, 98, 30);
        for (int i = 0; i < 12; i++)
        {
            Box(118 + i * 7, 62, 3, 12, Black, 1);
            Line(121 + i * 7, 63, 121 + i * 7, 73, Edge, .6f);
        }

        Box(133, 79, 48, 25, Black, 6);
        Glow(157, 94, 30, 19, 0xffffad48);
        Oval(157, 93, 12, 8, 0xffffedbd);
        float x = 90 - (float)s.Grade;
        Plate(x + 4, 104, 122, 17, Cast);
        Plate(x, 104, 12, 18);
        Knurl(x, 106, 12, 14);
        Box(x + 28, 107, 78, 11, tint.WithAlpha(170));
        Text("MG  " + Grade, x + 67, 116, 10, White);
        if (s.Hover == MultigradeFilter)
            Box(x, 104, 126, 17, Amber, 2, 1);
        Box(118, 121, 78, 33, Black);
        for (int i = 0; i < 2; i++)
        {
            float y = 130 + i * 15;
            path.Rewind();
            path.MoveTo(121, y);
            path.QuadTo(157, y - 14, 193, y);
            path.QuadTo(157, y + 14, 121, y);
            path.Close();
            Gradient(0, y - 7, 0, 14, [0xffd5ffff, 0xff508496, 0xff162935, 0xff8bbcc9]);
            c.DrawPath(path, Ink(White));
            Flat();
            c.DrawPath(path, Ink(0xffcceaf2, .75f));
            path.Rewind();
            path.MoveTo(129, y - 1);
            path.QuadTo(138, y - 5, 155, y - 5);
            c.DrawPath(path, Ink(White, 1.3f));
        }
    }

    void Carrier()
    {
        float grip = 55 - 36 * (float)s.Slide;
        Plate(grip + 18, 161, 90 - grip, 8, Cast);
        Plate(grip, 157, 27, 17, Opal);
        Knurl(grip + 1, 159, 25, 13, 2.3f);
        Plate(84, 155, 147, 21, Cast);
        Box(104, 159, 60, 8, 0xff1b1c1d, 1);
        Text("OPEN REVELARE", 134, 165, 6, 0xffdcdcdc);
        Line(169, 163, 196, 163, 0xffc88d54, 1.2f);
        Box(84, 160, 4, 11, Black);
        Box(89, 169, 141, 2, Black);
        Line(90, 172, 229, 172, 0x44ffffff);
        Plate(221, 149, 18, 6);
        Bolt(96, 163);
        Bolt(219, 163);
        if (s.Hover == NegativeCarrier)
            Box(grip, 157, 27, 17, Amber, 2, 1);
        Plate(204, 175, 7, 54);
        Plate(198, 193 + k.Shift, 25, 14, Cast);
        Wheel(222, 201 + k.Shift, 12, 28);
        c.Save();
        c.Translate(222, 201 + k.Shift);
        c.RotateRadians(k.Shift * .24f);
        Line(2, 0, 9, 0, Amber, 2);
        c.Restore();
        // Subtract the fixed negative gate and lens board clearance from the object distance.
        float pitch = (k.U - 3.36f) / 11;
        for (int i = 0; i < 11; i++)
        {
            float y = 176 + i * pitch, l = 113 + i * 1.65f, r = 202 - i * 1.65f, b = y + pitch * .43f;
            Poly(0xff080809, [l + 2, y, r - 2, y, r, b, r - 2, y + pitch + .4f, l + 2, y + pitch + .4f, l, b]);
            Gradient(l, 0, r - l, 0, [0xff212225, 0xff68696b, 0xff37383a, 0xff18191b, 0xff414245]);
            Poly(White, [l + 2, y, r - 2, y, r, b, l, b]);
            Flat();
            Line(l, b, r, b, 0x47ffffff, .55f);
        }
    }

    void Lens()
    {
        c.Save();
        c.Translate(0, k.Shift);
        Plate(102, 212, 112, 10);
        Plate(198, 220, 5, 26);
        Plate(111, 218, 92, 15);
        Box(114, 220, 86, 12, 0xc0090b0d, 2);
        Text("2.8 4 5.6 8 11 16", 157, 230, 8.5f, White);
        Oval(157 - (float)s.Exposure * 8, 221, 1.6f, 1.6f, Amber);
        Plate(119, 233, 76, 7);
        Knurl(120, 234, 74, 5, 2.8f);
        Oval(157, 240, 34, 3, Black);
        Gradient(138, 0, 38, 0, [0xff162329, 0xff89bdc0, 0xff19404a, 0xff091219]);
        Oval(157, 240, 19, 2.3f, White);
        Flat();
        Line(143, 239, 153, 239, Edge);
        if (s.Flash > 0)
        {
            float a = (float)s.Flash / 10;
            Glow(157, 252, 34, 12, new SKColor(255, 246, 221, (byte)(153 * a)));
            Oval(157, 252, 26, 4, new SKColor(250, 248, 237, (byte)(220 * a)));
            Oval(157, 251, 25, 3, new SKColor(255, 255, 255, (byte)(185 * a)));
        }

        if (s.Hover == LensAperture)
            Box(111, 218, 92, 21, Amber, 3, 1);
        c.Restore();
    }

    void Ruby()
    {
        var(x, y) = k.Ruby(s.Safe);
        Line(200, 246 + k.Lens, x, y, Black, 4);
        Line(200, 245 + k.Lens, x, y - 1, 0xffa8abad, 2);
        Bolt(200, 246 + k.Lens, 3);
        Gradient(x - 21, 0, 42, 0, Steel);
        Oval(x, y, 20, 6, White, 3);
        Flat();
        Gradient(0, y - 5, 0, 10, [0xee580510, 0xc6eb1428, 0xee540712]);
        Oval(x, y, 18.5f, 5, White);
        Flat();
        path.Rewind();
        path.MoveTo(x - 14, y);
        path.QuadTo(x - 9, y - 4, x + 6, y - 3);
        c.DrawPath(path, Ink(0xbbffc2c5, 1));
        if (s.Hover == RubySafeFilter)
            Oval(x, y, 23, 8, Amber, 1);
    }

    void Loupe()
    {
        c.Save();
        c.Translate(331, 311);
        Glow(2, 3, 30, 9, 0xce000000);
        if (s.Picked)
        {
            paint.PathEffect = dash;
            Poly(Amber, [-23, -4, 7, -10, 24, -2, -6, 6], 1);
            paint.PathEffect = null;
            c.Translate(0, -9);
        }

        if (s.Picked || s.Hover == FocusingLoupe)
        {
            ReadOnlySpan<float> rim = [-23, -8, -11, -23, -4, -21, 4, -37, 2, -41, 7, -54, 13, -55, 26, -48, 22, -33, 18, -30, 13, -12, 24, -6, 24, -2, -6, 6, -23, -4];
            Poly(Amber.WithAlpha(49), rim, 5);
            Poly(Amber, rim, 1.5f);
        }

        Poly(Black, [-23, -8, 24, -6, 24, -2, -6, 6, -23, -4]);
        Gradient(0, -15, 0, 17, Cast);
        Poly(White, [-23, -8, 7, -14, 24, -6, -6, 2]);
        Flat();
        Line(-23, -8, -6, 2, Edge);
        Line(-6, 2, 24, -6, Edge);
        Poly(Black, [-20, -8, -11, -22, 6, -15, -4, -2]);
        Gradient(-16, -19, 9, 14, [0xff767f88, 0xfff6fafa, 0xffa6b1bb, 0xff434b52]);
        Poly(White, [-17, -9, -10, -20, 3, -15, -5, -5]);
        Flat();
        Line(-15, -12, -3, -8, White);
        Poly(0xff25282b, [-6, -4, -1, -25, 11, -21, 15, -8]);
        Line(-6, -4, -1, -25, Edge);
        Bolt(4, -10, 1.6f);
        c.Translate(-2, -15);
        c.RotateRadians(.48f);
        Plate(-7, -34, 14, 35);
        Oval(0, -19, 9, 3, Black);
        Gradient(-9, 0, 18, 0, [0xff614930, 0xffffdaa0, 0xff96703e, 0xff382f20]);
        Box(-9, -27, 18, 8, White);
        Flat();
        Knurl(-9, -26, 18, 6);
        Box(-10, -36, 20, 6, Black, 2);
        Oval(0, -36, 10, 4, 0xff656869);
        Oval(0, -36, 9, 3.4f, Black);
        Gradient(-4, -38, 7, 4, [0xffc3deed, 0xff344853, Black]);
        Oval(0, -36, 5, 2, White);
        Flat();
        c.Restore();
    }

    internal static string Tr(string zh, string en) => Loc.Current == "en" ? en : Loc.T(zh);
    void Tag(EnlargerHotZone zone, string text, float tx, float ty, bool active = false)
    {
        var(x, y, w) = Badge(zone, k, s.Picked);
        bool hot = active || zone != None && s.Hover == zone;
        Line(tx, ty, x + w / 2, y + 11, hot ? Amber : 0xff8c9298, .85f);
        Box(x, y, w, 22, 0xf516191c, 5);
        Box(x, y, w, 22, hot ? Amber : 0xff535961, 5, 1);
        Text(text, x + w / 2, y + 15, 11, hot ? Amber : White, true, w - 10);
    }

    void Labels()
    {
        bool mg = s.Mode == EnlargerHeadMode.CondenserMultigrade;
        Tag(mg ? MultigradeFilter : HeadMode, mg ? Tr("聚光多反差 MG ", "Condenser MG ") + Grade : s.Mode == EnlargerHeadMode.AdditiveRgbLed ? Tr("冷光 RGB ⇄ YMC", "LED RGB ⇄ YMC") : Tr("二向色 YMC ⇄ RGB", "Dichroic YMC ⇄ RGB"), mg ? 108 : 99, (mg ? 54 : s.Mode == EnlargerHeadMode.AdditiveRgbLed ? 101 : 64) + k.Lift);
        Tag(LiftCarriage, Tr("↕ 放大裁切 ", "↕ Crop ") + Invariant($"{s.Magnification:F2}×"), 302, 156 + k.Lift, s.Magnification > 1.001);
        var(x, y) = k.Ruby(s.Safe);
        Tag(RubySafeFilter, Tr("红滤片", "Ruby filter"), x + 20, y, s.Safe > .5);
        Tag(FocusingLoupe, s.Picked ? Tr("对焦镜 · 使用中", "Loupe · in use") : Tr("对焦镜", "Loupe"), 337, s.Picked ? 309 : 318, s.Picked);
        if (s.Flash > 0)
            Tag(None, Tr("预闪 ", "Preflash ") + Invariant($"{s.Flash:F1}%"), 130, 252 + k.Lens);
    }
}
