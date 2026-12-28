using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using V = System.Runtime.Intrinsics.Vector256<float>;

namespace OpenRevelare.Core;

/// <summary>Adjust chroma along a constant-lightness, constant-hue ray in D65 OKLab.</summary>
internal sealed class OkLabVibrance
{
    private readonly bool _extended, _hasMatrix;
    private readonly float _amount, _gamma, _inverseGamma;
    private readonly Stage2Luma _y;
    private readonly OutputRender.RgbMatrix _toSrgb, _fromSrgb;
    private readonly float[]? _decode, _encode;
    private static readonly float[] SkinWeights = BuildSkinWeights();

    internal OkLabVibrance(ColorSpaceDef output, bool extended, float amount)
    {
        _extended = extended;
        _amount = Math.Clamp(amount, -1, 1);
        _y = Stage2Luma.For(output);
        _hasMatrix = output != ColorSpaces.Srgb && output != ColorSpaces.LinearExtendedSrgb;
        if (_hasMatrix)
        {
            _toSrgb = new(ColorSpaces.Convert(output, ColorSpaces.Srgb));
            _fromSrgb = new(ColorSpaces.Convert(ColorSpaces.Srgb, output));
        }
        if (extended || output.Transfer == TransferFunction.SrgbPiecewise)
        {
            _decode = Srgb.InverseLut;
            _encode = Srgb.ForwardLut;
        }
        else if (output.Transfer == TransferFunction.Power)
        {
            _gamma = (float)output.Gamma;
            _inverseGamma = 1f / _gamma;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float Decode(float x)
    {
        if (_decode is not null)
        {
            if (_extended && !(x >= 0 && x <= 1)) return Srgb.SrgbToLinearExtended(x);
            return Interpolate(_decode, x);
        }
        x = Math.Clamp(x, 0, 1);
        return _gamma == 0 ? x : MathF.Pow(x, _gamma);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float Encode(float x)
    {
        if (_encode is not null)
        {
            if (_extended && !(x >= 0 && x <= 1)) return Srgb.LinearToSrgbExtended(x);
            return Interpolate(_encode, x);
        }
        x = Math.Clamp(x, 0, 1);
        return _gamma == 0 ? x : MathF.Pow(x, _inverseGamma);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Interpolate(float[] table, float x)
    {
        if (!(x >= 0 && x < 1)) return float.IsNaN(x) ? x : x < 0 ? table[0] : table[^1];
        float index = x * (table.Length - 1);
        int i = (int)index;
        return table[i] + (index - i) * (table[i + 1] - table[i]);
    }

    private static float[] BuildSkinWeights()
    {
        var weights = new float[1024];
        for (int i = 0; i < weights.Length; i++)
        {
            double delta = Math.Acos(2d * i / (weights.Length - 1) - 1) / .45;
            weights[i] = (float)(1 - .55 * Math.Exp(-.5 * delta * delta));
        }
        return weights;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float SkinWeight(float a, float b, float chroma)
    {
        // acos(cos(delta)) = |wrap(delta)|. The Gaussian is even, so the
        // projection onto the unit skin-hue vector contains all we need.
        float cosine = (a * .573519986f + b * .819191568f) / chroma;
        return cosine < -.67f ? 1f : Interpolate(SkinWeights, (cosine + 1f) * .5f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (float Lightness, float A, float B) ToLab(float r, float g, float b)
    {
        float l = FastColorMath.FastCbrt(.4122214708f * r + .5363325363f * g + .0514459929f * b);
        float m = FastColorMath.FastCbrt(.2119034982f * r + .6806995451f * g + .1073969566f * b);
        float s = FastColorMath.FastCbrt(.0883024619f * r + .2817188376f * g + .6299787005f * b);
        return (.2104542553f * l + .7936177850f * m - .0040720468f * s,
            1.9779984951f * l - 2.4285922050f * m + .4505937099f * s,
            .0259040371f * l + .7827717662f * m - .8086757660f * s);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (float R, float G, float B) FromLab(float lightness, float a, float b)
    {
        static float Cube(float x) => x * x * x;
        float l = Cube(lightness + .3963377774f * a + .2158037573f * b);
        float m = Cube(lightness - .1055613458f * a - .0638541728f * b);
        float s = Cube(lightness - .0894841775f * a - 1.2914855480f * b);
        return (4.0767416621f * l - 3.3077115913f * m + .2309699292f * s,
            -1.2684380046f * l + 2.6097574011f * m - .3413193965f * s,
            -.0041960863f * l - .7034186147f * m + 1.7076147010f * s);
    }

    internal void ApplyRange(float[] data, int start, int end)
    {
        if (_amount == 0) return;
        int i = start;
        if (Avx2.IsSupported && !_extended && !_hasMatrix && _decode is not null)
        {
            for (; i <= end - 24; i += 24)
                ApplyEight(data, i);
        }
        for (; i < end; i += 3) Apply(ref data[i], ref data[i + 1], ref data[i + 2]);
    }

    // The common SDR-only adjustment. Keep the arithmetic in scalar order
    // so a tile boundary never changes a pixel. Exceptional lanes (including
    // gamut pullback) use the same scalar path as the general operation chain.
    private unsafe void ApplyEight(float[] data, int start)
    {
        var offsets = Vector256.Create(0, 3, 6, 9, 12, 15, 18, 21);
        V red, green, blue;
        fixed (float* p = data.AsSpan(start, 24))
        {
            red = Avx2.GatherVector256(p, offsets, 4);
            green = Avx2.GatherVector256(p + 1, offsets, 4);
            blue = Avx2.GatherVector256(p + 2, offsets, 4);
        }

        var one = Vector256.Create(1f);
        V r = Lookup(_decode!, red), g = Lookup(_decode!, green), b = Lookup(_decode!, blue);
        V l = FastColorMath.CbrtNonNegative(.4122214708f * r + .5363325363f * g + .0514459929f * b);
        V m = FastColorMath.CbrtNonNegative(.2119034982f * r + .6806995451f * g + .1073969566f * b);
        V s = FastColorMath.CbrtNonNegative(.0883024619f * r + .2817188376f * g + .6299787005f * b);
        V lightness = .2104542553f * l + .7936177850f * m - .0040720468f * s;
        V a = 1.9779984951f * l - 2.4285922050f * m + .4505937099f * s;
        V opponentB = .0259040371f * l + .7827717662f * m - .8086757660f * s;
        V chroma = Vector256.Sqrt(a * a + opponentB * opponentB);
        V ratio = chroma / Vector256.Create(.14f);
        V lowSat = one / (one + ratio * ratio);
        V scale;
        if (_amount < 0)
            scale = one + _amount * (Vector256.Create(.4f) + .6f * lowSat);
        else
        {
            V cosine = (a * .573519986f + opponentB * .819191568f) / chroma;
            V skin = Vector256.ConditionalSelect(Vector256.LessThan(cosine, Vector256.Create(-.67f)),
                one, Lookup(SkinWeights, Vector256.Min(one, (cosine + one) * .5f)));
            scale = one + _amount * .85f * lowSat * skin;
        }
        a *= scale;
        opponentB *= scale;
        static V Cube(V x) => x * x * x;
        l = Cube(lightness + .3963377774f * a + .2158037573f * opponentB);
        m = Cube(lightness - .1055613458f * a - .0638541728f * opponentB);
        s = Cube(lightness - .0894841775f * a - 1.2914855480f * opponentB);
        r = 4.0767416621f * l - 3.3077115913f * m + .2309699292f * s;
        g = -1.2684380046f * l + 2.6097574011f * m - .3413193965f * s;
        b = -.0041960863f * l - .7034186147f * m + 1.7076147010f * s;

        static V InRange(V x) => Vector256.LessThanOrEqual(x.AsUInt32(), Vector256.Create(0x3f800000u)).AsSingle();
        var neutral = Vector256.Equals(red, green) & Vector256.Equals(green, blue);
        var valid = ~neutral & InRange(r) & InRange(g) & InRange(b) & InRange(red) & InRange(green) & InRange(blue)
            & Vector256.GreaterThanOrEqual(chroma, Vector256.Create(1e-6f));
        uint mask = valid.ExtractMostSignificantBits();
        r = Lookup(_encode!, r);
        g = Lookup(_encode!, g);
        b = Lookup(_encode!, b);
        for (int lane = 0; lane < 8; lane++)
        {
            int i = start + lane * 3;
            if ((mask & (1u << lane)) == 0)
            {
                Apply(ref data[i], ref data[i + 1], ref data[i + 2]);
                continue;
            }
            data[i] = r[lane];
            data[i + 1] = g[lane];
            data[i + 2] = b[lane];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe V Lookup(float[] table, V x)
    {
        // Clamp integer indices before gathering, including NaN and overflow lanes.
        V position = x * (table.Length - 1);
        var index = Vector256.Min(Vector256.Max(Vector256.ConvertToInt32(position), Vector256<int>.Zero),
            Vector256.Create(table.Length - 2));
        fixed (float* p = table)
        {
            V low = Avx2.GatherVector256(p, index, 4);
            V high = Avx2.GatherVector256(p + 1, index, 4);
            return low + (position - Vector256.ConvertToSingle(index)) * (high - low);
        }
    }

    internal void Apply(ref float red, ref float green, ref float blue)
    {
        if (_amount == 0 || (red == green && green == blue)) return;
        float r = Decode(red), g = Decode(green), b = Decode(blue);
        if (_hasMatrix) _toSrgb.Apply(ref r, ref g, ref b);
        var (lightness, a, opponentB) = ToLab(r, g, b);
        float chroma = MathF.Sqrt(a * a + opponentB * opponentB);
        if (chroma < 1e-6f) return;

        float ratio = chroma / .14f;
        float lowSat = 1 / (1 + ratio * ratio);
        float scale = _amount < 0
            ? MathF.Max(0, 1 + _amount * (.4f + .6f * lowSat))
            : 1 + _amount * .85f * lowSat * SkinWeight(a, opponentB, chroma);
        (r, g, b) = FromLab(lightness, a * scale, opponentB * scale);
        if (_hasMatrix) _fromSrgb.Apply(ref r, ref g, ref b);
        if (!_extended && (r is < 0 or > 1 || g is < 0 or > 1 || b is < 0 or > 1))
        {
            OutputRender.Desaturate(ref r, ref g, ref b, _y.R, _y.G, _y.B);
            // A pullback at a gamut corner can overshoot the original chroma.
            if (_amount > 0)
            {
                float sr = r, sg = g, sb = b;
                if (_hasMatrix) _toSrgb.Apply(ref sr, ref sg, ref sb);
                var mapped = ToLab(sr, sg, sb);
                if (mapped.A * mapped.A + mapped.B * mapped.B < chroma * chroma) return;
            }
        }
        red = Encode(r);
        green = Encode(g);
        blue = Encode(b);
    }
}
