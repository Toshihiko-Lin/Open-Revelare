using OpenRevelare.Core;
using static OpenRevelare.Gui.Controls.EnlargerHotZone;

namespace OpenRevelare.Gui.Controls;
public enum EnlargerHeadMode
{
    DichroicYmc,
    AdditiveRgbLed,
    CondenserMultigrade
}

public enum EnlargerHotZone
{
    None,
    HeadMode,
    MultigradeFilter,
    LiftCarriage,
    NegativeCarrier,
    LensAperture,
    RubySafeFilter,
    MiniEasel,
    FocusingLoupe
}

internal readonly record struct RigFrame(EnlargerHeadMode Mode, double Exposure, double Yellow, double Magenta, double Cyan, double Red, double Green, double Blue, double Grade, double Flash, double Magnification, double OffsetX, double OffsetY, bool Blades, bool Picked, double Safe, double Slide, double Dip, EnlargerHotZone Hover);
internal static class DarkroomEnlargerRigMath
{
    internal readonly record struct Stage(double Scale, double X, double Y)
    {
        public (double X, double Y) Local(double x, double y) => ((x - X) / Scale - 18, (y - Y) / Scale - 40);
    }

    internal static Stage Fit(double width, double height)
    {
        double scale = Math.Min(width / 380, height / 412);
        return new(scale, (width - 380 * scale) / 2, (height - 412 * scale) / 2);
    }

    internal readonly record struct Mechanics(float Lift, float U, float HalfWidth, float Crank)
    {
        public float Shift => U - 24 * 1.64f;
        public float Lens => Lift + Shift;

        public (float X, float Y) Ruby(double mix)
        {
            double angle = -2.45 * (1 - Math.Clamp(mix, 0, 1));
            return (200 - 43 * (float)Math.Cos(angle), 246 + Lens - 43 * (float)Math.Sin(angle));
        }
    }

    internal static Mechanics Linkage(double magnification)
    {
        float m = (float)Math.Clamp(magnification, 1, 3);
        return new(-32 * (m - 1), 24 * (1 + 1 / m), 56 * m, .74f + 2 * (m - 1));
    }

    internal static (double X, double Y, double Width, double Height) CropRect(double m, double x, double y)
    {
        double size = 1 / Math.Clamp(m, 1, 3);
        return ((1 - size) * (1 + Math.Clamp(x, -1, 1)) / 2, (1 - size) * (1 + Math.Clamp(y, -1, 1)) / 2, size, size);
    }

    internal static double Ease(double ms, double duration, bool reduced = false) => reduced ? 1 : 1 - Math.Pow(1 - Math.Clamp(ms / duration, 0, 1), 3);
    internal static double ShutterDip(double ms, bool reduced = false) => reduced || ms >= 195 || ms <= 0 ? 1 : ms < 75 ? 1 - .92 * Math.Pow(ms / 75, 2) : .08 + .92 * Ease(ms - 75, 120);
    internal static double CarrierSlide(double ms, bool reduced = false) => reduced || ms <= 0 || ms >= 220 ? 0 : Math.Sin(Math.PI * ms / 220);
    internal readonly record struct Light(double R, double G, double B, double Power);
    internal static Light Beam(RigFrame s)
    {
        double Led(double stops) => 1 - Math.Exp(-DarkroomEnlargerMath.BaseExposureSeconds * Math.Pow(2, stops + s.Exposure) / 11);
        static double Filter(double cc) => Math.Pow(10, -Math.Clamp(cc, -100, 100) / 300);
        if (s.Mode == EnlargerHeadMode.AdditiveRgbLed)
        {
            double r = Led(s.Red), g = Led(s.Green), b = Led(s.Blue);
            return new(r, g, b, (r + g + b) / 3);
        }

        if (s.Mode == EnlargerHeadMode.CondenserMultigrade)
        {
            double t = Math.Clamp(s.Grade / 6, 0, 1);
            return new(.92 - .14 * t, .94 - .57 * t, .26 + .74 * t, 1);
        }

        return new(.96 * Filter(s.Cyan), .86 * Filter(s.Magenta), .68 * Filter(s.Yellow), 1);
    }

    internal static (float X, float Y, float W) Badge(EnlargerHotZone zone, Mechanics k, bool picked) => zone switch
    {
        HeadMode or MultigradeFilter => (-10, -32, 124),
        LiftCarriage => (249, 170 + k.Lift, 108),
        RubySafeFilter => (258, 217 + k.Lens, 72),
        FocusingLoupe => picked ? (235, 337, 122) : (279, 337, 78),
        _ => (-8, 235 + k.Lens, 101)};
    // Instrument origin is 18,40 within the uniformly fitted stage.
    internal static EnlargerHotZone Hit(double x, double y, RigFrame s)
    {
        var k = Linkage(s.Magnification);
        bool In(double l, double t, double w, double h) => x >= l && x <= l + w && y >= t && y <= t + h;
        bool Tag(EnlargerHotZone z)
        {
            var(l, t, w) = Badge(z, k, s.Picked);
            return In(l, t, w, 22);
        }

        bool mg = s.Mode == EnlargerHeadMode.CondenserMultigrade;
        if (Tag(HeadMode))
            return mg ? MultigradeFilter : HeadMode;
        int up = s.Picked ? 9 : 0;
        if (Tag(FocusingLoupe) || In(308, 285 - up, 51, 35) || In(327, 253 - up, 34, 33))
            return FocusingLoupe;
        var(rx, ry) = k.Ruby(s.Safe);
        if (Tag(RubySafeFilter) || Math.Pow((x - rx) / 23, 2) + Math.Pow((y - ry) / 10, 2) <= 1)
            return RubySafeFilter;
        if (In(110, 218 + k.Lens, 94, 24))
            return LensAperture;
        if (In(53, 283, 215, 37))
            return MiniEasel;
        if (mg && In(84, 103 + k.Lift, 135, 20))
            return MultigradeFilter;
        double grip = 49 - 36 * s.Slide;
        if (In(grip, 154 + k.Lift, 239 - grip, 23))
            return NegativeCarrier;
        if (Tag(LiftCarriage) || In(234, 103 + k.Lift, 103, 62) || In(95, 82 + k.Lift, 131, 75))
            return LiftCarriage;
        return None;
    }
}
