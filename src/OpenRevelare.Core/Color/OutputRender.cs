using System.Runtime.CompilerServices;

namespace OpenRevelare.Core;

/// <summary>
/// How out-of-gamut colour is brought inside the destination gamut.
/// </summary>
public enum GamutMapping
{
    /// <summary>
    /// Per-channel clamp to [0,1]. Fast, and what an unmanaged pipeline does implicitly, but it
    /// moves each channel independently: a colour outside the gamut has its offending channel
    /// truncated while the others stay, which slides the hue. Kept because it is the honest name
    /// for "what happened before", and because it is the right choice when the data is already
    /// known to be in gamut.
    /// </summary>
    Clip,

    /// <summary>
    /// Desaturate toward the luminance-matched neutral until the colour just fits, per pixel.
    /// Hue and luminance are preserved; only chroma gives way, and only for pixels that need it.
    /// This is the default: rendering into a narrower gamut (paper, sRGB) is precisely the case
    /// where clipping shifts hues most visibly.
    /// </summary>
    Desaturate,

    /// <summary>
    /// No mapping at all: the matrix result is written through, negatives and values above one
    /// included.
    ///
    /// <para>
    /// FOR EXTENDED-RANGE TARGETS ONLY. The other two members answer "this colour does not fit,
    /// what do we give up" — chroma or hue. An extended target does not have that problem yet,
    /// because the range it is heading for is not <c>[0,1]</c>: clamping here would destroy the
    /// highlights the render was asked to keep (D-021), and desaturating would spend chroma
    /// paying for a boundary that does not exist. Tone limiting happens later and deliberately,
    /// against the target's own headroom, not as a side effect of a colour-space rotation.
    /// </para>
    ///
    /// <para>
    /// The name is a promise about this function only. It does not mean the values are
    /// displayable; it means this stage is not the one that decides they are not.
    /// </para>
    /// </summary>
    PreserveExtended,
}

/// <summary>
/// The output stage: linear working-space RGB → linear destination RGB → encoded destination RGB.
///
/// This is the step the pipeline never had. Inversion output used to be implicitly "sRGB because
/// that is what we export", which left no place to express a gamut relationship and made a scalar
/// on the density-domain chroma vector (chroma_grade) the only available lever for "the colours
/// are wrong". A scalar cannot express what is anisotropic and hue-dependent; a matrix plus a
/// gamut map can.
/// </summary>
public static class OutputRender
{
    internal readonly struct RgbMatrix(double[,] m)
    {
        private readonly float _00 = (float)m[0, 0], _01 = (float)m[0, 1], _02 = (float)m[0, 2];
        private readonly float _10 = (float)m[1, 0], _11 = (float)m[1, 1], _12 = (float)m[1, 2];
        private readonly float _20 = (float)m[2, 0], _21 = (float)m[2, 1], _22 = (float)m[2, 2];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Apply(ref float r, ref float g, ref float b)
        {
            float nr = _00 * r + _01 * g + _02 * b;
            float ng = _10 * r + _11 * g + _12 * b;
            b = _20 * r + _21 * g + _22 * b;
            r = nr;
            g = ng;
        }
    }

