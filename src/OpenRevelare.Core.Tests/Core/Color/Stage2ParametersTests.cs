using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public class Stage2ParametersTests
{
    [Fact]
    public void LightScaling_applies_WB_tolerance_and_suppresses_slide_exposure()
    {
        const double tolerance = 1e-8 + 1e-5;
        var cal = new FrameParams
        {
            WbGains = new[] { 1.0 + tolerance - 1e-10, 1.0 - tolerance + 1e-10, 1.0 },
        };

        Stage2LightScaling scaling = Stage2LightScaling.From(cal);
        Assert.False(scaling.DoWhiteBalance);
        Assert.False(scaling.DoExposure);
        Assert.False(scaling.HasAny);

        cal.WbGains[0] = 1.0 + tolerance + 1e-10;
        scaling = Stage2LightScaling.From(cal);
        Assert.True(scaling.DoWhiteBalance);
        Assert.True(scaling.HasAny);
        Assert.Equal((float)cal.WbGains[0], scaling.Wb0);
        Assert.Equal((float)cal.WbGains[1], scaling.Wb1);
        Assert.Equal((float)cal.WbGains[2], scaling.Wb2);

        cal.WbGains[0] = 1.0;
        cal.ExposureEv = -0.7;
        scaling = Stage2LightScaling.From(cal);
        Assert.False(scaling.DoWhiteBalance);
        Assert.True(scaling.DoExposure);
        Assert.True(scaling.HasAny);
        Assert.Equal((float)Math.Pow(2.0, cal.ExposureEv), scaling.ExposureGain);

        cal.IsPositiveFilm = true;
        scaling = Stage2LightScaling.From(cal);
        Assert.False(scaling.DoExposure);
        Assert.False(scaling.HasAny);
    }

    [Fact]
    public void WithoutLightScaling_clears_only_light_scaling_and_route_flag_on_the_copy()
    {
        var gains = new[] { 1.2, 1.0, 0.8 };
        var cal = new FrameParams
        {
            WbGains = gains,
            ExposureEv = -1.5,
            DisplayReferredStage2 = true,
            Contrast = 0.25,
            CurvePointsM = new() { (0.4, 0.6) },
        };

        FrameParams perceptual = Stage2LightScaling.WithoutLightScaling(cal);

        Assert.NotSame(cal, perceptual);
        Assert.Equal(new[] { 1.0, 1.0, 1.0 }, perceptual.WbGains);
        Assert.Equal(0.0, perceptual.ExposureEv);
        Assert.False(perceptual.DisplayReferredStage2);
        Assert.Equal(cal.Contrast, perceptual.Contrast);
        Assert.Equal(cal.CurvePointsM.ToArray(), perceptual.CurvePointsM.ToArray());
        Assert.NotSame(cal.CurvePointsM, perceptual.CurvePointsM);
        Assert.Same(gains, cal.WbGains);
        Assert.Equal(new[] { 1.2, 1.0, 0.8 }, cal.WbGains);
        Assert.Equal(-1.5, cal.ExposureEv);
        Assert.True(cal.DisplayReferredStage2);
    }

    [Fact]
    public void OperationPlan_detects_each_perceptual_op_and_ignores_light_scaling_and_degenerate_levels()
    {
        var lightOnly = new FrameParams
        {
            WbGains = new[] { 1.2, 1.0, 0.8 },
            ExposureEv = -1.0,
            BlackPoint = 0.6,
            WhitePoint = 0.6,
        };

        Stage2OpPlan plan = Stage2OpPlan.From(lightOnly);
        Assert.True(plan.LightScaling.HasAny);
        Assert.True(plan.HasAnyOp);
        Assert.False(plan.DoLevels);
        Assert.False(plan.HasDisplayReferredAdjustments);
        Assert.False(Stage2.HasDisplayReferredAdjustments(lightOnly));
        lightOnly.BlackPoint = 0.7;
        Assert.False(Stage2OpPlan.From(lightOnly).DoLevels);

        FrameParams[] perceptualCases =
        {
            new() { BlackPoint = 0.1 },
            new() { Contrast = -0.3 },
            new() { Highlights = 0.4 },
            new() { Shadows = -0.4 },
            new() { CurvePointsB = new() { (0.5, 0.6) } },
            new() { Saturation = 0.2 },
        };

        foreach (FrameParams cal in perceptualCases)
        {
            plan = Stage2OpPlan.From(cal);
            Assert.False(plan.LightScaling.HasAny);
            Assert.True(plan.HasAnyOp);
            Assert.True(plan.HasDisplayReferredAdjustments);
            Assert.True(Stage2.HasDisplayReferredAdjustments(cal));
        }
    }

    [Fact]
    public void OperationPlan_preserves_float_narrowing_in_hoisted_constants()
    {
        var cal = new FrameParams
        {
            BlackPoint = 0.123456789,
            WhitePoint = 0.912345678,
            Contrast = 0.314159265,
            Shadows = -0.271828182,
            Highlights = 0.125678901,
            Saturation = -0.234567891,
        };

        Stage2OpPlan plan = Stage2OpPlan.From(cal);

        Assert.Equal((float)cal.BlackPoint, plan.Black);
        Assert.Equal((float)(1.0 / (cal.WhitePoint - cal.BlackPoint)), plan.LevelsScale);
        Assert.Equal((float)Math.Pow(2.0, cal.Contrast), plan.ContrastGain);
        Assert.Equal((float)Math.Pow(2.0, -(float)cal.Shadows * 1.2f), plan.ShadowGamma);
        Assert.Equal((float)Math.Pow(2.0, (float)cal.Highlights * 1.2f), plan.HighlightGamma);
        Assert.Equal(Math.Abs((float)cal.Shadows), plan.ShadowAmount);
        Assert.Equal(Math.Abs((float)cal.Highlights), plan.HighlightAmount);
        Assert.Equal(1.0f + (float)cal.Saturation, plan.SaturationFactor);
    }

    [Fact]
    public void Luma_uses_the_requested_spaces_narrowed_Y_row()
    {
        foreach (ColorSpaceDef space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3 })
        {
            double[,] toXyz = space.ToXyz();
            float red = (float)toXyz[1, 0], green = (float)toXyz[1, 1], blue = (float)toXyz[1, 2];
            Stage2Luma luma = Stage2Luma.For(space);

            Assert.Equal(new Stage2Luma(red, green, blue), luma);
            Assert.Equal(0.25f * red + 0.5f * green + 0.75f * blue, luma.Of(0.25f, 0.5f, 0.75f));
        }
    }

    [Fact]
    public void CurveLut_returns_null_for_empty_or_duplicate_x_points()
    {
        Assert.Null(Stage2CurveLut.Build(new(), hasEndpoints: false));
        Assert.Null(Stage2CurveLut.Build(new() { (0.5, 0.2), (0.5, 0.8) }, hasEndpoints: true));
    }

    [Fact]
    public void CurveLut_anchors_the_corners_for_interior_points()
    {
        float[]? lut = Stage2CurveLut.Build(new() { (0.4, 0.2), (0.6, 0.8) }, hasEndpoints: false);

        Assert.NotNull(lut);
        Assert.Equal(256, lut.Length);
        Assert.Equal(0.0f, Stage2CurveLut.Sample(lut, 0.0f));
        Assert.Equal(1.0f, Stage2CurveLut.Sample(lut, 1.0f));
        Assert.InRange(lut[51], 0.0001f, 0.1999f);
        Assert.InRange(lut[204], 0.8001f, 0.9999f);
    }

    [Fact]
    public void CurveLut_holds_user_endpoints_and_samples_between_entries()
    {
        float[]? lut = Stage2CurveLut.Build(new() { (0.75, 0.75), (0.25, 0.25) }, hasEndpoints: true);

        Assert.NotNull(lut);
        Assert.Equal(0.25f, lut[0]);
        Assert.Equal(0.25f, lut[60]);
        Assert.Equal(0.75f, lut[195]);
        Assert.Equal(0.75f, lut[^1]);
        Assert.Equal(0.25f, Stage2CurveLut.Sample(lut, -0.25f));
        Assert.Equal(0.75f, Stage2CurveLut.Sample(lut, 1.25f));
        Assert.Equal(0.5f, Stage2CurveLut.Sample(lut, 0.5f));
    }
}
