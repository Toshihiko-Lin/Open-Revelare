using Avalonia.Media;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using Xunit;

namespace OpenRevelare.Tests;

/// <summary>
/// <see cref="WaveformData"/>: the binning, not the drawing. What has to hold is that a column of
/// the plot really is that column of the picture — the whole reason the waveform is worth having
/// next to the histogram is that it keeps the horizontal position a histogram throws away.
/// </summary>
public sealed class WaveformDataTests
{
    private static float[] Fill(int w, int h, Func<int, int, (float R, float G, float B)> f)
    {
        var data = new float[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = f(x, y);
                int i = (y * w + x) * 3;
                data[i] = r; data[i + 1] = g; data[i + 2] = b;
            }
        return data;
    }

    private static int Busiest(float[] channel, int column, int levels)
    {
        int best = 0;
        for (int level = 1; level < levels; level++)
            if (channel[column * levels + level] > channel[column * levels + best]) best = level;
        return best;
    }

    [Theory]
    [InlineData(517, 256, 160, true)]
    [InlineData(103, 17, 23, false)]
    [InlineData(1, 256, 1, true)]
    public void Cineon_columns_match_serial_bins_and_signed_counts(int width, int columns, int levels, bool luma)
    {
        var raw = new ImageBuffer(width, 37);
        var random = new Random(42);
        for (int i = 0; i < raw.Data.Length; i++) raw.Data[i] = random.NextSingle() * 2 - .5f;
        float[] special = [float.NaN, float.NegativeInfinity, float.PositiveInfinity, 0, 1, .5f,
            float.MaxValue, float.MaxValue, -float.MaxValue];
        special.CopyTo(raw.Data, 0);
        var wave = WaveformData.FromCineonLog(raw, columns, levels, luma);
        columns = Math.Min(width, columns);
        levels = Math.Max(2, levels);
        int Bin(float value) => (int)Math.Clamp(value * levels, 0, levels - 1);
        var bins = Enumerable.Range(0, 4).Select(_ => new float[columns * levels]).ToArray();
        int under = 0, over = 0, total = 0;
        var data = raw.Data;
        for (int y = 0; y < raw.Height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 3;
            int cell = ((x + 1) * columns - 1) / width * levels;
            for (int c = 0; c < 3; c++)
            {
                float v = data[i + c];
                if (!float.IsFinite(v)) continue;
                total++;
                if (v < 0) under++;
                if (v > 1) over++;
                bins[c][cell + Bin(v)]++;
            }
            if (luma && float.IsFinite(data[i] + data[i + 1] + data[i + 2]))
                bins[3][cell + Bin((float)(.2126 * data[i] + .7152 * data[i + 1] + .0722 * data[i + 2]))]++;
        }
        Assert.Equal(bins[0], wave.R);
        Assert.Equal(bins[1], wave.G);
        Assert.Equal(bins[2], wave.B);
        if (luma) Assert.Equal(bins[3], wave.L);
        else Assert.Null(wave.L);
        Assert.Equal((under, over, total), (wave.UnderflowCount, wave.OverflowCount, wave.TotalSamples));
        Assert.Equal(under * 100f / total, wave.UnderflowPercent);
        Assert.Equal(over * 100f / total, wave.OverflowPercent);
    }

    [Fact]
    public void Puts_every_sample_of_a_flat_field_on_one_level()
    {
        WaveformData d = WaveformData.FromBuffer(Fill(64, 32, (_, _) => (0.5f, 0.5f, 0.5f)), 64, 32);

        int level = Busiest(d.G, column: 10, d.Levels);
        Assert.Equal(d.Levels / 2, level);
        // Everything in that column landed there: 64 px over 64 columns is one source column of 32.
        Assert.Equal(32f, d.G[10 * d.Levels + level]);
    }