    /// <summary>Pointwise equivalent of Convert followed by the target's SDR encoding.</summary>
    internal readonly struct PixelOutput
    {
        private readonly bool _convert, _extended;
        private readonly RgbMatrix _matrix;
        private readonly Stage2Luma _y;
        private readonly float[]? _lut;
        private readonly float _inverseGamma;

        internal PixelOutput(ColorSpaceDef from, OutputTarget target)
        {
            var space = target.Space;
            _extended = target.IsExtended;
            _convert = from != space;
            if (_convert)
            {
                _matrix = new(ColorSpaces.Convert(from, space));
                _y = Stage2Luma.For(space);
            }
            if (space.Transfer == TransferFunction.SrgbPiecewise) _lut = Srgb.ForwardLut;
            if (space.Transfer == TransferFunction.Power) _inverseGamma = 1f / (float)space.Gamma;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Write(float[] data, int i, float r, float g, float b)
        {
            if (_convert) _matrix.Apply(ref r, ref g, ref b);
            if (!_extended)
            {
                if (_convert) Desaturate(ref r, ref g, ref b, _y.R, _y.G, _y.B);
                if (_lut is not null)
                {
                    r = _lut[Srgb.LutIndex(r)];
                    g = _lut[Srgb.LutIndex(g)];
                    b = _lut[Srgb.LutIndex(b)];
                }
                else
                {
                    r = Math.Clamp(r, 0, 1);
                    g = Math.Clamp(g, 0, 1);
                    b = Math.Clamp(b, 0, 1);
                    if (_inverseGamma != 0)
                    {
                        r = MathF.Pow(r, _inverseGamma);
                        g = MathF.Pow(g, _inverseGamma);
                        b = MathF.Pow(b, _inverseGamma);
                    }
                }
            }
            data[i] = r;
            data[i + 1] = g;
            data[i + 2] = b;
        }
    }

    /// <summary>
    /// Converts linear RGB in <paramref name="from"/> to linear RGB in <paramref name="to"/>,
    /// in place, applying <paramref name="mapping"/> to colours that fall outside the
    /// destination gamut. Data is interleaved RGB triples.
    ///
    /// A no-op when the two spaces are the same — same primaries, same white point, so the
    /// matrix would be the identity and every pixel is in gamut by construction.
    /// </summary>
    public static void Convert(float[] data, ColorSpaceDef from, ColorSpaceDef to,
                               GamutMapping mapping = GamutMapping.Desaturate)
    {
        if (from == to) return;
        ApplyMatrix(data, ColorSpaces.Convert(from, to), to, mapping);
    }

    /// <summary>
    /// Applies an arbitrary 3×3 to interleaved linear RGB, gamut-mapping the result into
    /// <paramref name="destination"/>'s range.
    /// </summary>
    public static void ApplyMatrix(float[] data, double[,] m, ColorSpaceDef destination,
                                   GamutMapping mapping = GamutMapping.Desaturate)
    {
        var matrix = new RgbMatrix(m);

        // Luminance weights OF THE DESTINATION space — the Y row of its RGB→XYZ matrix. Using
        // sRGB's familiar 0.2126/0.7152/0.0722 here would be wrong for any other destination:
        // the whole point is that these primaries are not sRGB's.
        double[,] toXyz = destination.ToXyz();
        float ly = (float)toXyz[1, 0], lg = (float)toXyz[1, 1], lb = (float)toXyz[1, 2];

        bool desaturate = mapping == GamutMapping.Desaturate;
        bool preserveExtended = mapping == GamutMapping.PreserveExtended;

        ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
        {
            for (int p = from; p < to; p += 3)
            {
                float nr = data[p], ng = data[p + 1], nb = data[p + 2];
                matrix.Apply(ref nr, ref ng, ref nb);

                if (preserveExtended)
                {
                    data[p] = nr;
                    data[p + 1] = ng;
                    data[p + 2] = nb;
                    continue;
                }

                if (desaturate)
                    Desaturate(ref nr, ref ng, ref nb, ly, lg, lb);

                data[p] = Math.Clamp(nr, 0.0f, 1.0f);
                data[p + 1] = Math.Clamp(ng, 0.0f, 1.0f);
                data[p + 2] = Math.Clamp(nb, 0.0f, 1.0f);
            }
        });
    }

    /// <summary>
    /// Pulls one colour toward its own luminance-matched grey until every channel lies within
    /// [0,1], preserving hue and luminance.
    ///
    /// Writing the colour as grey + t·(colour − grey), the smallest t that brings the worst
    /// channel to the boundary is found in closed form, so this costs a handful of arithmetic
    /// ops rather than an iterative search. Pixels already in gamut take t = 1 and are untouched.
    ///
    /// The luminance itself is clamped first: a pixel brighter than the destination's white
    /// cannot be fixed by desaturating (its grey is out of range too), so it is tone-limited and
    /// then desaturated against the limited grey.
    /// </summary>
    internal static void Desaturate(ref float r, ref float g, ref float b,
                                   float ly, float lg, float lb)
    {
        if (r >= 0f && r <= 1f && g >= 0f && g <= 1f && b >= 0f && b <= 1f) return;

        float y = Math.Clamp(ly * r + lg * g + lb * b, 0.0f, 1.0f);

        // Largest t in [0,1] keeping grey + t·(c − grey) inside [0,1] for all three channels.
        float t = 1.0f;
        t = Math.Min(t, Limit(r, y));
        t = Math.Min(t, Limit(g, y));
        t = Math.Min(t, Limit(b, y));
        t = Math.Clamp(t, 0.0f, 1.0f);

        r = y + t * (r - y);
        g = y + t * (g - y);
        b = y + t * (b - y);

        // How far along grey→c we may travel before c leaves [0,1].
        static float Limit(float c, float y)
        {
            float d = c - y;
            if (d > 1e-9f) return (1.0f - y) / d;     // heading for the ceiling
            if (d < -1e-9f) return y / -d;            // heading for the floor
            return 1.0f;                              // channel sits on the neutral
        }
    }

