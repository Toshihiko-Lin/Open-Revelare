using System.Runtime.InteropServices;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

/// <summary>
/// <see cref="Resample.ToLongEdge"/>, the export's scaler. Its whole reason to exist is that the
/// requested size is a requirement rather than a suggestion, so that is what most of this asserts;
/// the rest pins the two properties an export would otherwise lose quietly — a flat field staying
/// flat, and the picture not sliding half a pixel.
/// </summary>
[Collection("GPU scheduler")]
public sealed class ExactResampleTests
{
    private static ImageBuffer Fill(int w, int h, Func<int, int, (float R, float G, float B)> f)
    {
        var img = new ImageBuffer(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = f(x, y);
                int i = (y * w + x) * 3;
                img.Data[i] = r; img.Data[i + 1] = g; img.Data[i + 2] = b;
            }
        return img;
    }

    private static ImageBuffer Flat(int w, int h, float v) => Fill(w, h, (_, _) => (v, v, v));

    private static RenderedFrame Frame(ImageBuffer pixels, ColorProfileRef profile,
        RenderSignalKind signal = RenderSignalKind.DisplayReferred,
        ColorPipelineVersion version = ColorPipelineVersion.DiV3,
        TransferState? transfer = null)
    {
        bool display = signal == RenderSignalKind.DisplayReferred;
        var encoding = new CharacterizedPixelEncoding(profile,
            display ? ColorReference.DisplayReferred : ColorReference.SceneReferred,
            transfer ?? (display ? TransferState.ProfileEncoded : TransferState.LinearInProfilePrimaries),
            display ? NumericRange.Normalized : NumericRange.Extended);
        var recipe = new OutputRecipe(version, profile, RenderingIntent.RelativeColorimetric,
            false, "resample fixture", "", false) { SignalKind = signal };
        return version == ColorPipelineVersion.LegacyV1
            ? new RenderedFrame(pixels, encoding, recipe, new RenderFingerprint.Unavailable(
                FingerprintUnavailableReason.LegacyPipelineHasNoVersionedRecipe))
            : new RenderedFrame(pixels, encoding, recipe, RenderFingerprint.ComputeManaged(pixels, encoding, recipe));
    }

    [Fact]
    public void ResizeRendered_averages_srgb_checkerboard_in_linear_light()
    {
        var pixels = Fill(8, 6, (x, y) =>
        {
            float v = (x + y) % 2;
            return (v, v, v);
        });
        var resized = Resample.ResizeRendered(Frame(pixels, BuiltInColorProfiles.Srgb()), 4, false);
        Assert.Equal((4, 3), (resized.Pixels.Width, resized.Pixels.Height));
        Assert.All(resized.Pixels.Data, v => Assert.Equal(Srgb.LinearToSrgb(.5f), v, 1e-5f));
    }

    [Fact]
    public void ResizeRendered_handles_display_p3_adobe_rgb_rec709_hdr_and_cineon_correctly()
    {
        var pair = Fill(2, 1, (x, _) => (x, x * .5f, .125f + .5f * x));
        void CheckCurve(ColorProfileRef profile, float gamma, ColorPipelineVersion version = ColorPipelineVersion.DiV3)
        {
            float Decode(float v) => gamma == 0 ? Srgb.SrgbToLinear(v) : MathF.Pow(v, gamma);
            float Encode(float v) => gamma == 0 ? Srgb.LinearToSrgb(v) : MathF.Pow(v, 1 / gamma);
            var result = Resample.ResizeRendered(Frame(pair, profile, version: version), 1, false);
            for (int c = 0; c < 3; c++)
            {
                float mean = (Decode(pair.Data[c]) + Decode(pair.Data[c + 3])) * .5f;
                Assert.Equal(Encode(mean), result.Pixels.Data[c], 3e-5f);
            }
        }
        CheckCurve(BuiltInColorProfiles.DisplayP3(), 0);
        CheckCurve(BuiltInColorProfiles.AdobeRgb(), 563f / 256);
        CheckCurve(BuiltInColorProfiles.Rec709(), 2.4f);
        CheckCurve(BuiltInColorProfiles.DciP3(), 2.6f);
        CheckCurve(BuiltInColorProfiles.LegacyPrintLutOutput(ColorSpaces.DisplayP3), 2.4f, ColorPipelineVersion.LegacyV1);
        CheckCurve(BuiltInColorProfiles.LegacyLinearStage2Output(ColorSpaces.AdobeRgb), 563f / 256, ColorPipelineVersion.LegacyV1);

        var extended = Fill(2, 1, (x, _) => (1f + 2 * x, -.5f * x, x));
        var unknown = ColorProfileRef.Create("unknown"u8, "sRGB", ProfileRole.Output,
            new ProfileSource.Embedded("fixture", "TIFF"));
        foreach (var frame in new[]
        {
            Frame(extended, BuiltInColorProfiles.LinearExtendedSrgb(), RenderSignalKind.ExtendedLinearCarrier),
            Frame(extended, BuiltInColorProfiles.LinearAcesCg(), RenderSignalKind.PositiveSceneLinear),
            Frame(extended, BuiltInColorProfiles.Srgb(), RenderSignalKind.ReconstructedSceneLinear),
            Frame(extended, BuiltInColorProfiles.Srgb(), RenderSignalKind.CineonPrintingDensityLog,
                transfer: TransferState.ProfileEncoded),
            Frame(extended, BuiltInColorProfiles.LinearExtendedSrgb()),
            Frame(extended, BuiltInColorProfiles.LinearAcesCg()),
            Frame(extended, unknown),
        })
            Assert.Equal(new[] { 2f, -.25f, .5f }, Resample.ResizeRendered(frame, 1, false).Pixels.Data);
    }

