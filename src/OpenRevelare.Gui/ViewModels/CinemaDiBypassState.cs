using OpenRevelare.Core;
using OpenRevelare.Gui.Models;

namespace OpenRevelare.Gui.ViewModels;

public enum DiNodeId { FilmCal, PrinterLights, PrintFilm, OutputTrim }

internal readonly record struct CinemaDiBypassState(bool Lights, bool Trim)
{
    public static CinemaDiBypassState From(FrameParams source)
    {
        var di = source.CinemaDiSettings;
        return new(di.PrintExposureEv != 0 || di.PrintContrast != 0 || di.PrinterLights.Any(p => p != 0),
            !di.ActiveFinish.IsNeutral || !di.ActiveFinish.CurvePreserveHue);
    }

    public bool IsStageModified(DiNodeId node) => node switch
    {
        DiNodeId.PrinterLights => Lights, DiNodeId.OutputTrim => Trim, _ => false
    };

    public bool IsStageBypassEligible(DiNodeId node, PreviewObservationMode mode) =>
        (mode == PreviewObservationMode.Normal || mode == PreviewObservationMode.CineonLog && node == DiNodeId.PrinterLights)
        && IsStageModified(node);

    public bool IsAnyBypassEligible(PreviewObservationMode mode) =>
        IsStageBypassEligible(DiNodeId.PrinterLights, mode)
        || IsStageBypassEligible(DiNodeId.OutputTrim, mode);

    public FrameParams ApplyPreviewBypass(FrameParams source)
    {
        var copy = source.Clone();
        var di = copy.CinemaDiSettings;
        if (Lights)
        {
            di.PrintExposureEv = di.PrintContrast = 0;
            di.PrinterLights = [0, 0, 0];
        }
        if (Trim) di.ActiveFinish.Reset();
        return copy;
    }
}
