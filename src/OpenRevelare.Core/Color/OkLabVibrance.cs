namespace OpenRevelare.Core;

/// <summary>Adjust chroma along a constant-lightness, constant-hue ray in D65 OKLab.</summary>
internal sealed class OkLabVibrance
{
    private readonly ColorSpaceDef _output;
    private readonly bool _extended;
    private readonly float _amount;
    private readonly Stage2Luma _y;
    private readonly double[,]? _toSrgb, _fromSrgb;

    internal OkLabVibrance(ColorSpaceDef output, bool extended, float amount)
    {
        _output = output;
        _extended = extended;
        _amount = Math.Clamp(amount, -1, 1);
        _y = Stage2Luma.For(output);
        if (output != ColorSpaces.Srgb && output != ColorSpaces.LinearExtendedSrgb)
        {
            _toSrgb = ColorSpaces.Convert(output, ColorSpaces.Srgb);
            _fromSrgb = ColorSpaces.Convert(ColorSpaces.Srgb, output);
        }
    }

    private float Decode(float x)
    {
        if (_extended) return Srgb.SrgbToLinearExtended(x);
        x = Math.Clamp(x, 0, 1);
        return _output.Transfer switch
        {
            TransferFunction.SrgbPiecewise => Srgb.SrgbToLinearExtended(x),
            TransferFunction.Power => MathF.Pow(x, (float)_output.Gamma),
            _ => x,
        };
    }

    private float Encode(float x)
    {
        if (_extended) return Srgb.LinearToSrgbExtended(x);
        x = Math.Clamp(x, 0, 1);
        return _output.Transfer switch
        {
            TransferFunction.SrgbPiecewise => Srgb.LinearToSrgbExtended(x),
            TransferFunction.Power => MathF.Pow(x, 1f / (float)_output.Gamma),
            _ => x,
        };
    }

    private static (float, float, float) Convert(double[,]? matrix, float r, float g, float b)
    {
        if (matrix is null) return (r, g, b);
        float Row(int i) => (float)(matrix[i, 0] * r + matrix[i, 1] * g + matrix[i, 2] * b);
        return (Row(0), Row(1), Row(2));
    }

    internal static (float Lightness, float A, float B) ToLab(float r, float g, float b)
    {
        float l = MathF.Cbrt(.4122214708f * r + .5363325363f * g + .0514459929f * b);
        float m = MathF.Cbrt(.2119034982f * r + .6806995451f * g + .1073969566f * b);
        float s = MathF.Cbrt(.0883024619f * r + .2817188376f * g + .6299787005f * b);
        return (.2104542553f * l + .7936177850f * m - .0040720468f * s,
            1.9779984951f * l - 2.4285922050f * m + .4505937099f * s,
            .0259040371f * l + .7827717662f * m - .8086757660f * s);
    }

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

    internal void Apply(ref float red, ref float green, ref float blue)
    {
        if (_amount == 0 || (red == green && green == blue)) return;
        var (r, g, b) = Convert(_toSrgb, Decode(red), Decode(green), Decode(blue));
        var (lightness, a, opponentB) = ToLab(r, g, b);
        float chroma = MathF.Sqrt(a * a + opponentB * opponentB);
        if (chroma < 1e-6f) return;

        float ratio = chroma / .14f;
        float lowSat = 1 / (1 + ratio * ratio);
        float delta = MathF.IEEERemainder(MathF.Atan2(opponentB, a) - .96f, MathF.Tau) / .45f;
        float skin = 1 - .55f * MathF.Exp(-.5f * delta * delta);
        float scale = _amount >= 0 ? 1 + _amount * .85f * lowSat * skin
            : MathF.Max(0, 1 + _amount * (.4f + .6f * lowSat));
        (r, g, b) = FromLab(lightness, a * scale, opponentB * scale);
        (r, g, b) = Convert(_fromSrgb, r, g, b);
        if (!_extended && (r is < 0 or > 1 || g is < 0 or > 1 || b is < 0 or > 1))
        {
            OutputRender.Desaturate(ref r, ref g, ref b, _y.R, _y.G, _y.B);
            // A pullback at a gamut corner can overshoot the original chroma.
            if (_amount > 0)
            {
                var (sr, sg, sb) = Convert(_toSrgb, r, g, b);
                var mapped = ToLab(sr, sg, sb);
                if (mapped.A * mapped.A + mapped.B * mapped.B < chroma * chroma) return;
            }
        }
        red = Encode(r);
        green = Encode(g);
        blue = Encode(b);
    }
}