    [Fact]
    public void ResizeRendered_is_reference_noop_when_size_unchanged()
    {
        var frame = Frame(Flat(9, 5, .1234567f), BuiltInColorProfiles.Srgb());
        Assert.Same(frame, Resample.ResizeRendered(frame, 9, true));
        Assert.Same(frame, Resample.ResizeRendered(frame, 12, false));
        Assert.All(frame.Pixels.Data, v => Assert.Equal(.1234567f, v));
    }

    [Fact]
    public void ResizeRendered_does_not_mutate_source_pixels()
    {
        var frame = Frame(Fill(21, 13, (x, y) => (x / 20f, y / 12f, .23456f)), BuiltInColorProfiles.Srgb());
        var original = (float[])frame.Pixels.Data.Clone();
        Resample.ResizeRendered(frame, 7, false);
        Assert.Equal(original, frame.Pixels.Data);
    }

    [Theory]
    [InlineData(1, 12, 5)]
    [InlineData(12, 1, 5)]
    [InlineData(1, 7, 19)]
    [InlineData(7, 5, 19)]
    public void ResizeRendered_handles_vertical_only_and_upscale_paths(int width, int height, int edge)
    {
        var pixels = Fill(width, height, (x, y) => ((x + y) % 2, x / 12f, y / 12f));
        var frame = Frame(pixels, BuiltInColorProfiles.DisplayP3());
        var linear = new ImageBuffer(width, height, (float[])pixels.Data.Clone());
        OutputRender.Decode(linear.Data, ColorSpaces.DisplayP3);
        var (dw, dh) = Resample.LongEdgeSize(width, height, edge, true);
        var expected = Resample.ResizeOnCpu(linear, dw, dh);
        OutputRender.Encode(expected, ColorSpaces.DisplayP3);
        var actual = Resample.ResizeRendered(frame, edge, true);
        Assert.Equal(expected, actual.Pixels.Data);
        Assert.All(actual.Pixels.Data, v => Assert.InRange(v, 0f, 1f));
    }