    /// <summary>The property a histogram cannot show: WHERE in the frame a level sits.</summary>
    [Fact]
    public void Keeps_the_horizontal_position()
    {
        // Black on the left, white on the right.
        WaveformData d = WaveformData.FromBuffer(
            Fill(128, 16, (x, _) => x < 64 ? (0f, 0f, 0f) : (1f, 1f, 1f)), 128, 16);

        Assert.Equal(0, Busiest(d.R, column: 4, d.Levels));
        Assert.Equal(d.Levels - 1, Busiest(d.R, column: d.Columns - 4, d.Levels));
    }

    /// <summary>A cast is the channels separating vertically; a neutral is the three on top of each
    /// other. That is what makes it readable at a glance, so it is worth an assertion.</summary>
    [Fact]
    public void Separates_the_channels_of_a_tinted_frame()
    {
        WaveformData d = WaveformData.FromBuffer(
            Fill(64, 16, (_, _) => (0.75f, 0.5f, 0.25f)), 64, 16);

        Assert.True(Busiest(d.R, 8, d.Levels) > Busiest(d.G, 8, d.Levels));
        Assert.True(Busiest(d.G, 8, d.Levels) > Busiest(d.B, 8, d.Levels));
    }

    [Fact]
    public void Luma_uses_weighted_pixels_and_preserves_horizontal_position()
    {
        float[] pixels = Fill(16, 8, (x, _) => x < 8 ? (1f, 0f, 0f) : (0f, 1f, 0f));
        WaveformData scope = WaveformData.FromBuffer(pixels, 16, 8, levels: 100, includeLuma: true);

        float[] luma = Assert.IsType<float[]>(scope.L);
        Assert.Equal(21, Busiest(luma, 2, scope.Levels));
        Assert.Equal(71, Busiest(luma, 13, scope.Levels));
        Assert.Null(WaveformData.FromBuffer(pixels, 16, 8).L);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Parade_traces_brighten_with_density_and_dense_cores_turn_white(int channel)
    {
        Assert.Equal(0u, WaveformView.ParadeTracePixel(channel, 0f));
        Color sparse = Color.FromUInt32(WaveformView.ParadeTracePixel(channel, 0.001f));
        Color medium = Color.FromUInt32(WaveformView.ParadeTracePixel(channel, 0.02f));
        Color dense = Color.FromUInt32(WaveformView.ParadeTracePixel(channel, 1f));

        Assert.True(sparse.A > 0 && sparse.A < medium.A && medium.A < dense.A);
        Assert.True(medium.R > sparse.R && medium.G > sparse.G && medium.B > sparse.B);
        if (channel < 3)
            Assert.True(Math.Max(medium.R, Math.Max(medium.G, medium.B)) - Math.Min(medium.R, Math.Min(medium.G, medium.B)) > 30);
        Assert.Equal(Colors.White, dense);
    }

    [Theory]
    [InlineData(2f)]       // an extended render's highlight
    [InlineData(float.PositiveInfinity)]
    public void Pins_values_above_white_to_the_top_row(float value)
    {
        WaveformData d = WaveformData.FromBuffer(Fill(32, 8, (_, _) => (value, value, value)), 32, 8);

        Assert.Equal(d.Levels - 1, Busiest(d.B, 4, d.Levels));
    }

    [Fact]
    public void Pins_negatives_and_nan_to_the_bottom_row()
    {
        WaveformData d = WaveformData.FromBuffer(
            Fill(32, 8, (_, _) => (-0.5f, float.NaN, 0f)), 32, 8);

        Assert.Equal(0, Busiest(d.R, 4, d.Levels));
        Assert.Equal(0, Busiest(d.G, 4, d.Levels));
    }

    /// <summary>A picture narrower than the plot must not leave empty columns between its samples,
    /// which would read as gaps in the frame.</summary>
    [Fact]
    public void Never_asks_for_more_columns_than_the_picture_has()
    {
        WaveformData d = WaveformData.FromBuffer(Fill(40, 8, (_, _) => (0.5f, 0.5f, 0.5f)), 40, 8);

        Assert.Equal(40, d.Columns);
        for (int column = 0; column < d.Columns; column++)
            Assert.True(d.G[column * d.Levels + Busiest(d.G, column, d.Levels)] > 0f);
    }
}
