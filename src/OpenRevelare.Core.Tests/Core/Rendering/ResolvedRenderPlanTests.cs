using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ResolvedRenderPlanTests
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;
    private const ColorPipelineVersion V2 = ColorPipelineVersion.ManagedV2;
    private const ColorPipelineVersion V1 = ColorPipelineVersion.LegacyV1;
    private const RenderWorkflowMode Modern = RenderWorkflowMode.Modern;
    private const RenderWorkflowMode Cinema = RenderWorkflowMode.CinemaDi;
    private const RenderWorkflowMode Paper = RenderWorkflowMode.Darkroom;

    [Theory]
    [InlineData(V1, Modern)]
    [InlineData(V1, Cinema, true)]
    [InlineData(V2, Modern, true)]
    [InlineData(V2, Cinema, false, false, 1000)]
    [InlineData(V2, Modern, false, true)]
    [InlineData(V2, Modern, true, true)]
    [InlineData(Di, Modern, true, true, 1000)]
    [InlineData(Di, Modern)]
    [InlineData(Di, Modern, false, true, 1000)]
    [InlineData(Di, Cinema, false, false, 1000)]
    [InlineData(Di, Cinema, true)]
    [InlineData(Di, Paper, false, false, 1000)]
    [InlineData(Di, Paper, true)]
    [InlineData(Di, Cinema, false, false, 0, OutputIntent.None)]
    public void Full_prepared_and_regional_renders_agree(ColorPipelineVersion version, RenderWorkflowMode mode,
        bool mono = false, bool positive = false, int peak = 0, OutputIntent intent = OutputIntent.Basic)
    {
        using var cmm = new LittleCmsEngine();
        var source = DiV3PipelineTests.Negative();
        var p = new FrameParams
        {
            RenderWorkflow = mode, Monochrome = mono, IsPositiveFilm = positive, HdrPeakNits = peak,
            PositiveWhiteReferenceSet = positive, PositiveBlackReferenceSet = positive,
            DMaxPerChannel = [1.7, 1.5, 1.6],
            OutputIntent = intent, PrintLut = mode == Cinema ? "or.vision2383.d65" : "",
            PrintExposureEv = .25, PrinterLights = [2, -1, 3], ExposureEv = .3, WbGains = [1.2, 1, .9],
            DMinPerChannel = [.1, .2, .3], CalibrationOverride = new()
            {
                Calibration = new() { DMinPerChannel = [.05, .1, .15] },
            },
        };
        var full = Pipeline.Render(source, p, version, cmm);
        var film = Pipeline.PrepareFilm(source, p, version);
        Equal(full, Pipeline.RenderPreparedFilm(film, p, version, cmm));
        Equal(full, RegionRender.Render(source, p, new(0, 0, 1, 1), version, cmm).Frame);
        var sdr = Pipeline.RenderSdrRendition(source, p, version, cmm);
        if (peak > 0 && mode != Paper)
        {
            var pair = Pipeline.RenderHdrWithSdrBase(source, p, version, cmm, ColorSpaces.Srgb);
            Equal(full, pair.Master);
            var template = Pipeline.Render(source, p.SdrRendition(version: version), version, cmm);
            Equal(HdrGainMap.ColourMatchedSdrBase(template, full, ColorSpaces.Srgb), pair.SdrBase);
            Equal(pair.SdrBase, sdr);
        }
        else Equal(full, sdr);
        Assert.Equal(peak, p.HdrPeakNits);
        Assert.Equal(mode, p.RenderWorkflow);
        Assert.Equal(.1, p.DMinPerChannel[0]);
        Assert.NotNull(p.CalibrationOverride);
    }

    [Fact]
    public void Legacy_patch_preserves_the_stored_workflow_colour_balance_gate()
    {
        var source = DiV3PipelineTests.Negative();
        var p = new FrameParams { IsPositiveFilm = true, RenderWorkflow = Cinema };
        var roi = new RegionRender.Roi(0, 0, 1, 1);
        var expected = RegionRender.Render(source, p, roi, V1, null).Frame;
        p.ColorBalanceMidtones = [.13, -.06];
        Equal(expected, RegionRender.Render(source, p, roi, V1, null).Frame);
        Assert.Equal(expected.Pixels.Data, RegionRender.Render(source.Pixels, p, roi).Image.Data);
        Assert.True(p.HasColorBalance);
    }

    [Theory]
    [InlineData(V1)]
    [InlineData(V2)]
    [InlineData(Di)]
    public void Each_entry_copies_the_stored_grade_exactly_once(ColorPipelineVersion version)
    {
        using var cmm = new LittleCmsEngine();
        var source = DiV3PipelineTests.Negative();
        var p = new FrameParams { Monochrome = true, DustEnabled = false, HdrPeakNits = version == V1 ? 0 : 1000 };
        var film = Pipeline.PrepareFilm(source, p, version);

        // Clone copies even dormant repair paths. A large path makes each resolution
        // (or a separate clone downstream) observable without production counters.
        const int count = 262144;
        const int bytes = count * 2 * sizeof(double);
        p.DustSpots.Add(new(.5, .5, .01, Path: new (double, double)[count]));
        void OneCopy(Action render)
        {
            render();
            long before = GC.GetAllocatedBytesForCurrentThread();
            render();
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, bytes, 2 * bytes - 1);
        }
        OneCopy(() => Pipeline.Render(source, p, version, cmm));
        OneCopy(() => Pipeline.ProcessFrame(source.Pixels, p, version));
        OneCopy(() => Pipeline.PrepareFilm(source, p, version));
        OneCopy(() => Pipeline.RenderPreparedFilm(film, p, version, cmm));
        OneCopy(() => Pipeline.RenderSdrRendition(source, p, version, cmm));
        OneCopy(() => Pipeline.RenderForDelivery(source, p, version, cmm, ExportDeliveryIntent.Finished));
        OneCopy(() => RegionRender.Render(source, p, new(0, 0, 1, 1), version, cmm));
        if (version != V1)
            OneCopy(() => Pipeline.RenderHdrWithSdrBase(source, p, version, cmm, ColorSpaces.Srgb));
    }

    private static void Equal(RenderedFrame expected, RenderedFrame actual)
    {
        Assert.Equal(expected.Pixels.Data.Select(BitConverter.SingleToInt32Bits),
            actual.Pixels.Data.Select(BitConverter.SingleToInt32Bits));
        Assert.Equal(expected.Encoding, actual.Encoding);
        Assert.Equal(expected.Recipe, actual.Recipe);
        Assert.Equal(expected.Fingerprint, actual.Fingerprint);
    }
}
