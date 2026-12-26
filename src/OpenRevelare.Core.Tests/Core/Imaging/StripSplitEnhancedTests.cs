using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public class StripSplitEnhancedTests
{
    [Theory]
    [InlineData(null, StripFormatPreset.Auto)]
    [InlineData("  ", StripFormatPreset.Auto)]
    [InlineData("120", StripFormatPreset.Auto)]
    [InlineData("unknown", StripFormatPreset.Auto)]
    [InlineData("135", StripFormatPreset.Film135)]
    [InlineData("35 MM", StripFormatPreset.Film135)]
    [InlineData("135 half-frame", StripFormatPreset.Film135Half)]
    [InlineData("half", StripFormatPreset.Film135Half)]
    [InlineData("645", StripFormatPreset.Film120_645)]
    [InlineData("120 (6 × 4.5)", StripFormatPreset.Film120_645)]
    [InlineData("6x6", StripFormatPreset.Film120_6x6)]
    [InlineData("120 (6x7)", StripFormatPreset.Film120_6x7)]
    [InlineData("6X9", StripFormatPreset.Film120_6x9)]
    [InlineData("120 6x12", StripFormatPreset.Film120_6x12)]
    [InlineData("6x17", StripFormatPreset.Film120_6x17)]
    public void Roll_labels_select_the_gate(string? label, StripFormatPreset expected) =>
        Assert.Equal(expected, StripSplitOptions.ParseFormat(label));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Detailed_preserves_flatbed_columns_and_primary_frames(int columns)
    {
        var image = Sheet(120, 180, 4, columns);
        var legacy = StripSplit.DetectStrips(image);
        var result = StripSplit.DetectStripsDetailed(image);
        Assert.Equal(columns, result.Strips.Count);
        for (int i = 0; i < columns; i++)
        {
            var band = result.Strips[i];
            Assert.False(band.UsedDpFallback);
            Assert.Equal(4, band.Frames.Count);
            Assert.Equal(legacy[i].ToArray(), band.Frames.ToArray());
        }
    }

    [Fact]
    public void Shadow_inside_picture_does_not_create_a_second_column()
    {
        var image = Sheet(200, 200, 3);
        for (int y = 0; y < image.Height; y++)
            for (int x = 110; x < 130; x++) Set(image, x, y, 0.16f);
        Assert.Single(StripSplit.DetectStripsDetailed(image).Strips);
    }

    [Theory]
    [InlineData(2.5, false)]
    [InlineData(-3.0, false)]
    [InlineData(2.5, true)]
    [InlineData(-3.0, true)]
    [InlineData(0.2, false)]
    [InlineData(5.0, false)]
    public void Tilt_is_the_clockwise_correction_in_source_axes(double degrees, bool horizontal)
    {
        var source = Sheet(200, 210, 4, horizontal: horizontal);
        var image = Geometry.ApplyRotation(source, degrees, fill: 0);
        var result = StripSplit.DetectStripsDetailed(image, new(EstimateTilt: true));
        var band = Assert.Single(result.Strips);
        Assert.InRange(result.EstimatedAngleDegrees, -degrees - 0.5, -degrees + 0.5);
        if (Math.Abs(degrees) < 0.35) Assert.Equal(0, result.EstimatedAngleDegrees);
        Assert.Equal(result.EstimatedAngleDegrees, band.EstimatedAngleDegrees);
        Assert.False(band.UsedDpFallback);
        CheckFrames(band, 4, horizontal);
    }

    [Theory]
    [InlineData(StripFormatPreset.Film135, 217)]
    [InlineData(StripFormatPreset.Film135Half, 109)]
    [InlineData(StripFormatPreset.Film120_645, 148)]
    [InlineData(StripFormatPreset.Film120_6x6, 200)]
    [InlineData(StripFormatPreset.Film120_6x7, 250)]
    [InlineData(StripFormatPreset.Film120_6x9, 300)]
    [InlineData(StripFormatPreset.Film120_6x12, 400)]
    [InlineData(StripFormatPreset.Film120_6x17, 600)]
    [InlineData(StripFormatPreset.Auto, 200)]
    public void Weak_dark_gutters_are_recovered_in_low_contrast_pictures(StripFormatPreset format, int pitch)
    {
        var image = Sheet(200, pitch, 4, weak: true);
        Assert.Single(StripSplit.Detect(image));
        var band = Assert.Single(StripSplit.DetectStripsDetailed(image, new(format)).Strips);
        Assert.True(band.UsedDpFallback);
        CheckFrames(band, 4);
    }

    [Fact]
    public void Short_strip_needs_an_explicit_prior_and_honours_minimum_fraction()
    {
        var image = Sheet(200, 200, 2, weak: true);
        var auto = Assert.Single(StripSplit.DetectStripsDetailed(image).Strips);
        Assert.Single(auto.Frames);
        var options = new StripSplitOptions(StripFormatPreset.Film120_6x6);
        var recovered = Assert.Single(StripSplit.DetectStripsDetailed(image, options).Strips);
        Assert.True(recovered.UsedDpFallback);
        CheckFrames(recovered, 2);
        var limited = StripSplit.DetectStripsDetailed(image, options with { MinFrameFraction = 0.55 });
        Assert.Single(Assert.Single(limited.Strips).Frames);
    }

    [Fact]
    public void Tilt_correction_is_shared_by_all_columns()
    {
        var image = Geometry.ApplyRotation(Sheet(120, 170, 5, columns: 2), -2.5, fill: 0);
        var result = StripSplit.DetectStripsDetailed(image, new(EstimateTilt: true));
        Assert.Equal(2, result.Strips.Count);
        Assert.InRange(result.EstimatedAngleDegrees, 2, 3);
        Assert.All(result.Strips, band =>
        {
            Assert.Equal(result.EstimatedAngleDegrees, band.EstimatedAngleDegrees);
            CheckFrames(band, 5);
        });
    }

    [Fact]
    public void Prior_repairs_a_double_span_when_only_one_gutter_is_weak()
    {
        var image = Sheet(200, 250, 4, weak: true, strongCentre: true);
        Assert.Equal(2, StripSplit.Detect(image).Count);
        var band = Assert.Single(StripSplit.DetectStripsDetailed(image, new(StripFormatPreset.Film120_6x7)).Strips);
        Assert.True(band.UsedDpFallback);
        CheckFrames(band, 4);
    }

    [Fact]
    public void Blank_ends_are_optional_and_an_interior_blank_is_preserved()
    {
        var image = Sheet(160, 180, 5, blanks: [0, 2, 4]);
        var raw = StripSplit.DetectStripsDetailed(image, new(TrimBlankEnds: false));
        Assert.Equal(5, Assert.Single(raw.Strips).Frames.Count);
        var band = Assert.Single(StripSplit.DetectStripsDetailed(image).Strips);
        Assert.Equal(3, band.Frames.Count);
        Assert.InRange(band.Frames[0].Y, 0.19, 0.21);
        Assert.InRange(band.Frames[^1].Y, 0.59, 0.61);
    }

    [Fact]
    public void A_quiet_but_textured_end_frame_is_preserved()
    {
        var image = Sheet(160, 180, 4);
        for (int y = 9; y <= 171; y++)
            for (int x = 20; x < 180; x++)
            {
                float pixel = image.Data[(y * image.Width + x) * 3];
                Set(image, x, y, 0.3f + 0.20f * (pixel - 0.48f));
            }
        CheckFrames(Assert.Single(StripSplit.DetectStripsDetailed(image).Strips), 4);
    }

    [Theory]
    [InlineData(0.98f, false)]
    [InlineData(0.02f, false)]
    [InlineData(0.98f, true)]
    [InlineData(0.02f, true)]
    public void Lettered_edges_are_removed_only_with_border_evidence(float surround, bool weak)
    {
        var image = Sheet(200, 217, 4, weak: weak);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < 42; x++)
            {
                float v = x < 20 ? surround : (y % 30 < 8 ? 0.97f : 0.13f);
                Set(image, x, y, v);
                Set(image, image.Width - 1 - x, y, v);
            }
        var options = new StripSplitOptions(StripFormatPreset.Film135);
        var raw = Assert.Single(StripSplit.DetectStripsDetailed(image, options with { TrimRebate = false }).Strips);
        var trimmed = Assert.Single(StripSplit.DetectStripsDetailed(image, options).Strips);
        CheckFrames(trimmed, 4);
        Assert.Equal(weak, trimmed.UsedDpFallback);
        Assert.True(raw.Frames[0].W > trimmed.Frames[0].W);
        Assert.All(trimmed.Frames, f =>
        {
            Assert.Equal(42.0 / 240, f.X, 5);
            Assert.Equal(156.0 / 240, f.W, 5);
        });
    }

    [Fact]
    public void Full_bleed_texture_is_neither_trimmed_nor_tiled_by_the_prior()
    {
        var image = new ImageBuffer(160, 600);
        var random = new Random(9);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                Set(image, x, y, 0.3f + 0.3f * random.NextSingle());
        var band = Assert.Single(StripSplit.DetectStripsDetailed(image, new(StripFormatPreset.Film135)).Strips);
        Assert.False(band.UsedDpFallback);
        Assert.Equal(new StripSplit.Rect(0, 0, 1, 1), Assert.Single(band.Frames));
    }

    [Theory]
    [InlineData(7, 20)]
    [InlineData(64, 80)]
    [InlineData(200, 600)]
    public void Empty_scan_never_produces_frames_or_a_rotation(int width, int height)
    {
        var image = new ImageBuffer(width, height);
        Array.Fill(image.Data, 0.2f);
        var result = StripSplit.DetectStripsDetailed(image, new(StripFormatPreset.Film135, EstimateTilt: true));
        Assert.Empty(result.Strips);
        Assert.Equal(0, result.EstimatedAngleDegrees);
    }

    private static void CheckFrames(StripDetectionBand band, int count, bool horizontal = false)
    {
        Assert.Equal(count, band.Frames.Count);
        for (int i = 0; i < count; i++)
        {
            var frame = band.Frames[i];
            double pos = horizontal ? frame.X : frame.Y;
            double size = horizontal ? frame.W : frame.H;
            Assert.InRange(Math.Abs(pos - (double)i / count), 0, 0.025);
            Assert.InRange(Math.Abs(pos + size - (double)(i + 1) / count), 0, 0.025);
        }
    }

    private static ImageBuffer Sheet(int width, int pitch, int count, int columns = 1,
        bool horizontal = false, bool weak = false, bool strongCentre = false, int[]? blanks = null)
    {
        int across = (width + 40) * columns, length = pitch * count;
        var image = horizontal ? new ImageBuffer(length, across) : new ImageBuffer(across, length);
        Array.Fill(image.Data, 0.02f);
        var random = new Random(2026);
        for (int column = 0; column < columns; column++)
            for (int row = 0; row < length; row++)
            {
                int offset = row % pitch;
                bool gap = Math.Min(offset, pitch - offset) < pitch / 20;
                bool faint = weak && !(strongCentre && Math.Abs(row - length / 2) < pitch / 10);
                for (int x = 0; x < width; x++)
                {
                    int c = column * (width + 40) + 20 + x;
                    float noise = random.NextSingle() - 0.5f;
                    float value = gap ? (faint ? 0.65f : 0.92f) + 0.006f * noise
                        : blanks?.Contains(row / pitch) == true ? 0.52f + 0.008f * noise
                        : weak ? 0.72f + 0.045f * noise : 0.48f + 0.35f * noise;
                    if (horizontal) Set(image, row, c, value);
                    else Set(image, c, row, value);
                }
            }
        return image;
    }

    private static void Set(ImageBuffer image, int x, int y, float value)
    {
        int i = 3 * (y * image.Width + x);
        image.Data[i] = image.Data[i + 1] = image.Data[i + 2] = value;
    }
}
