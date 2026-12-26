namespace OpenRevelare.Core;

/// <summary>Project stored settings into the single set of controls consumed by this render.</summary>
public static class EffectiveFrameParameters
{
    // Stage 2 probes this view on every preview. It borrows curves without copying the
    // frame, its dust repairs or its dormant grades.
    internal readonly record struct DisplayControls(FinishAdjustments Finish, double Contrast,
        double Vibrance, bool SkipChannelCurves);

    internal static DisplayControls Display(FrameParams cal, ColorPipelineVersion version)
    {
        if (version != ColorPipelineVersion.DiV3 || cal.IsPositiveFilm)
            return new(cal.ModernSettings.Finish, cal.Contrast, 0, false);
        RequireEnabled(cal.RenderWorkflow);
        bool modern = cal.RenderWorkflow == RenderWorkflowMode.Modern;
        return new(cal.ActiveFinish, modern ? cal.Contrast : 0, modern && !cal.Monochrome ? cal.Vibrance : 0,
            cal.Monochrome);
    }

    private static void RequireEnabled(RenderWorkflowMode mode)
    {
        if (mode is not (RenderWorkflowMode.Modern or RenderWorkflowMode.CinemaDi or RenderWorkflowMode.Darkroom))
            throw new ArgumentOutOfRangeException(nameof(mode));
    }

    public static FrameParams Resolve(FrameParams cal, ColorPipelineVersion version, RollCalibration? rollCalibration = null)
    {
        ArgumentNullException.ThrowIfNull(cal);
        var result = cal.Clone();
        if (version != ColorPipelineVersion.DiV3 || cal.IsPositiveFilm || cal.RenderWorkflow != RenderWorkflowMode.Darkroom)
            result.DarkroomSettings = new();
        result.CalibrationOverride = null;
        if (version != ColorPipelineVersion.DiV3 || cal.IsPositiveFilm)
        {
            result.RenderWorkflow = RenderWorkflowMode.Modern;
            result.Vibrance = 0;
            result.CinemaDiSettings = new() { PrintLut = cal.PrintLut, PrintLutOutput = cal.PrintLutOutput };
            return result;
        }

        (cal.CalibrationOverride?.Calibration ?? rollCalibration?.Baseline)?.ApplyTo(result);
        RequireEnabled(cal.RenderWorkflow);
        if (cal.RenderWorkflow == RenderWorkflowMode.Modern) result.CinemaDiSettings = new();
        else result.ModernSettings = new();
        if (cal.RenderWorkflow == RenderWorkflowMode.Darkroom)
        {
            result.CinemaDiSettings = new();
            result.HdrPeakNits = 0; // Reflective paper has no extended carrier.
            var settings = result.DarkroomSettings;
            var stock = DarkroomPaperCatalog.Resolve(settings.PaperStock, cal.Monochrome);
            settings.PaperStock = stock.Id;
            if (cal.Monochrome)
            {
                double mean = DarkroomEnlargerMath.Mean(settings.EnlargerLogExposure);
                settings.EnlargerLogExposure = [mean, mean, mean];
            }
            if (!stock.IsMonochrome) settings.BwToning = "";
        }
        if (cal.Monochrome)
        {
            result.WbGains = [1, 1, 1];
            result.PrinterLights = [0, 0, 0];
            result.Vibrance = 0;
            result.ActiveFinish.ClearChannelCurves();
        }
        return result;
    }
}

public static class ExportDependencyCheck
{
    public static bool RequiresPrintLut(FrameParams cal, ColorPipelineVersion version, ExportDeliveryIntent intent)
    {
        if (intent != ExportDeliveryIntent.Finished || cal.IsPositiveFilm || !cal.AllowsPrintLut(version)
            || string.IsNullOrWhiteSpace(cal.PrintLut)) return false;
        if (version == ColorPipelineVersion.LegacyV1) return cal.DisplayReferredStage2;
        // Missing or undeclared files are dependencies too. The export preflight reports them.
        var lut = PrintLuts.Resolve(cal.PrintLut);
        if (lut is null) return true;
        var contract = cal.LutContractFor(lut, version);
        return contract.Output == LutOutputEncoding.Unknown || contract.AppliesTo(cal.ResolvedOutputTarget);
    }
}
