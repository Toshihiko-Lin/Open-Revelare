using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using SkiaSharp;

internal static class VirtualSampleGenerator
{
    private static readonly float[] FilmBase = [.90f, .55f, .35f];

    // GretagMacbeth ColorChecker Classic sRGB reference, in chart order.
    private static readonly uint[] ColorChecker =
    [
        0x735244, 0xC29682, 0x627A9D, 0x576C43, 0x8580B1, 0x67BDAA,
        0xD67E2C, 0x505BA6, 0xC15A63, 0x5E3C6C, 0x9DBC40, 0xE0A32E,
        0x383D96, 0x469449, 0xAF363C, 0xE7C71F, 0xBB5695, 0x0885A1,
        0xF3F3F2, 0xC8C8C8, 0xA0A0A0, 0x7A7A79, 0x555555, 0x343434
    ];

    internal static ImageBuffer CreateHeroPlate(int width = 1200, int height = 800) => CreatePlate(0, width, height);

    internal static ImageBuffer[] CreateRollSeries(int count = 12, int width = 600, int height = 400) =>
        Enumerable.Range(0, count).Select(i => CreatePlate(i % 12, width, height)).ToArray();

    internal static ImageBuffer[] CreateMonochromeRollSeries(int count = 12, int width = 600, int height = 400)
    {
        var plates = CreateRollSeries(count, width, height);
        foreach (var plate in plates)
        {
            for (int i = 0; i < plate.Data.Length; i += 3)
            {
                float gray = .2126f * plate.Data[i] + .7152f * plate.Data[i + 1] + .0722f * plate.Data[i + 2];
                gray = Math.Clamp((gray - .5f) * 1.12f + .5f, 0f, 1f);
                plate.Data[i] = plate.Data[i + 1] = plate.Data[i + 2] = gray;
            }
        }
        return plates;
    }

    internal static ImageBuffer[] CreateCinemaRollSeries(int count = 12, int width = 600, int height = 400)
    {
        int[] sequence = [11, 6, 4, 9, 3, 7, 0, 2, 8, 5, 10, 1];
        var plates = Enumerable.Range(0, count).Select(i => CreatePlate(sequence[i % sequence.Length], width, height)).ToArray();
        foreach (var plate in plates)
        {
            for (int i = 0; i < plate.Data.Length; i += 3)
            {
                float warmth = .15f * plate.Data[i + 1];
                plate.Data[i] = Math.Clamp(.79f * plate.Data[i] + warmth, 0f, 1f);
                plate.Data[i + 1] = .85f * plate.Data[i + 1] + .014f;
                plate.Data[i + 2] = .87f * plate.Data[i + 2] + .075f;
            }
        }
        return plates;
    }

    internal static ImageBuffer CreateStripPlate(int width = 1500, int height = 420) =>
        CreateStripPlate(width, height, [0, 3, 7]);

