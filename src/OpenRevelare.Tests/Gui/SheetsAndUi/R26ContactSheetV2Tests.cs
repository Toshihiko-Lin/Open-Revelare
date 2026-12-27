using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R26ContactSheetV2Tests
{
    private static RollNotes Notes() => new()
    {
        RollNumber = "024", CameraBody = "Nikon F3", FilmStock = "Kodak Portra 400", FilmIso = "400",
        DevLab = "West Lab", DevProcess = "C-41", DevDate = "2026-10-21", Location = "京都",
        RollNote = "Autumn light",
    };

    private static ImageBuffer Frame(float red, int width = 30, int height = 20)
    {
        var frame = new ImageBuffer(width, height);
        for (int i = 0; i < frame.Data.Length; i += 3) frame.Data[i] = red;
        return frame;
    }

    [Fact]
    public void Legacy_preferences_preserve_paper_and_default_to_classic()
    {
        var legacy = JsonSerializer.Deserialize<Settings.Model>("""{"SheetStyle":"Dark"}""")!;
        Assert.Equal(SheetStyle.Dark, legacy.SheetStyle);
        Assert.Equal(SheetTemplate.ClassicArchival, legacy.SheetTemplate);
        Assert.Equal(legacy.SheetTemplate, new SheetComposer.Options().Template);
    }

    [AvaloniaTheory]
    [InlineData(SheetTemplate.ClassicArchival, SheetStyle.Light)]
    [InlineData(SheetTemplate.ClassicArchival, SheetStyle.Dark)]
    [InlineData(SheetTemplate.DarkroomStrip, SheetStyle.Light)]
    [InlineData(SheetTemplate.DarkroomStrip, SheetStyle.Dark)]
    [InlineData(SheetTemplate.GalleryEditorial, SheetStyle.Light)]
    [InlineData(SheetTemplate.GalleryEditorial, SheetStyle.Dark)]
    public void Sdr_and_extended_cells_share_every_photo_pixel(SheetTemplate template, SheetStyle style)
    {
        foreach (int count in new[] { 1, 12, 36 })
        foreach (var aspect in Enum.GetValues<SheetAspect>())
        foreach (var orientation in Enum.GetValues<SheetOrientation>())
        {
            var opt = new SheetComposer.Options
            {
                Template = template, Style = style, Aspect = aspect, Orientation = orientation,
            };
            var frames = Enumerable.Repeat(Frame(1), count).ToArray();
            var extended = Enumerable.Repeat(Frame(2), count).ToArray();
            AssertAligned(frames, extended, opt);
            var preview = SheetComposer.Plan(frames, 1000, opt);
            foreach (var size in Enum.GetValues<SheetExportSize>())
            {
                int limit = SheetComposer.ExportGridLimit(frames, opt, size);
                var page = SheetComposer.SizeFor(frames, limit, opt);
                var export = SheetComposer.Plan(frames, limit, opt);
                Assert.Equal((preview.Cols, preview.Rows), (export.Cols, export.Rows));
                double target = size == SheetExportSize.Small ? 6 : size == SheetExportSize.Medium ? 12 : 24;
                Assert.InRange(page.Width * page.Height / (target * 1e6), .99, 1.01);
                double ratio = (double)page.Width / page.Height;
                if (orientation == SheetOrientation.Portrait) ratio = 1 / ratio;
                if (aspect == SheetAspect.Auto) Assert.InRange(ratio, .998, 1.336);
                else
                {
                    double want = aspect == SheetAspect.Square ? 1 : aspect == SheetAspect.FourThree ? 4d / 3 : 1.5;
                    Assert.InRange(Math.Abs(want - ratio), 0, .003);
                }
            }
        }
    }

    private static void AssertAligned(ImageBuffer[] frames, ImageBuffer[] extended, SheetComposer.Options opt)
    {
        const int limit = 416;
        var grid = SheetComposer.BuildGrid(frames, limit, opt);
        using var page = SheetComposer.Compose(grid, Notes(), opt);
        Assert.Equal(SheetComposer.SizeFor(frames, limit, opt), page.PixelSize);
        var (x, y) = SheetComposer.GridOrigin(grid.Layout, opt);
        var sdr = SheetComposer.ToBuffer(page);
        var hdr = ContactSheet.WithExtendedCells(sdr, ColorSpaces.Srgb, extended, grid.Layout, x, y);
        // A solid red marker identifies actual SDR photo pixels independently of the layout.
        for (int i = 0; i < sdr.Data.Length; i += 3)
        {
            bool photo = sdr.Data[i] == 1 && sdr.Data[i + 1] == 0 && sdr.Data[i + 2] == 0;
            if (photo != (hdr.Data[i] > 1))
                Assert.Fail($"{opt.Template} {opt.Style}, {opt.Aspect} {opt.Orientation}, " +
                            $"{frames.Length} frames at ({i / 3 % sdr.Width}, {i / 3 / sdr.Width})");
        }
        for (int i = 0; i < frames.Length; i++)
        {
            var c = grid.Layout.Frame(i);
            int center = (y + c.Y + c.Height / 2) * sdr.Width + x + c.X + c.Width / 2;
            Assert.Equal(2f, hdr.Data[3 * center]);
        }
    }

    [Fact]
    public void Auto_keeps_a_standard_36_exposure_roll_in_six_complete_strips()
    {
        var frames = Enumerable.Repeat(Frame(1), 36).ToArray();
        var opt = new SheetComposer.Options { Template = SheetTemplate.DarkroomStrip };
        var layout = SheetComposer.Plan(frames, 1000, opt);
        Assert.Equal((6, 6), (layout.Cols, layout.Rows));
    }

    [AvaloniaTheory]
    [InlineData(SheetStyle.Light, 22)]
    [InlineData(SheetStyle.Dark, 14)]
    public void Rebate_has_perforations_and_stops_at_the_last_frame(SheetStyle style, int film)
    {
        var frames = Enumerable.Repeat(Frame(1), 11).ToArray();
        frames[1] = Frame(1, 20, 30);
        var opt = new SheetComposer.Options { Template = SheetTemplate.DarkroomStrip, Style = style };
        AssertAligned(frames, frames.Select(f => Frame(2, f.Width, f.Height)).ToArray(), opt);
        var grid = SheetComposer.BuildGrid(frames, 1000, opt);
        using var page = SheetComposer.Compose(grid, Notes(), opt);
        var buffer = SheetComposer.ToBuffer(page);
        int Red(int x, int y) => (int)Math.Round(buffer.Data[3 * (y * buffer.Width + x)] * 255);
        var (left, top) = SheetComposer.GridOrigin(grid.Layout, opt);
        int paper = Red(0, 0);
        var layout = grid.Layout;
        for (int r = 0; r < layout.Rows; r++)
        {
            var first = layout.Frame(r * layout.Cols);
            var last = layout.Frame(Math.Min((r + 1) * layout.Cols, frames.Length) - 1);
            int right = left + last.X + last.Width, bottom = top + layout.RowBottom(r);
            Assert.Equal(film, Red(left + first.X - 1, bottom - 2));
            Assert.Equal(film, Red(right, bottom - 2));
            Assert.Equal(film, Red(right - 1, bottom));
            int rowTop = top + (r == 0 ? 0 : layout.RowBottom(r - 1) + layout.GapY);
            foreach (int y in new[] { rowTop - 15, bottom + 14 })
            {
                var edge = Enumerable.Range(left + first.X, right - left - first.X).Select(x => Red(x, y)).ToArray();
                Assert.Contains(paper, edge);
                Assert.Contains(film, edge);
            }
        }
        Assert.NotEqual(0, frames.Length % layout.Cols);
        Assert.Equal(paper, Red(left + layout.Width - 1, top + layout.Height - 2));
    }

    [AvaloniaFact]
    public void Gallery_has_larger_insets_and_no_keyline_or_ledger()
    {
        var frames = Enumerable.Repeat(Frame(1), 12).ToArray();
        var classic = new SheetComposer.Options();
        var gallery = classic with { Template = SheetTemplate.GalleryEditorial };
        var proof = SheetComposer.BuildGrid(frames, 1000, classic);
        var exhibition = SheetComposer.BuildGrid(frames, 1000, gallery);
        var (cx, cy) = SheetComposer.GridOrigin(proof.Layout, classic);
        var (gx, gy) = SheetComposer.GridOrigin(exhibition.Layout, gallery);
        Assert.InRange((double)gx / cx, 1.45, 1.65);
        Assert.True(gy > cy);
        using var a = SheetComposer.Compose(proof, Notes(), classic);
        using var b = SheetComposer.Compose(exhibition, Notes(), gallery);
        var first = SheetComposer.ToBuffer(a);
        var second = SheetComposer.ToBuffer(b);
        Assert.NotEqual(first.Data[0], first.Data[3 * ((cy + 1) * first.Width + cx - 1)]);
        Assert.Equal(second.Data[0], second.Data[3 * ((gy + 1) * second.Width + gx - 1)]);
        Assert.NotEqual(first.Data[0], first.Data[^3]);
        Assert.Equal(second.Data[0], second.Data[^3]);
        Assert.NotEqual(first.Height - cy - proof.Layout.Height, second.Height - gy - exhibition.Layout.Height);
    }

    [AvaloniaFact]
    public async Task Selecting_templates_saves_and_recomposes_then_edits_reuse_the_same_bitmap()
    {
        var original = Settings.Current.SheetTemplate;
        Settings.Current.SheetTemplate = SheetTemplate.ClassicArchival;
        var frames = Enumerable.Repeat(Frame(1), 12).ToArray();
        var notes = Notes();
        var dialog = new ContactSheetDialog(frames, notes, hdrAvailable: true);
        try
        {
            dialog.Show();
            Assert.True(dialog.TemplateClassic.IsChecked);
            foreach (var (button, template) in new[]
            {
                (dialog.TemplateStrip, SheetTemplate.DarkroomStrip),
                (dialog.TemplateGallery, SheetTemplate.GalleryEditorial),
                (dialog.TemplateClassic, SheetTemplate.ClassicArchival),
            })
            {
                var previous = dialog.Disp.Source;
                button.IsChecked = true;
                Assert.Equal(template, dialog.SelectedTemplate);
                Assert.Equal(template, Settings.Current.SheetTemplate);
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Settings.ConfigDir, "settings.json")));
                Assert.Equal(template.ToString(), json.RootElement.GetProperty("SheetTemplate").GetString());
                var page = Assert.IsType<RenderTargetBitmap>(dialog.Disp.Source);
                Assert.NotSame(previous, page);
                var opt = new SheetComposer.Options
                {
                    Template = template, Style = dialog.Style, Aspect = dialog.Aspect, Orientation = dialog.Orientation,
                };
                int limit = SheetComposer.ExportGridLimit(frames, opt, dialog.ExportSize);
                var expected = SheetComposer.SizeFor(frames, limit, opt);
                Assert.Contains($"{expected.Width}×{expected.Height}", dialog.InfoLbl.Text);
                var before = SheetComposer.ToBuffer(page);
                notes.FilmStock = template == SheetTemplate.GalleryEditorial ? "" : "Ilford HP5 Plus";
                notes.FilmIso = template == SheetTemplate.DarkroomStrip ? "800" : "400";
                notes.RollNote = template == SheetTemplate.DarkroomStrip ? "" : "After rain";
                using var fresh = SheetComposer.Compose(SheetComposer.BuildGrid(frames, 1000, opt), notes, opt);
                var expectedPixels = SheetComposer.ToBuffer(fresh);
                Assert.False(before.Data.AsSpan().SequenceEqual(expectedPixels.Data));
                // A busy UI dispatcher can deliver the debounce tick later than its 60 ms interval.
                var after = before;
                for (int attempt = 0; attempt < 20 && after.Data.AsSpan().SequenceEqual(before.Data); attempt++)
                {
                    await Task.Delay(50);
                    Assert.Same(page, dialog.Disp.Source);
                    after = SheetComposer.ToBuffer(page);
                }
                Assert.True(expectedPixels.Data.AsSpan().SequenceEqual(after.Data),
                            $"{template} metadata redraw differs from fresh composition");
            }
        }
        finally
        {
            dialog.Close();
            Settings.Current.SheetTemplate = original;
            Settings.Save();
        }
    }
}
