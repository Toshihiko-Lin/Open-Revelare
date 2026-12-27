using System.Numerics;
using SkiaSharp;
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

    internal readonly record struct Mechanics(float StageY, float U, float Crank)
    {
        public float LensY => StageY - U;
        public float BellowsTop => StageY - 22;
        public float BellowsBottom => LensY + 9;
        public float HeadSeat => StageY + 25;
        public Vector3 Pivot => new(60, LensY - 100, 0);
        public Vector3 Ruby(double mix)
        {
            float angle = 2.72f * (1 - (float)Math.Clamp(mix, 0, 1));
            return Pivot + new Vector3(-60 * MathF.Cos(angle), 0, -60 * MathF.Sin(angle));
        }
    }

    internal static Mechanics Linkage(double magnification)
    {
        float m = (float)Math.Clamp(magnification, 1, 3);
        const float focalLength = 66;
        return new(380 + 62 * (m - 1), focalLength * (1 + 1 / m), .74f + 2 * (m - 1));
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

    internal static readonly Vector3 Board = Vector3.Zero;
    internal static readonly RigCamera3D.Quad BoardTop = RigCamera3D.Quad.Rect(Board, 460, 420);
    internal static readonly Vector3 Flange = new(168, 0, -151);
    internal static readonly Vector3 EaselCenter = Vector3.Zero;
    internal static readonly Vector3 LoupeBase = new(185, 0, 138);
    internal static Vector3 Column(float y) => Flange + new Vector3(0, y, .105f * y);
    internal static Vector3 Rail(float y) => new(78, y, -25);
    internal static Vector3 Wheel(Mechanics k) => Column(k.StageY) + new Vector3(78, 0, 0);
    internal static (float X, float Y, float W) Badge(EnlargerHotZone zone, Mechanics k, bool picked) => zone switch
    {
        HeadMode or MultigradeFilter => (-10, -32, 126),
        LiftCarriage => (246, RigCamera3D.Project(Wheel(k)).Y + 32, 108),
        RubySafeFilter => (276, RigCamera3D.Project(k.Pivot).Y - 10, 78),
        FocusingLoupe => picked ? (233, 339, 121) : (276, 339, 78),
        _ => (-10, RigCamera3D.Project(k.Pivot).Y - 26, 100)
    };

    internal static EnlargerHotZone Hit(double x, double y, RigFrame s)
    {
        var k = Linkage(s.Magnification);
        foreach (var z in (ReadOnlySpan<EnlargerHotZone>)[HeadMode, LiftCarriage, RubySafeFilter, FocusingLoupe, None])
        {
            if (z == None && s.Flash <= 0) continue;
            var (l, t, w) = Badge(z, k, s.Picked);
            double dx = Math.Max(0, Math.Abs(x - l - w / 2) - w / 2 + 5);
            double dy = Math.Max(0, Math.Abs(y - t - 11) - 6);
            if (dx * dx + dy * dy <= 25)
                return z == HeadMode && s.Mode == EnlargerHeadMode.CondenserMultigrade ? MultigradeFilter : z;
        }
        return new RigScene(s, null, new((float)x, (float)y)).MovingParts();
    }
}
