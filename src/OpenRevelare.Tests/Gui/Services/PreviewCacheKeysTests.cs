using OpenRevelare.ColorManagement;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class PreviewCacheKeysTests
{
    [Fact]
    public void Disabled_repairs_ignore_mask_and_path_until_enabled()
    {
        var p = new FrameParams { DustEnabled = false };
        var disabled = PreviewParametersKey.CreateFilm(p);
        var path = Enumerable.Repeat((.4, .2), 6000).ToArray();
        p.DustSpots.Add(new(.4, .2, .02, Path: path));
        p.AutomaticDustMask = new DustMask(64, 48, (0, 0, 1, 1), [new(12, 10, 13)]);
        Assert.Equal(disabled, PreviewParametersKey.CreateFilm(p));
        p.DustEnabled = true;
        var enabled = PreviewParametersKey.CreateFilm(p);
        Assert.NotEqual(disabled, enabled);
        path[^1] = (.4, .3);
        Assert.NotEqual(enabled, PreviewParametersKey.CreateFilm(p));
        path[^1] = (.4, .2);
        p.AutomaticDustMask = null;
        Assert.NotEqual(enabled, PreviewParametersKey.CreateFilm(p));
    }

    [Fact]
    public void Only_active_controls_affect_the_render_and_neither_mode_invalidates_film()
    {
        var p = new FrameParams();
        var cache = new FilmPreviewCache(() => 2L << 30);
        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "cache",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        var source = new WorkingFrame(new ImageBuffer(8, 8, Enumerable.Repeat(.2f, 192).ToArray()),
            WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.LegacyUncharacterizedPassthrough,
            new SourceDescriptor("cache", "cache", encoding, "synthetic"));
        const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
        var first = cache.GetOrPrepareFilm(source, p, version, default);
        var film = PreviewParametersKey.Film(p, version);
        var modern = PreviewParametersKey.Render(p, version);
        p.PrintExposureEv = .8; p.PrinterLights[1] = 4; p.PrintContrast = .5; p.PrintLut = "stock";
        p.CinemaDiSettings.Finish.CurvePointsB.Add((.2, .6));
        Assert.Equal(modern, PreviewParametersKey.Render(p, version));
        p.Vibrance = .4;
        Assert.NotEqual(modern, PreviewParametersKey.Render(p, version));
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var di = PreviewParametersKey.Render(p, version);
        p.WbGains[0] = .7; p.ExposureEv = 1; p.Contrast = -.5; p.Vibrance = .8;
        p.ModernSettings.Finish.BlackPoint = .1;
        Assert.Equal(di, PreviewParametersKey.Render(p, version));
        p.PrintContrast = -.5;
        Assert.NotEqual(di, PreviewParametersKey.Render(p, version));
        Assert.Equal(film, PreviewParametersKey.Film(p, version));
        Assert.Same(first, cache.GetOrPrepareFilm(source, p, version, default));
        Assert.Equal(1, cache.Preparations);
        Assert.NotEqual(new PresentationCacheKey(di, false, 0, 1, false), new PresentationCacheKey(di, true, 0, 1, false));
    }

    [Fact]
    public void Keys_freeze_nested_physical_payloads_and_canonicalize_numbers()
    {
        var p = new FrameParams { DustEnabled = true, EmbeddedLens = new("test", Warp: [[0d, double.NaN]]), CalibrationOverride = new() };
        var first = PreviewParametersKey.CreateFilm(p);
        p.Rotation = -0d; p.EmbeddedLens.Warp![0][0] = -0d;
        Assert.Equal(first, PreviewParametersKey.CreateFilm(p.Clone()));
        Assert.NotEqual(first, PreviewParametersKey.CreateFilm(p, ColorPipelineVersion.ManagedV2));
        foreach (Action<FrameParams> change in new Action<FrameParams>[]
        {
            q => q.CalibrationOverride!.Calibration.DMaxPerChannel[0] += .1,
            q => q.EmbeddedLens!.Warp![0][1] = 1, q => q.CropRect = (0, 0, .5, .5),
            q => q.DustSpots.Add(new(.1, .1, .05, Path: [(.1, .2), (.3, .4)])),
            q => q.DMinPerChannel[1] = .3, q => q.DecoupleMatrix = new double[3, 3],
        })
        {
            var q = p.Clone();
            change(q);
            Assert.NotEqual(first, PreviewParametersKey.CreateFilm(q));
        }
    }
}
