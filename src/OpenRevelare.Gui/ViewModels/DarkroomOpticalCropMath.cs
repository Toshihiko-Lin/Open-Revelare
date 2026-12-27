using Avalonia;
using Crop = (double X, double Y, double W, double H);

namespace OpenRevelare.Gui.ViewModels;

public enum DarkroomPaperAspect { Original, Ratio3x2, Ratio4x3, Ratio5x4, Ratio7x5, Ratio1x1 }
public enum EaselHitZone { None, InnerPan, EdgeRotate }

public static class DarkroomOpticalCropMath
{
    private static readonly DarkroomPaperAspect[] Presets = Enum.GetValues<DarkroomPaperAspect>();
    private static double Offset(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, -1, 1);

    public static double? PaperRatio(DarkroomPaperAspect aspect, bool portrait)
    {
        double? ratio = aspect switch
        {
            DarkroomPaperAspect.Ratio3x2 => 1.5,
            DarkroomPaperAspect.Ratio4x3 => 4d / 3,
            DarkroomPaperAspect.Ratio5x4 => 1.25,
            DarkroomPaperAspect.Ratio7x5 => 1.4,
            DarkroomPaperAspect.Ratio1x1 => 1,
            _ => null
        };
        return portrait ? 1 / ratio : ratio;
    }

    private static double Frame(double aspect) => double.IsFinite(aspect) && aspect > 0 ? aspect : 1.5;

    public static (DarkroomPaperAspect Aspect, bool Portrait) DetectAspect(Crop? rect, double frameAspect)
    {
        if (rect is not { W: > 0, H: > 0 } r || (r.W >= .999 && r.H >= .999)) return default;
        double actual = Frame(frameAspect) * r.W / r.H;
        foreach (var preset in Presets)
        {
            bool portrait = actual < 1 && preset != DarkroomPaperAspect.Ratio1x1;
            if (PaperRatio(preset, portrait) is double ratio && Math.Abs(actual / ratio - 1) <= .015)
                return (preset, portrait);
        }
        return default;
    }

    public static Crop? ToCropRect(double magnification, double ox, double oy,
        double frameAspect = 1.5, DarkroomPaperAspect paperAspect = DarkroomPaperAspect.Original, bool portrait = false)
        => Fit(magnification, ox, oy, PaperRatio(paperAspect, portrait) / Frame(frameAspect));

    internal static Crop? Fit(double magnification, double ox, double oy, double? relative)
    {
        double m = double.IsNaN(magnification) ? 1 : Math.Clamp(magnification, 1, 3);
        if (relative == null && m <= 1.001) return null;
        double ratio = relative ?? 1;
        double w = Math.Min(1, ratio) / m, h = Math.Min(1, 1 / ratio) / m;
        return ((1 - w) * .5 * (1 + Offset(ox)), (1 - h) * .5 * (1 + Offset(oy)), w, h);
    }

    public static (double Magnification, double OffsetX, double OffsetY) FromCropRect(
        Crop? rect, double frameAspect, DarkroomPaperAspect paperAspect, bool portrait)
    {
        var state = FromCropRect(rect);
        if (rect is not { W: > 0, H: > 0 } r || (r.W >= .999 && r.H >= .999)) return state;
        // Every inscribed paper, including an imported custom aspect, spans one axis at 1x.
        state.Magnification = Math.Clamp(1 / Math.Max(r.W, r.H), 1, 3);
        return state;
    }

    public static EaselHitZone HitTestEasel(Point p, Rect printBox, double outerPad)
    {
        if (printBox.Width <= 0 || printBox.Height <= 0 || !printBox.Inflate(Math.Max(28, outerPad)).Contains(p))
            return EaselHitZone.None;
        double inset = Math.Clamp(Math.Min(printBox.Width, printBox.Height) * .08, 10, 18);
        double x = Math.Min(p.X - printBox.Left, printBox.Right - p.X);
        double y = Math.Min(p.Y - printBox.Top, printBox.Bottom - p.Y);
        return Math.Min(x, y) < inset || Math.Max(x, y) < inset + 8 ? EaselHitZone.EdgeRotate : EaselHitZone.InnerPan;
    }

    public static double ComputeEdgeRotation(double startRotation, Point center, Point startPoint, Point currentPoint,
        bool snapOneDegree, double limit = 15)
    {
        // Screen Y grows downwards, so positive deltas match Geometry.ApplyRotation (clockwise).
        double Angle(Point p) => Math.Atan2(p.Y - center.Y, p.X - center.X);
        double angle = startRotation + Math.IEEERemainder((Angle(currentPoint) - Angle(startPoint)) * 180 / Math.PI, 360);
        if (snapOneDegree) angle = Math.Round(angle, MidpointRounding.AwayFromZero);
        else if (Math.Abs(angle) <= .25) angle = 0;
        return Math.Clamp(angle, -limit, limit);
    }

    public static (double Magnification, double OffsetX, double OffsetY) FromCropRect(
        (double X, double Y, double W, double H)? rect)
    {
        if (rect is not { } r || (r.W >= .999 && r.H >= .999) || !double.IsFinite(r.W + r.H))
            return (1, 0, 0);
        double mag = Math.Clamp(1 / Math.Max(.0001, Math.Min(r.W, r.H)), 1, 3);
        return (mag, r.W >= 1 ? 0 : Offset(2 * r.X / (1 - r.W) - 1),
            r.H >= 1 ? 0 : Offset(2 * r.Y / (1 - r.H) - 1));
    }
}