    /// <summary>
    /// Re-renders a frame the pipeline already encoded as sRGB into <paramref name="to"/>.
    ///
    /// The BASIC output intent bakes the sRGB TRC in as the last step of Stage 2, for the preview
    /// as much as for the export, so by the time an exporter sees the data it is sRGB-encoded.
    /// Rather than restructure that shared path, this undoes the TRC, converts in linear light,
    /// and applies the destination's own curve. The inverse is exact, so a destination of sRGB is
    /// a true no-op and every other destination is as correct as converting before encoding.
    ///
    /// Only valid under <see cref="OutputIntent.Basic"/>. NONE-intent output is linear and has no
    /// TRC to undo — call <see cref="Convert"/> and <see cref="Encode"/> directly for that.
    /// </summary>
    public static void FromSrgbEncoded(float[] data, ColorSpaceDef to,
                                       GamutMapping mapping = GamutMapping.Desaturate)
    {
        if (to == ColorSpaces.Srgb) return;

        Srgb.ApplyInverseInPlace(data);
        Convert(data, ColorSpaces.Srgb, to, mapping);
        Encode(data, to);
    }

    /// <summary>
    /// Applies <paramref name="space"/>'s encoding TRC in place, taking linear to encoded.
    ///
    /// The curve comes from <see cref="ColorSpaceDef.Transfer"/> — the space's own declaration —
    /// so this and <see cref="Decode"/> read the SAME field and are inverses by construction.
    /// They used to infer it from the name in two places that disagreed; see the remarks on
    /// <see cref="TransferFunction"/> for what that cost.
    /// </summary>
    public static void Encode(float[] data, ColorSpaceDef space)
    {
        switch (space.Transfer)
        {
            case TransferFunction.SrgbPiecewise:
                Srgb.ApplyForwardInPlace(data);
                return;

            case TransferFunction.Linear:
                return;

            default:
                float g = 1.0f / (float)space.Gamma;
                ParallelSweep.Over(data.Length, (from, to) =>
                {
                    for (int i = from; i < to; i++)
                        data[i] = MathF.Pow(Math.Clamp(data[i], 0.0f, 1.0f), g);
                });
                return;
        }
    }

    /// <summary>
    /// Undoes <see cref="Encode"/> in place, taking encoded back to linear.
    ///
    /// The exact inverse, curve for curve, so an encode/decode pair is a true round trip. Needed
    /// wherever a render arrives already encoded and has to be re-containered — the print-film
    /// path, whose cube emits Rec709, is the current caller, and the one the mismatch broke.
    /// </summary>
    public static void Decode(float[] data, ColorSpaceDef space)
    {
        switch (space.Transfer)
        {
            case TransferFunction.SrgbPiecewise:
                Srgb.ApplyInverseInPlace(data);
                return;

            case TransferFunction.Linear:
                return;

            default:
                float g = (float)space.Gamma;
                ParallelSweep.Over(data.Length, (from, to) =>
                {
                    for (int i = from; i < to; i++)
                        data[i] = MathF.Pow(Math.Clamp(data[i], 0.0f, 1.0f), g);
                });
                return;
        }
    }

    // Fused export kernels use the same inverse TRC without retaining a decoded frame.
    internal readonly struct SampleDecoder(ColorSpaceDef space)
    {
        private readonly float[]? _lut = space.Transfer == TransferFunction.SrgbPiecewise ? Srgb.InverseLut : null;
        private readonly bool _power = space.Transfer == TransferFunction.Power;
        private readonly float _gamma = (float)space.Gamma;

        public float Decode(float value)
        {
            if (_lut is not null) return _lut[Srgb.LutIndex(value)];
            return _power ? MathF.Pow(Math.Clamp(value, 0f, 1f), _gamma) : value;
        }
    }

    /// <summary>
    /// The power-curve exponent for a space whose TRC is <see cref="TransferFunction.Power"/>,
    /// for consumers that must describe the curve rather than apply it —
    /// <see cref="IccProfiles"/> writing a 'curv' tag is the only one.
    ///
    /// Scene-linear spaces report 1.0, which is what an ICC profile should say. A piecewise space
    /// has no single exponent and must not be described by one, so asking for it is a caller bug
    /// rather than something to approximate with 2.2 — that silent approximation is exactly what
    /// the old name-keyed lookup did.
    /// </summary>
    public static double EncodingGamma(ColorSpaceDef space) => space.Transfer switch
    {
        TransferFunction.Power => space.Gamma,
        TransferFunction.Linear => 1.0,
        _ => throw new InvalidOperationException(
                 $"{space.Name} 的传递函数是分段曲线，没有单一 gamma 可用。"),
    };

    /// <summary>
    /// Whether <paramref name="space"/> is display-referred, i.e. whether its encoded values are
    /// bounded and carry a perceptual ramp that Stage 2's definitions rely on.
    ///
    /// ACEScg is the one registered space that is NOT: it is scene-linear, so encoding into it is
    /// the identity and its values are unbounded above. Stage 2 must never run in it — contrast
    /// pivoting on 0.5 and levels' [0,1] endpoints are meaningless there.
    /// </summary>
    public static bool IsDisplayReferred(ColorSpaceDef space) =>
        !space.Name.Equals("ACEScg", StringComparison.OrdinalIgnoreCase);
}
