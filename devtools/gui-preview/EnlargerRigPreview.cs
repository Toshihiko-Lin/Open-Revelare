using System.Diagnostics;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using SkiaSharp;
using Avalonia.Media.Imaging;

internal static class EnlargerRigPreview
{
    public static void Run(string output)
    {
        Loc.Apply("zh");
        using var photo = SKBitmap.Decode("devtools/stageshow/src/frame.jpg");
        var pixels = photo.Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            pixels[i] = new SKColor((byte)(250 - .58 * p.Red), (byte)(189 - .62 * p.Green), (byte)(154 - .54 * p.Blue));
        }

        photo.Pixels = pixels;
        using var encoded = photo.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = encoded.AsStream();
        using var film = new Bitmap(stream);
        using var renderer = new DarkroomEnlargerRigRenderer();
        using var sheet = SKSurface.Create(new SKImageInfo(1200, 880));
        sheet.Canvas.Clear(0xff090909);
        using var surface = SKSurface.Create(new SKImageInfo(388, 420));
        var neutral = new DarkroomEnlargerRigView().Frame;
        void Save(string name, SKImage image)
        {
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(Path.Combine(output, "enlarger-" + name + ".png"));
            data.SaveTo(file);
        }

        int index = 0;
        void Render(string name, RigFrame frame, bool day = false)
        {
            renderer.Draw(surface.Canvas, 388, 420, day, frame, film);
            using var image = surface.Snapshot();
            Save(name, image);
            if (index < 6)
                sheet.Canvas.DrawImage(image, 6 + index % 3 * 400, 10 + index / 3 * 440);
            index++;
        }

        Render("ymc-neutral-dark", neutral);
        Render("ymc-filtered-dark", neutral with { Yellow = 55, Magenta = -35, Cyan = 20, Exposure = 1.25 });
        Render("rgb-led-dark", neutral with { Mode = EnlargerHeadMode.AdditiveRgbLed, Red = .8, Green = -.3, Blue = 1.1 });
        Render("condenser-mg-dark", neutral with { Mode = EnlargerHeadMode.CondenserMultigrade, Grade = 4.5 });
        Render("crop-225x-dark", neutral with { Magnification = 2.25, OffsetX = .35, OffsetY = -.25 });
        Render("safe-preflash-loupe-dark", neutral with { Safe = 1, Flash = 6.5, Picked = true });
        Render("ymc-light", neutral, true);
        foreach (bool day in new[] { false, true })
            foreach (double zoom in new[] { 1, 2.25, 3 })
                Render($"limits-{zoom * 100:0}-{(day ? "light" : "dark")}", neutral with
                {
                    Mode = EnlargerHeadMode.CondenserMultigrade, Magnification = zoom,
                    Flash = 6.5, Picked = true, Safe = 1, Slide = 1
                }, day);
        using var grid = sheet.Snapshot();
        Save("showcase-grid", grid);
        foreach (int scale in new[]
        {
            1,
            2
        }

        )
        {
            int w = 388 * scale, h = 420 * scale;
            using var target = SKSurface.Create(new SKImageInfo(w, h));
            renderer.Draw(target.Canvas, w, h, false, neutral, film);
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 50; i++)
                renderer.Draw(target.Canvas, w, h, false, neutral with { Magnification = 1 + i / 25d }, film);
            watch.Stop();
            Console.WriteLine($"{w}x{h}, 50 cached frames: {watch.Elapsed.TotalMilliseconds / 50:F3} ms/frame");
        }
    }
}
