namespace OpenRevelare.Gui.Controls;

public static class PrinterLightWheelMath
{
    public static (double R, double G, double B) Drag(double r, double g, double b, double x, double y, bool fine)
    {
        double length = Math.Max(1, double.Hypot(x, y));
        x /= length;
        y /= length;
        double green = (-x + Math.Sqrt(3) * y) / 2;
        double blue = (-x - Math.Sqrt(3) * y) / 2;
        double luma = .2126 * x + .7152 * green + .0722 * blue;
        double k = fine ? 3 : 12;
        double dr = k * (x - luma), dg = k * (green - luma), db = k * (blue - luma);
        // A single scale preserves hue and weighted displacement at every rail.
        static double Limit(double p, double d) => d == 0 ? 1 : (Math.CopySign(24, d) - p) / d;
        double scale = Math.Min(1, Math.Min(Limit(r, dr), Math.Min(Limit(g, dg), Limit(b, db))));
        double Next(double p, double d) => Math.Clamp(p + scale * d, -24, 24);
        return (Next(r, dr), Next(g, dg), Next(b, db));
    }

    public static (double X, double Y) Project(double r, double g, double b)
    {
        double x = (2 * r - g - b) / 72, y = (b - g) / 41.56921938;
        double length = Math.Max(1, double.Hypot(x, y));
        return (x / length, y / length);
    }
}