    [Theory]
    [InlineData(3001, 63, 1600)]
    [InlineData(513, 337, 200)]
    [InlineData(128, 96, 32)]
    [InlineData(71, 43, 71)]
    [InlineData(47, 83, 153)]
    [InlineData(1, 37, 19)]
    [InlineData(37, 1, 19)]
    public void RenderedBandResampler_is_bit_exact_with_ResizeRendered(int width, int height, int edge)
    {
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var random = new Random(2718);
            var pixels = Fill(width, height, (_, _) => (random.NextSingle(), random.NextSingle(), random.NextSingle()));
            var linear = Fill(width, height, (_, _) => (random.NextSingle() * 4, random.NextSingle() - .5f, random.NextSingle()));
            foreach (var source in new[] { pixels, linear })
            {
                source.SourceQuantisationStep = 1d / 4095;
                source.RawWhiteLevel = 4095;
            }
            foreach (var frame in new[]
            {
                Frame(pixels, BuiltInColorProfiles.Srgb(), version: ColorPipelineVersion.ManagedV2),
                Frame(pixels, BuiltInColorProfiles.DisplayP3()),
                Frame(pixels, BuiltInColorProfiles.AdobeRgb()),
                Frame(pixels, BuiltInColorProfiles.Rec709()),
                Frame(pixels, BuiltInColorProfiles.DciP3()),
                Frame(pixels, BuiltInColorProfiles.LegacyPrintLutOutput(ColorSpaces.Srgb), version: ColorPipelineVersion.LegacyV1),
                Frame(pixels, BuiltInColorProfiles.LegacyLinearStage2Output(ColorSpaces.DisplayP3), version: ColorPipelineVersion.LegacyV1),
                Frame(linear, BuiltInColorProfiles.LinearExtendedSrgb(), RenderSignalKind.ExtendedLinearCarrier),
                Frame(linear, BuiltInColorProfiles.LinearAcesCg(), RenderSignalKind.PositiveSceneLinear),
                Frame(linear, BuiltInColorProfiles.LinearAcesCg(), RenderSignalKind.ReconstructedSceneLinear),
                Frame(linear, BuiltInColorProfiles.LinearAcesCg(), RenderSignalKind.CineonPrintingDensityLog),
            })
            {
                var expected = Resample.ResizeRendered(frame, edge, true);
                foreach (int bandHeight in new[] { 1, 13, 17, 64, 256 })
                {
                    var bands = new RenderedBandResampler(width, height, edge, true, frame.Encoding, frame.Recipe);
                    Assert.Equal(ReferenceEquals(expected, frame), bands.IsNoOp);
                    Assert.Equal((expected.Pixels.Width, expected.Pixels.Height), (bands.TargetWidth, bands.TargetHeight));
                    for (int y = 0; y < height; y += bandHeight)
                    {
                        var band = new ImageBuffer(width, Math.Min(bandHeight, height - y));
                        if (y == 0) band.InheritSourceFrom(frame.Pixels);
                        Array.Copy(frame.Pixels.Data, y * width * 3, band.Data, 0, band.Data.Length);
                        bands.AddRows(y, band);
                    }
                    var actual = bands.Finish();
                    Assert.Same(actual, bands.Finish());
                    Assert.Equal(expected.Encoding, actual.Encoding);
                    Assert.Equal(expected.Recipe, actual.Recipe);
                    Assert.Equal(frame.Pixels.SourceQuantisationStep, actual.Pixels.SourceQuantisationStep);
                    Assert.Equal(frame.Pixels.RawWhiteLevel, actual.Pixels.RawWhiteLevel);
                    Assert.True(MemoryMarshal.AsBytes(expected.Pixels.Data.AsSpan()).SequenceEqual(
                        MemoryMarshal.AsBytes(actual.Pixels.Data.AsSpan())), $"{frame.OutputProfile}, band height {bandHeight}");
                    Assert.Equal(expected.Fingerprint, actual.Fingerprint);
                }
            }
        }
        finally { GpuAcceleration.Mode = previous; }
    }

    [Fact]
    public void RenderedBandResampler_requires_complete_ordered_rows_and_accepts_growing_bands()
    {
        var frame = Frame(Flat(8, 5, .75f), BuiltInColorProfiles.Srgb());
        var bands = new RenderedBandResampler(8, 5, 4, false, frame.Encoding, frame.Recipe);
        Assert.Throws<ArgumentOutOfRangeException>(() => bands.AddRows(1, Flat(8, 1, 0)));
        Assert.Throws<ArgumentException>(() => bands.AddRows(0, new ImageBuffer(8, 0)));
        Assert.Throws<ArgumentException>(() => bands.AddRows(0, Flat(7, 1, 0)));
        bands.AddRows(0, Flat(8, 1, .75f));
        Assert.Throws<ArgumentException>(() => bands.AddRows(1, frame.Pixels));
        Assert.Throws<InvalidOperationException>(() => bands.Finish());
        bands.AddRows(1, Flat(8, 4, .75f));
        var template = new RenderedFrame(frame.Pixels, frame.Encoding, frame.Recipe,
            new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));
        var actual = bands.Finish(template);
        Assert.Equal(template.Fingerprint, actual.Fingerprint);
        Assert.Equal(Resample.ResizeRendered(frame, 4, false).Pixels.Data, actual.Pixels.Data);
    }

    [Theory]
    // The case that motivated this: an integer box factor lands on 1943 here, not 2048.
    [InlineData(5832, 3888, 2048, 2048, 1365)]
    [InlineData(3888, 5832, 2048, 1365, 2048)]
    [InlineData(6000, 6000, 1024, 1024, 1024)]
    public void Puts_the_long_edge_exactly_where_it_was_asked(
        int w, int h, int longEdge, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), Resample.LongEdgeSize(w, h, longEdge, allowUpscale: false));
    }

    /// <summary>What the buffer comes back as must be what the dialog was told it would be.</summary>
    [Theory]
    [InlineData(729, 486, 256)]
    [InlineData(486, 729, 256)]
    [InlineData(400, 300, 900)]
    public void Delivers_the_size_it_reports(int w, int h, int longEdge)
    {
        var (pw, ph) = Resample.LongEdgeSize(w, h, longEdge, allowUpscale: true);

        ImageBuffer scaled = Resample.ToLongEdge(Flat(w, h, 0.5f), longEdge, allowUpscale: true);

        Assert.Equal((pw, ph), (scaled.Width, scaled.Height));
        Assert.Equal(longEdge, Math.Max(scaled.Width, scaled.Height));
    }

    [Fact]
    public void Leaves_a_picture_that_is_already_smaller_alone()
    {
        ImageBuffer src = Flat(800, 600, 0.25f);

        // Reference identity, not just equal pixels: callers skip work on it.
        Assert.Same(src, Resample.ToLongEdge(src, 2048, allowUpscale: false));
    }

    [Fact]
    public void Enlarges_it_when_upscaling_is_allowed()
    {
        ImageBuffer src = Flat(800, 600, 0.25f);

        ImageBuffer up = Resample.ToLongEdge(src, 1600, allowUpscale: true);

        Assert.Equal((1600, 1200), (up.Width, up.Height));
    }

    /// <summary>
    /// The claim in the doc comment: a request that happens to be an integer factor is the box
    /// average, so switching the export over to this changed the SIZE it can hit and nothing about
    /// what an already-achievable size produces.
    /// </summary>
    [Fact]
    public void Reproduces_the_box_average_on_an_integer_factor()
    {
        ImageBuffer src = Fill(64, 48, (x, y) => (x / 64f, y / 48f, (x + y) / 112f));

        ImageBuffer box = Resample.Box(src, 16);
        ImageBuffer exact = Resample.ToLongEdge(src, 16, allowUpscale: false);

        Assert.Equal((box.Width, box.Height), (exact.Width, exact.Height));
        for (int i = 0; i < box.Data.Length; i++)
            Assert.Equal(box.Data[i], exact.Data[i], 6);
    }

    [Theory]
    [InlineData(320)]    // down
    [InlineData(1280)]   // up
    public void Keeps_a_flat_field_flat(int longEdge)
    {
        ImageBuffer scaled = Resample.ToLongEdge(Flat(640, 480, 0.375f), longEdge, allowUpscale: true);

        foreach (float v in scaled.Data) Assert.Equal(0.375f, v, 5);
    }

    /// <summary>
    /// A half-pixel shift is the classic enlargement bug and it is invisible on anything but a
    /// pattern: a mirror-symmetric source must stay mirror-symmetric, whichever way it is scaled.
    /// </summary>
    [Theory]
    [InlineData(90)]
    [InlineData(300)]
    public void Does_not_slide_the_picture_sideways(int longEdge)
    {
        ImageBuffer src = Fill(120, 40, (x, _) =>
        {
            float v = Math.Min(x, 119 - x) / 60f;      // symmetric about the centre
            return (v, v, v);
        });

        ImageBuffer scaled = Resample.ToLongEdge(src, longEdge, allowUpscale: true);

        for (int y = 0; y < scaled.Height; y++)
            for (int x = 0; x < scaled.Width / 2; x++)
            {
                int left = (y * scaled.Width + x) * 3;
                int right = (y * scaled.Width + (scaled.Width - 1 - x)) * 3;
                Assert.Equal(scaled.Data[left], scaled.Data[right], 5);
            }
    }

    /// <summary>
    /// The lattice travels with the pixels (<see cref="ImageBuffer.SourceQuantisationStep"/>): it
    /// describes the FILE, and resizing rearranges samples without telling us more about the film.
    /// </summary>
    [Fact]
    public void Carries_the_source_quantisation_step()
    {
        ImageBuffer src = Flat(640, 480, 0.5f);
        src.SourceQuantisationStep = 1.0 / 255.0;

        Assert.Equal(src.SourceQuantisationStep,
                     Resample.ToLongEdge(src, 320, allowUpscale: false).SourceQuantisationStep);
    }
}
