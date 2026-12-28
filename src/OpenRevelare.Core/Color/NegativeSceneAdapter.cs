namespace OpenRevelare.Core;

/// <summary>Uncharacterized density proxy. Only decoded light enters the Bradford/AP1 conversion.</summary>
public static class NegativeSceneAdapter
{
    public const string Id = "density_proxy_709_v1";
    internal static readonly ColorSpaceDef Ap0 = new("AP0", (.7347, .2653), (0, 1), (.0001, -.077),
        ColorSpaces.AcesCg.White, TransferFunction.Linear);
    internal static readonly double[,] ToAp1 = ColorSpaces.Convert(Ap0, ColorSpaces.AcesCg);
    internal static readonly double[,] ToAp0 = ColorSpaces.Convert(ColorSpaces.AcesCg, Ap0);
    private static readonly double[,] Proxy = ColorSpaces.Mul(ToAp0, ColorSpaces.Convert(ColorSpaces.Rec709, ColorSpaces.AcesCg));
    private static readonly double Black = Math.Pow(10, -590d / 300);
    private static readonly double Scale = .18 / (Math.Pow(10, -215d / 300) - Black);

    public static double Decode(double code) => Math.Max(0, Math.Pow(10, (code - 685) / 300) - Black) * Scale;

    public static (double R, double G, double B) FromCineon(double r, double g, double b) =>
        Multiply(Proxy, (Decode(r), Decode(g), Decode(b)));

    internal static (double, double, double) Multiply(double[,] m, (double X, double Y, double Z) v) =>
        (m[0,0]*v.X + m[0,1]*v.Y + m[0,2]*v.Z,
         m[1,0]*v.X + m[1,1]*v.Y + m[1,2]*v.Z,
         m[2,0]*v.X + m[2,1]*v.Y + m[2,2]*v.Z);
}
