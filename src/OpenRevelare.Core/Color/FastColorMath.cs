using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace OpenRevelare.Core;

internal static class FastColorMath
{
    private const int CubeRootBias = 0x2a517d47;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float FastCbrt(float x)
    {
        // Keep signed zero, infinities and NaNs. The exponent seed needs a normal mantissa.
        float ax = MathF.Abs(x);
        if (!float.IsNormal(ax)) return MathF.Cbrt(x);
        double y = BitConverter.Int32BitsToSingle((int)(BitConverter.SingleToInt32Bits(ax) * (1f / 3)) + CubeRootBias);
        // Two Halley steps. Widen before cubing so even the extreme exponents are safe.
        double cube = y * y * y;
        y *= (cube + 2d * ax) / (2 * cube + ax);
        cube = y * y * y;
        y *= (cube + 2d * ax) / (2 * cube + ax);
        return MathF.CopySign((float)y, x);
    }

    // For normal positive components and zero. Callers mask invalid lanes
    // and only use subnormals below the black or neutral cutoff.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<float> CbrtNonNegative(Vector256<float> x)
    {
        var third = Vector256.ConvertToInt32(Vector256.ConvertToSingle(x.AsInt32()) * (1f / 3));
        var seed = (third + Vector256.Create(CubeRootBias)).AsSingle();
        static Vector256<double> Refine(Vector256<double> v, Vector256<double> y)
        {
            var cube = y * y * y;
            y *= (cube + (v + v)) / (cube + cube + v);
            cube = y * y * y;
            return y * ((cube + (v + v)) / (cube + cube + v));
        }
        var (xl, xh) = Vector256.Widen(x);
        var (yl, yh) = Vector256.Widen(seed);
        return Vector256.AndNot(Vector256.Narrow(Refine(xl, yl), Refine(xh, yh)), Vector256.Equals(x, Vector256<float>.Zero));
    }

    // Three consecutive vectors span eight interleaved RGB triples.
    internal static (Vector256<float> Rgb, Vector256<float> Brg, Vector256<float> Gbr) RepeatRgb(float r, float g, float b) =>
        (Vector256.Create(r, g, b, r, g, b, r, g),
         Vector256.Create(b, r, g, b, r, g, b, r),
         Vector256.Create(g, b, r, g, b, r, g, b));

    // Subtracting the bits of sqrt(1/2) selects the nearest binary exponent.
    // log(m) = 2 atanh(t), |t| <= 0.171573. Through t^9 the omitted log10
    // tail is below 4e-10. Split log10(2) so the large product is exact.
    private const int Offset = 0x3f3504f3;
    private const float Log2Hi = .30078125f, Log2Lo = .000248745664f, TwiceLogE = .868588964f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float FastLog10(float x)
    {
        if (!(x > 0 && float.IsNormal(x))) return MathF.Log10(x);
        int bits = BitConverter.SingleToInt32Bits(x);
        int e = (bits - Offset) >> 23;
        float m = BitConverter.Int32BitsToSingle(bits - (e << 23));
        float t = (m - 1) / (m + 1);
        float z = t * t;
        float p = 1 + z * (1f / 3 + z * (1f / 5 + z * (1f / 7 + z * (1f / 9))));
        return e * Log2Hi + (e * Log2Lo + TwiceLogE * t * p);
    }

    // Normal positive lanes only. Keep the operation order identical to scalar tails.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<float> Log10PositiveNormal(Vector256<float> x)
    {
        var exponent = (x.AsInt32() - Vector256.Create(Offset)) >> 23;
        var e = Vector256.ConvertToSingle(exponent);
        var m = (x.AsInt32() - (exponent << 23)).AsSingle();
        var one = Vector256.Create(1f);
        var t = (m - one) / (m + one);
        var z = t * t;
        var p = one + z * (Vector256.Create(1f / 3) + z * (Vector256.Create(1f / 5)
            + z * (Vector256.Create(1f / 7) + z * (1f / 9))));
        return e * Log2Hi + (e * Log2Lo + TwiceLogE * t * p);
    }
}