    internal static ImageBuffer CreateStripPlate(int width, int height, int[] plates)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(Color(0x101216));
        var (gap, frameWidth, frameHeight, top) = StripGeometry(width, height);
        Gradient(canvas, new(0, top, width, top + frameHeight), [Color(0x17191C), Color(0x202024)], [0, 1]);
        for (int i = 0; i < plates.Length; i++)
        {
            canvas.Save();
            canvas.Translate(gap + i * (frameWidth + gap), top);
            canvas.Scale(frameWidth, frameHeight);
            canvas.ClipRect(new SKRect(0, 0, 1, 1));
            PaintPlate(canvas, plates[i]);
            canvas.Restore();
        }
        using var paint = new SKPaint { Color = Color(0xEEEDE6), IsAntialias = true };
        for (int i = 0; i < 24; i++)
        {
            float x = (i + .5f) * width / 24;
            float half = width * .0095f;
            foreach (float y in new[] { top * .5f, height - top * .5f })
                canvas.DrawRoundRect(new SKRect(x - half, y - top * .19f, x + half, y + top * .19f), 2, 2, paint);
        }
        return ReadPixels(bitmap, 0);
    }

    // The displayed strip is a positive proof with a dark rebate. The splitter measures
    // the same geometry in transmitted light, where the unexposed inter-frame base is bright.
    internal static ImageBuffer CreateStripScan(ImageBuffer proof)
    {
        var (gap, frameWidth, frameHeight, top) = StripGeometry(proof.Width, proof.Height);
        var scan = new ImageBuffer(proof.Width, proof.Height, (float[])proof.Data.Clone());
        for (int y = (int)MathF.Ceiling(top); y < top + frameHeight; y++)
        {
            float grain = .005f * MathF.Sin(y * 2.7f);
            for (int x = (int)MathF.Ceiling(gap / 2); x < proof.Width - gap / 2; x++)
            {
                float localX = (x - gap) % (frameWidth + gap);
                bool inFrame = localX >= 0 && localX < frameWidth;
                int pixel = (y * proof.Width + x) * 3;
                for (int channel = 0; channel < 3; channel++)
                {
                    float density = inFrame ? .24f + 1.45f * proof.Data[pixel + channel] : .012f;
                    scan.Data[pixel + channel] = MathF.Pow(10f, -density) * FilmBase[channel] + grain;
                }
            }
        }
        return scan;
    }

    private static (float Gap, float FrameWidth, float FrameHeight, float Top) StripGeometry(int width, int height)
    {
        float gap = width * .013f;
        float frameWidth = Math.Min((width - gap * 4) / 3, height * 1.23f);
        float frameHeight = frameWidth / 1.5f;
        return (gap, frameWidth, frameHeight, (height - frameHeight) / 2);
    }

    internal static WorkingFrame ToSyntheticNegative(ImageBuffer positive)
    {
        var negative = new ImageBuffer(positive.Width, positive.Height);
        for (int i = 0; i < negative.Data.Length; i++)
            negative.Data[i] = MathF.Pow(10f, -1.6f * Math.Clamp(positive.Data[i], .002f, 1f)) * FilmBase[i % 3];

        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "Virtual sample plate",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        return new WorkingFrame(negative, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.LegacyUncharacterizedPassthrough,
            new SourceDescriptor("virtual-plate", "virtual-plate", encoding, "virtual-plate"));
    }

    private static ImageBuffer CreatePlate(int index, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Scale(width, height);
        PaintPlate(canvas, index);
        return ReadPixels(bitmap, index == 1 ? 0 : 1627 + index);
    }

    private static ImageBuffer ReadPixels(SKBitmap bitmap, int grainSeed)
    {
        var buffer = new ImageBuffer(bitmap.Width, bitmap.Height);
        var pixels = bitmap.Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            buffer.Data[i * 3] = pixels[i].Red / 255f;
            buffer.Data[i * 3 + 1] = pixels[i].Green / 255f;
            buffer.Data[i * 3 + 2] = pixels[i].Blue / 255f;
        }
        return buffer;
    }

    private static void PaintPlate(SKCanvas canvas, int index)
    {
        switch (index)
        {
            case 0: Coast(canvas, .62f, .78f, 0x1B2D48, 0x5B6D8A, 0xE6A96E, 0xFAF0D7, 0x162230, pier: true); break;
            case 1: Chart(canvas); break;
            case 2: Mountains(canvas, 0x546C83, 0xF0CEAE, 0x748A93, 0xCEB9AA, 0x354E5A, .66f); break;
            case 3: Architecture(canvas, tungsten: false); break;
            case 4: Coast(canvas, .56f, .28f, 0x1A2C45, 0x496477, 0x9CAFB3, 0xDBD9C4, 0x101E2E); break;
            case 5: Mountains(canvas, 0x292929, 0xDFDFDD, 0x8A8A8A, 0xBCBCBB, 0x141414, .46f); break;
            case 6: Architecture(canvas, tungsten: true); break;
            case 7: Dunes(canvas); break;
            case 8: Coast(canvas, .7f, .54f, 0x5A6471, 0x909DA5, 0xC4CFCE, 0xE9E6DC, 0x3D4A53, land: false); break;
            case 9: Mountains(canvas, 0x243B39, 0xC4B78E, 0x61776B, 0xB0AC8B, 0x142B26, .74f); break;
            case 10: Coast(canvas, .53f, .39f, 0xABBAB8, 0xCBD7D4, 0xE2E6DC, 0xF8F5E9, 0x7D9998, land: false); break;
            case 11: Coast(canvas, .48f, .66f, 0x10182C, 0x26365F, 0x52628D, 0xACC4D2, 0x0D1728); break;
        }
    }

    private static void Coast(SKCanvas canvas, float horizon, float sunX, uint sky, uint mid, uint dusk, uint sun, uint sea,
        bool pier = false, bool land = true)
    {
        Gradient(canvas, new(0, 0, 1, horizon), [Color(sky), Color(mid), Color(dusk)], [0, .59f, 1]);
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, 1, horizon));
        Glow(canvas, sunX, horizon - .033f, .40f, .255f, sun, 245);
        Glow(canvas, sunX, horizon - .033f, .097f, .074f, sun, 220);
        Glow(canvas, .27f, horizon - .15f, .57f, .027f, dusk, 42);
        Glow(canvas, .54f, horizon - .22f, .62f, .014f, sun, 24);
        canvas.Restore();

        Gradient(canvas, new(0, horizon, 1, 1), [Color(mid), Color(sea), Color(sea)], [0, .86f, 1]);
        canvas.Save();
        canvas.ClipRect(new SKRect(0, horizon, 1, 1));
        Glow(canvas, sunX, horizon - .018f, .37f, .36f, dusk, 200);
        Glow(canvas, sunX, horizon + .018f, .13f, .23f, sun, 195);
        var ripples = new Random(248);
        for (int i = 0; i < 95; i++)
        {
            float depth = MathF.Pow(ripples.NextSingle(), 1.7f);
            float x = ripples.NextSingle();
            float y = horizon + depth * (1 - horizon);
            float length = (.027f + depth * .12f) * (.25f + ripples.NextSingle());
            uint tone = i % 3 == 0 ? sea : sun;
            Glow(canvas, x, y, length, (.0011f + depth * .004f) * (1f + ripples.NextSingle()), tone,
                (byte)(i % 3 == 0 ? 34 : 8 + 16 * MathF.Exp(-7 * MathF.Abs(x - sunX))));
        }
        canvas.Restore();

        if (!land) return;
        Fill(canvas, 0x2D3540,
            p => { p.MoveTo(0, horizon - .092f); p.CubicTo(.15f, horizon - .101f, .27f, horizon - .028f, .48f, horizon - .011f);
                p.LineTo(.63f, horizon + .004f); p.LineTo(0, horizon + .014f); });
        Fill(canvas, 0x1D2228,
            p => { p.MoveTo(0, horizon - .066f); p.CubicTo(.12f, horizon - .038f, .18f, horizon - .055f, .32f, horizon - .008f);
                p.LineTo(.40f, horizon + .021f); p.CubicTo(.19f, horizon + .036f, .09f, horizon + .065f, 0, horizon + .08f); });
        if (!pier) return;
        Fill(canvas, 0x171D24, p => { p.MoveTo(.215f, .69f); p.LineTo(.521f, .65f); p.LineTo(.565f, .65f);
            p.LineTo(.555f, .661f); p.LineTo(.219f, .72f); });
        using var post = new SKPaint { Color = Color(0x171D24), IsAntialias = true, StrokeWidth = .004f };
        for (int i = 0; i < 7; i++)
        {
            float x = .25f + i * .047f;
            float y = .687f - i * .0059f;
            canvas.DrawLine(x, y - .009f, x, y + .033f - i * .0026f, post);
            Glow(canvas, x, y + .039f - i * .0026f, .004f, .031f - i * .002f, sea, 135);
        }
    }

    private static void Chart(SKCanvas canvas)
    {
        Gradient(canvas, new(0, 0, 1, 1), [Color(0x39393A), Color(0x232426)], [0, 1]);
        using var paint = new SKPaint { Color = Color(0x121315), IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(.171f, .063f, .836f, .955f), .009f, .013f, paint);
        paint.Color = Color(0x242426);
        canvas.DrawRoundRect(new SKRect(.165f, .054f, .83f, .946f), .009f, .013f, paint);
        for (int i = 0; i < ColorChecker.Length; i++)
        {
            float x = .194f + i % 6 * .104f;
            float y = .103f + i / 6 * .173f;
            paint.Color = Color(ColorChecker[i]);
            canvas.DrawRect(new SKRect(x, y, x + .086f, y + .129f), paint);
        }
        for (int i = 0; i <= 10; i++)
        {
            byte level = (byte)Math.Round(12 + i * 23.8);
            float x = .194f + i * .0553f;
            paint.Color = new SKColor(level, level, level);
            canvas.DrawRect(new SKRect(x, .83f, x + .048f, .896f), paint);
        }
    }

    private static void Mountains(SKCanvas canvas, uint sky, uint light, uint far, uint mist, uint near, float peak)
    {
        Gradient(canvas, new(0, 0, 1, 1), [Color(sky), Color(light), Color(mist)], [0, .60f, 1]);
        Glow(canvas, peak, .38f, .48f, .25f, light, 195);
        Fill(canvas, far, p => { p.MoveTo(0, .58f); p.LineTo(.14f, .49f); p.LineTo(.24f, .52f); p.LineTo(.36f, .45f);
            p.LineTo(peak - .08f, .37f); p.LineTo(peak, .27f); p.LineTo(peak + .115f, .44f); p.LineTo(1, .52f);
            p.LineTo(1, 1); p.LineTo(0, 1); });
        Fill(canvas, light, p => { p.MoveTo(peak - .08f, .37f); p.LineTo(peak, .27f); p.LineTo(peak + .04f, .335f);
            p.LineTo(peak + .012f, .322f); p.LineTo(peak - .026f, .359f); p.LineTo(peak - .037f, .34f); });
        Glow(canvas, .49f, .64f, .73f, .23f, mist, 215);
        Fill(canvas, Blend(far, near, .55f), p => { p.MoveTo(0, .48f); p.LineTo(.11f, .56f); p.LineTo(.29f, .61f);
            p.LineTo(.36f, .669f); p.CubicTo(.63f, .75f, .80f, .62f, 1, .61f); p.LineTo(1, 1); p.LineTo(0, 1); });
        Glow(canvas, .46f, .76f, .65f, .18f, mist, 145);
        Fill(canvas, near, p => { p.MoveTo(0, .78f); p.CubicTo(.23f, .83f, .33f, .69f, .54f, .81f);
            p.CubicTo(.77f, .92f, .88f, .74f, 1, .72f); p.LineTo(1, 1); p.LineTo(0, 1); });
    }

    private static void Architecture(SKCanvas canvas, bool tungsten)
    {
        uint shade = tungsten ? 0x201B18u : 0x542C2Bu;
        uint surface = tungsten ? 0x4D3E32u : 0xAF654Fu;
        uint light = tungsten ? 0xE8B565u : 0xEDB892u;
        Gradient(canvas, new(0, 0, 1, 1), [Color(shade), Color(surface)], [0, 1]);
        Glow(canvas, .71f, .67f, .67f, .81f, surface, 235);
        Fill(canvas, shade, p => { p.MoveTo(0, 0); p.LineTo(.34f, 0); p.LineTo(.34f, .74f); p.LineTo(0, .98f); });
        Fill(canvas, Blend(surface, shade, .32f), p => { p.MoveTo(.34f, .74f); p.LineTo(1, .83f); p.LineTo(1, 1); p.LineTo(0, 1); });
        canvas.Save();
        using var beam = new SKPath();
        beam.MoveTo(.35f, .11f); beam.LineTo(.91f, .38f); beam.LineTo(.91f, .75f);
        beam.LineTo(1, .91f); beam.LineTo(.52f, .88f); beam.LineTo(.35f, .59f); beam.Close();
        canvas.ClipPath(beam, antialias: true);
        Gradient(canvas, new(.34f, .1f, 1, 1), [Color(light), Color(Blend(light, surface, .50f))], [0, 1]);
        if (tungsten)
        {
            using var sash = new SKPaint { Color = Color(surface).WithAlpha(160), StrokeWidth = .022f, IsAntialias = true };
            canvas.DrawLine(.58f, .10f, .58f, .99f, sash);
            canvas.DrawLine(.32f, .343f, 1, .548f, sash);
        }
        canvas.Restore();
    }

    private static void Dunes(SKCanvas canvas)
    {
        Gradient(canvas, new(0, 0, 1, 1), [Color(0x606F81), Color(0xEAD1AA), Color(0xAC7353)], [0, .59f, 1]);
        Dune(0xBA875F, 0xDBAF7E, p => { p.MoveTo(0, .52f); p.CubicTo(.40f, .49f, .69f, .28f, 1, .46f); });
        Dune(0x66483D, 0xD7A46E, p => { p.MoveTo(0, .46f); p.CubicTo(.33f, .36f, .38f, .80f, 1, .66f); });
        Dune(0x735245, 0xE4B882, p => { p.MoveTo(0, .93f); p.CubicTo(.38f, .93f, .60f, .55f, 1, .61f); });

        void Dune(uint shade, uint light, Action<SKPath> crest)
        {
            using var path = new SKPath();
            crest(path); path.LineTo(1, 1); path.LineTo(0, 1); path.Close();
            canvas.Save();
            canvas.ClipPath(path, antialias: true);
            Gradient(canvas, new(0, .30f, 1, 1), [Color(light), Color(light), Color(shade)], [0, .35f, 1]);
            canvas.Restore();
        }
    }

    private static void Gradient(SKCanvas canvas, SKRect rect, SKColor[] colors, float[] stops)
    {
        using var shader = SKShader.CreateLinearGradient(new(rect.Left, rect.Top), new(rect.Left, rect.Bottom), colors, stops, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        canvas.DrawRect(rect, paint);
    }

    private static void Glow(SKCanvas canvas, float x, float y, float rx, float ry, uint color, byte opacity)
    {
        canvas.Save();
        canvas.Translate(x, y);
        canvas.Scale(rx, ry);
        var tint = Color(color);
        using var shader = SKShader.CreateRadialGradient(default, 1,
            [tint.WithAlpha(opacity), tint.WithAlpha((byte)(opacity * .60f)), tint.WithAlpha((byte)(opacity * .16f)), tint.WithAlpha(0)],
            [0, .36f, .72f, 1], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        canvas.DrawRect(new SKRect(-1, -1, 1, 1), paint);
        canvas.Restore();
    }

    private static void Fill(SKCanvas canvas, uint color, Action<SKPath> draw)
    {
        using var path = new SKPath();
        draw(path);
        path.Close();
        using var paint = new SKPaint { Color = Color(color), IsAntialias = true };
        canvas.DrawPath(path, paint);
    }

    private static SKColor Color(uint rgb) => new(0xFF000000 | rgb);

    private static uint Blend(uint left, uint right, float amount)
    {
        var a = Color(left);
        var b = Color(right);
        return (uint)new SKColor((byte)(a.Red + (b.Red - a.Red) * amount),
            (byte)(a.Green + (b.Green - a.Green) * amount), (byte)(a.Blue + (b.Blue - a.Blue) * amount)) & 0xFFFFFF;
    }
}
