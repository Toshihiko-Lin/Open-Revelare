namespace OpenRevelare.Gui.Models;

internal static class ColorBalanceWheelMath
{
    public static (double Warmth, double Tint) Clamp(double warmth, double tint)
    {
        // Scale large inputs before measuring the vector so even finite extremes keep their hue.
        double scale = Math.Max(1, Math.Max(Math.Abs(warmth), Math.Abs(tint)));
        warmth /= scale;
        tint /= scale;
        double length = Math.Max(1, double.Hypot(warmth, tint));
        return (warmth / length, tint / length);
    }

    public static string Readout(double warmth, double tint) => $"{warmth * 100:+0;-0;0} / {tint * 100:+0;-0;0}";
}
