using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class R27ClassicContactSheetTests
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
    public void Retired_template_preference_is_ignored()
    {
        var legacy = JsonSerializer.Deserialize<Settings.Model>("""{"SheetStyle":"Dark","SheetTemplate":"DarkroomStrip"}""")!;
        Assert.Equal(SheetStyle.Dark, legacy.SheetStyle);
        Assert.DoesNotContain("SheetTemplate", JsonSerializer.Serialize(legacy));
    }

    [AvaloniaTheory]
    [InlineData(SheetStyle.Light)]
    [InlineData(SheetStyle.Dark)]
    public void Sdr_and_extended_cells_share_every_photo_pixel(SheetStyle style)
    {
        foreach (int count in new[] { 1, 12, 36 })
        foreach (var aspect in Enum.GetValues<SheetAspect>())
        foreach (var orientation in Enum.GetValues<SheetOrientation>())
        {
            var opt = new SheetComposer.Options
            {
                Style = style, Aspect = aspect, Orientation = orientation,
            };
            var frames = Enumerable.Repeat(Frame(1), count).ToArray();
            var extended = Enumerable.Repeat(Frame(2), count).ToArray();
            if (count == 12)
            {
                frames[1] = Frame(1, 20, 30);
                extended[1] = Frame(2, 20, 30);
                frames[3] = Frame(1, 20, 20);
                extended[3] = Frame(2, 20, 20);
            }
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
            if (!photo && opt.Style == SheetStyle.Dark &&
                (sdr.Data[i] != sdr.Data[i + 1] || sdr.Data[i] != sdr.Data[i + 2]))
                Assert.Fail($"Coloured surround at ({i / 3 % sdr.Width}, {i / 3 / sdr.Width})");
            if (photo != (hdr.Data[i] > 1))
                Assert.Fail($"{opt.Style}, {opt.Aspect} {opt.Orientation}, " +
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
    public void Dark_inks_are_neutral_and_both_papers_have_readable_ink()
    {
        var d = SheetTheme.Dark;
        foreach (uint ink in new[] { d.PaperRgb, d.KeylineRgb, d.FrameNumberRgb, d.RuleRgb,
                                     d.BarBgRgb, d.BarLabelRgb, d.BarValueRgb, d.WordmarkRgb })
        {
            Assert.Equal((byte)(ink >> 16), (byte)(ink >> 8));
            Assert.Equal((byte)(ink >> 8), (byte)ink);
        }
        foreach (var t in new[] { d, SheetTheme.Light })
        {
            Assert.Equal(new[] { (byte)(t.PaperRgb >> 16) / 255f, (byte)(t.PaperRgb >> 8) / 255f,
                                 (byte)t.PaperRgb / 255f }, t.GapRgb);
            Assert.True(Contrast(t.FrameNumberRgb, t.PaperRgb) >= (t == d ? 5.5 : 5.6));
            Assert.True(Contrast(t.BarLabelRgb, t.BarBgRgb) >= (t == d ? 5.2 : 4.6));
            Assert.True(Contrast(t.BarValueRgb, t.BarBgRgb) >= 4.5);
        }

        static double Linear(byte c) => c <= 10 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + .055) / 1.055, 2.4);
        static double Luminance(uint c) => .2126 * Linear((byte)(c >> 16)) + .7152 * Linear((byte)(c >> 8))
                                           + .0722 * Linear((byte)c);
        static double Contrast(uint a, uint b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 2)]
    [InlineData(3, 3)]
    [InlineData(5, 2)]
    [InlineData(4, 3)]
    [InlineData(5, 3)]
    [InlineData(4, 4)]
    [InlineData(6, 3)]
    [InlineData(5, 4)]
    [InlineData(6, 4)]
    [InlineData(6, 5)]
    [InlineData(6, 6)]
    public void Auto_packs_complete_rolls_at_a_common_optical_scale(int wide, int shortSide)
    {
        ImageBuffer[] shapes = [Frame(1), Frame(1, 20, 30), Frame(1, 20, 20)];
        for (int shape = 0; shape <= shapes.Length; shape++)
        foreach (var orientation in Enum.GetValues<SheetOrientation>())
        {
            int n = wide * shortSide;
            var frames = Enumerable.Range(0, n).Select(i => shapes[shape == shapes.Length ? i % 3 : shape]).ToArray();
            var grid = SheetComposer.Plan(frames, 2048, new() { Orientation = orientation });
            Assert.True((grid.Cols, grid.Rows) == (wide, shortSide) || (grid.Cols, grid.Rows) == (shortSide, wide),
                $"{n} frames, shape {shape}, {orientation} gave {grid.Cols}×{grid.Rows}");
            Assert.Equal(n, grid.Cols * grid.Rows);
            var first = grid.Frame(0);
            int edge = Math.Max(first.Width, first.Height);
            for (int i = 0; i < n; i++)
            {
                var c = grid.Frame(i);
                Assert.Equal(grid.RowBottom(i / grid.Cols), c.Y + c.Height);
                Assert.InRange(Math.Abs(Math.Max(c.Width, c.Height) - edge), 0, 1);
                if (i % grid.Cols == 0) continue;
                var prev = grid.Frame(i - 1);
                Assert.InRange(c.X - prev.X - prev.Width, grid.GapX, grid.GapX * 4);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(SheetExportSize.Small)]
    [InlineData(SheetExportSize.Medium)]
    [InlineData(SheetExportSize.Large)]
    public void Full_resolution_print_starts_at_the_planned_pixel(SheetExportSize size)
    {
        var frames = Enumerable.Repeat(Frame(1, 20, 30), 12).ToArray();
        foreach (var aspect in Enum.GetValues<SheetAspect>())
        foreach (var orientation in Enum.GetValues<SheetOrientation>())
        {
            var opt = new SheetComposer.Options { Aspect = aspect, Orientation = orientation };
            int limit = SheetComposer.ExportGridLimit(frames, opt, size);
            var grid = SheetComposer.BuildGrid(frames, limit, opt);
            using var page = SheetComposer.Compose(grid, Notes(), opt);
            Assert.Equal(SheetComposer.SizeFor(frames, limit, opt), page.PixelSize);
            var (x, y) = SheetComposer.GridOrigin(grid.Layout, opt);
            // Read just four pixels per edge to keep the 24 MP case within the export memory budget.
            var pixels = GC.AllocateArray<byte>(16, pinned: true);
            var address = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0);
            for (int i = 0; i < frames.Length; i++)
            {
                var c = grid.Layout.Frame(i);
                page.CopyPixels(new PixelRect(x + c.X - 1, y + c.Y - 1, 2, 2), address, 16, 8);
                Assert.NotEqual(0, pixels[1]);
                Assert.Equal(0, pixels[13]); // green is zero only on the red photo, in RGBA or BGRA.
                page.CopyPixels(new PixelRect(x + c.X + c.Width - 1, y + c.Y + c.Height - 1, 2, 2), address, 16, 8);
                Assert.Equal(0, pixels[1]);
                Assert.NotEqual(0, pixels[13]);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(SheetStyle.Dark)]
    [InlineData(SheetStyle.Light)]
    public void Editing_each_ledger_density_matches_recomposition(SheetStyle style)
    {
        var opt = new SheetComposer.Options { Style = style };
        var grid = SheetComposer.BuildGrid(Enumerable.Repeat(Frame(1), 12).ToArray(), 997, opt);
        using var preview = SheetComposer.Compose(grid, Notes(), opt);
        var before = SheetComposer.ToBuffer(preview);
        int start = (before.Height - SheetInfoBar.HeightFor(before.Width)) * before.Width * 3;
        var notes = new RollNotes();
        foreach (var update in new Action<RollNotes>[]
        {
            n => n.Reset(), n => n.RollNumber = "024", n => n.FilmStock = "Kodak Portra 400",
            n => n.CameraBody = "Nikon F3", n => n.FilmIso = "400", n => n.DevDate = "2026-10-21",
            n => n.DevLab = "West Lab", n => n.DevProcess = "C-41", n => n.Location = "京都",
            n => n.RollNote = "Autumn light", n => n.Format = "135",
            n => n.RollNote = new string('林', 300) + "\nSecond line",
            n => { n.Reset(); n.RollNote = "Only a note"; },
            n => { n.FilmStock = "HP5"; n.CameraBody = "FM"; n.Location = "London"; },
        })
        {
            update(notes);
            SheetComposer.RedrawFooter(preview, grid.Layout, notes, opt);
            using var full = SheetComposer.Compose(grid, notes, opt);
            var after = SheetComposer.ToBuffer(preview);
            Assert.True(after.Data.AsSpan().SequenceEqual(SheetComposer.ToBuffer(full).Data));
            Assert.True(after.Data.AsSpan(0, start).SequenceEqual(before.Data.AsSpan(0, start)));
            Assert.False(after.Data.AsSpan(start).SequenceEqual(before.Data.AsSpan(start)));
            before = after;
        }
    }

    [AvaloniaFact]
    public void Dark_ledger_including_wordmark_is_achromatic()
    {
        using var bar = SheetInfoBar.Render(Notes(), 2048, SheetTheme.Dark, 12, "4×3");
        var pixels = SheetComposer.ToBuffer(bar);
        int markPixels = 0;
        for (int i = 0; i < pixels.Data.Length; i += 3)
        {
            if (pixels.Data[i] != pixels.Data[i + 1] || pixels.Data[i] != pixels.Data[i + 2])
                Assert.Fail($"Coloured ledger pixel at {i / 3 % pixels.Width}, {i / 3 / pixels.Width}");
            int x = i / 3 % pixels.Width, y = i / 3 / pixels.Width;
            // The resampled logo mask has fractional alpha even within a stroke.
            if (x < 420 && y is > 70 and < 170 && Math.Abs(pixels.Data[i] * 255 - 0xB8) <= 4)
                markPixels++;
        }
        Assert.True(markPixels > 1000);
    }

    [AvaloniaFact]
    public void Empty_notes_still_print_the_exposure_count_and_grid()
    {
        var theme = SheetTheme.Light;
        using var empty = SheetInfoBar.Render(new(), 1024, theme);
        using var twelve = SheetInfoBar.Render(new(), 1024, theme, 12, "4×3");
        using var thirtySix = SheetInfoBar.Render(new(), 1024, theme, 36, "6×6");
        var proof = SheetComposer.ToBuffer(twelve);
        int bottom = proof.Width * (proof.Height * 3 / 4) * 3;
        Assert.False(proof.Data.AsSpan(bottom).SequenceEqual(SheetComposer.ToBuffer(empty).Data.AsSpan(bottom)));
        Assert.False(proof.Data.AsSpan(bottom).SequenceEqual(SheetComposer.ToBuffer(thirtySix).Data.AsSpan(bottom)));
    }

    [AvaloniaFact]
    public async Task Dialog_keeps_paper_controls_splitter_drawer_and_live_footer()
    {
        var notes = new RollNotes();
        var dialog = new ContactSheetDialog([Frame(1)], notes) { Width = 900 };
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            Assert.True(dialog.ContactSheetSplitter.IsVisible);
            Assert.False(dialog.DrawerToggle.IsVisible, $"Drawer at {dialog.Bounds.Width}");
            foreach (string name in new[] { "TemplatePanel", "TemplateClassic", "TemplateStrip", "TemplateGallery" })
                Assert.Null(dialog.FindControl<Control>(name));
            Assert.Equal(4, dialog.AspectPanel.Children.Count);
            Assert.Equal(2, dialog.OrientPanel.Children.Count);
            Assert.Equal(3, dialog.SizePanel.Children.Count);
            foreach (var (button, theme) in new[] { (dialog.StyleLight, SheetTheme.Light), (dialog.StyleDark, SheetTheme.Dark) })
            {
                var swatch = Assert.Single(button.GetVisualDescendants().OfType<Border>(), b => b.Width == 104);
                Assert.Equal(theme.PaperRgb, Assert.IsAssignableFrom<ISolidColorBrush>(swatch.Background).Color.ToUInt32() & 0xffffff);
                Assert.Equal(theme.KeylineRgb, Assert.IsAssignableFrom<ISolidColorBrush>(swatch.BorderBrush).Color.ToUInt32() & 0xffffff);
            }
            dialog.Width = 899;
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            Assert.False(dialog.ContactSheetSplitter.IsVisible, $"Splitter at {dialog.Bounds.Width}");
            Assert.True(dialog.DrawerToggle.IsVisible);
            dialog.ArchiveTab.IsChecked = true;
            Assert.True(dialog.SettingsPanel.IsVisible);
            var page = Assert.IsType<RenderTargetBitmap>(dialog.Disp.Source);
            var before = SheetComposer.ToBuffer(page);
            notes.FilmStock = "Tri-X";
            notes.Format = "135";
            await Task.Delay(150);
            Assert.Same(page, dialog.Disp.Source);
            Assert.False(before.Data.AsSpan().SequenceEqual(SheetComposer.ToBuffer(page).Data));
        }
        finally { dialog.Close(); }
    }
}
