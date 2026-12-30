using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("GPU scheduler")]
public sealed class BoundedDownsampleRendererTests
{
    private static WorkingFrame Source(int w, int h)
    {
        var image = new ImageBuffer(w, h);
        var random = new Random(19);
        for (int i = 0; i < image.Data.Length; i++) image.Data[i] = .008f + .96f * random.NextSingle();
        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "band",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        return new(image, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.LegacyUncharacterizedPassthrough,
            new SourceDescriptor("band", "negative", encoding, "synthetic"));
    }

    [Theory]
    [InlineData(ColorPipelineVersion.ManagedV2, RenderWorkflowMode.Modern)]
    [InlineData(ColorPipelineVersion.LegacyV1, RenderWorkflowMode.CinemaDi)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Modern)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Darkroom)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.CinemaDi)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.CinemaDi, true)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Native, false, true)]
    [InlineData(ColorPipelineVersion.ManagedV2, RenderWorkflowMode.Modern, false, true, true)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Modern, false, false, true)]
    public void Spatial_bands_match_export_bits(ColorPipelineVersion version, RenderWorkflowMode workflow,
        bool digital = false, bool positive = false, bool mono = false)
    {
        var source = Source(403, 313);
        var p = new FrameParams
        {
            RenderWorkflow = workflow, ExposureEv = .21, OutputSpace = ColorSpaces.DisplayP3.Name,
            IsPositiveFilm = positive, Monochrome = mono, HdrPeakNits = digital || mono ? 812 : 0,
            Rotation = 2.3, FlipH = true, FlipV = true, QuarterTurns = 1, CropRect = (.03, .02, .93, .94),
            DistortionK1 = -.12, VignetteAmount = .5, SprocketEnabled = true, SprocketThreshold = .55,
            DustEnabled = true, DustSpots = [new(.34, .55, .022), new(.65, .3, .025,
                Mode: DustSpotMode.Clone, SourceX: .13, SourceY: .75)]
        };
        if (workflow == RenderWorkflowMode.CinemaDi) p.PrintLut = "or.vision2383.d65";
        if (digital) p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.DigitalCinema);
        Check(source, p, version, 157);
        p.OutputIntent = OutputIntent.None;
        Check(source, p, version, 1600);
    }

    private static void Check(WorkingFrame source, FrameParams p, ColorPipelineVersion version, int edge)
    {
        using var engine = new LittleCmsEngine();
        var previous = GpuAcceleration.Mode;
        try
        {
            GpuAcceleration.Mode = GpuAccelerationMode.Off;
            var expected = Resample.ResizeRendered(Pipeline.Render(source, p, version, engine), edge, false);
            foreach (int rows in new[] { 64, 256 })
            {
                var actual = BoundedDownsampleRenderer.Render(source, p, version, engine, edge, bandRows: rows);
                Assert.Equal(expected.Recipe, actual.Recipe);
                Assert.Equal(expected.Encoding, actual.Encoding);
                Assert.True(expected.Pixels.Data.AsSpan().SequenceEqual(actual.Pixels.Data));
            }
        }
        finally { GpuAcceleration.Mode = previous; }
    }

    [Fact]
    public void Streaming_reads_vertical_windows_and_observes_cancellation_before_next_band()
    {
        using var engine = new LittleCmsEngine();
        using var cancel = new CancellationTokenSource();
        int reads = 0;
        Assert.Throws<OperationCanceledException>(() => BoundedDownsampleRenderer.Render(3001, 63, b =>
        {
            Assert.Equal((0, 63), (b.Y0, b.Y1));
            Assert.InRange(b.X1 - b.X0, 256, 262);
            if (++reads == 2) cancel.Cancel();
            return Source(b.X1 - b.X0, 63);
        }, new FrameParams { QuarterTurns = 1 }, ColorPipelineVersion.ManagedV2, engine, 1600, cancel.Token));
        Assert.Equal(2, reads);
    }
}
