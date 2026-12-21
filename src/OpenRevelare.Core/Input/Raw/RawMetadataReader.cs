using OpenRevelare.Core.NativeRaw;

namespace OpenRevelare.Core;

internal static class RawMetadataReader
{
    /// <summary>
    /// The camera's own colour matrix: linear camera-native RGB → linear sRGB, row-major 3×3.
    /// Null when the file is not a RAW we can open, or the camera is not in LibRaw's database.
    ///
    /// This is the piece that makes the pipeline's colour input KNOWN rather than assumed.
    /// <see cref="RawDecode.DecodeRaw(string, RawDecode.FbddMode)"/> decodes camera-native on purpose — the density
    /// maths wants the sensor's own numbers, undisturbed — but that leaves the result in a space
    /// whose primaries nothing had recorded. Calling the result "sRGB" was a label of
    /// convenience, and it is precisely the gap chroma_grade grew into: with no characterised
    /// input there was no conversion to perform, so a scalar was the only lever left.
    ///
    /// LibRaw derives this from the camera's published colorimetry (its cam_xyz, composed with
    /// XYZ→sRGB). Rows sum to 1, so a neutral in camera space stays neutral in sRGB — the
    /// conversion changes chromaticity, never the grey axis, which is what makes it safe to
    /// apply after t_base normalisation has already set the white.
    /// </summary>
    internal static double[,]? CameraToSrgbMatrix(string path) => CameraToSrgbMatrix(path, out _);

    /// <summary>
    /// As above, reporting WHY the matrix is unavailable. The reason matters to the user: "this
    /// camera is not in LibRaw's database" and "the file could not be opened at all" call for
    /// completely different responses, and a single "no colour data" message conflates them.
    /// </summary>
    internal static double[,]? CameraToSrgbMatrix(string path, out string diagnosis)
    {
        diagnosis = "";
        try
        {
            // OpenFile alone is enough: the colour matrix comes from the camera's metadata, which
            // the header parse already has. Calling Unpack() first would decode the entire raw
            // frame to read nine numbers — measured at 3.5 s per file against 14 ms without it.
            using RawContext ctx = RawContext.OpenFile(path);

            return ReadCameraMatrix(ctx, out diagnosis);
        }
        catch (Exception ex)
        {
            // A colour probe must never break opening a file — but it must not hide why either.
            diagnosis = CoreText.F($"读取失败：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static double[,]? ReadCameraMatrix(RawContext ctx, out string diagnosis)
    {
        diagnosis = "";
        var m = ctx.RgbCamera;
        if (Enumerable.Range(0, 3).Any(r => !float.IsFinite(m[r,3]) || Math.Abs(m[r,3]) > 1e-6))
        {
            diagnosis = "Four-colour camera matrix requires a four-channel transform";
            return null;
        }
        var result = new double[3, 3];
        double sum = 0;
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                result[r, c] = m[r, c];
                if (!double.IsFinite(result[r, c]))
                {
                    diagnosis = "Invalid non-finite camera matrix";
                    return null;
                }
                sum += Math.Abs(result[r, c]);
            }

        // An unknown camera leaves the matrix all-zero; an identity means LibRaw had nothing
        // to say either. Both are "no characterisation available", not a usable transform.
        if (sum < 1e-6)
        {
            diagnosis = CoreText.F($"矩阵全零（{ctx.ImageParams.Make} {ctx.ImageParams.Model}）");
            return null;
        }

        bool identity = true;
        for (int r = 0; r < 3 && identity; r++)
            for (int c = 0; c < 3; c++)
                if (Math.Abs(result[r, c] - (r == c ? 1.0 : 0.0)) > 1e-6) { identity = false; break; }

        if (identity)
        {
            // LibRaw parsed the file but has no colorimetry for this body — its camera table
            // stops before the newer ones. Try the hand-maintained fallback before giving up.
            string make = ctx.ImageParams.Make, model = ctx.ImageParams.Model;
            double[,]? fb = CameraMatrixFallback.CameraToSrgb(make, model);
            if (fb is not null)
            {
                diagnosis = CoreText.F($"内置后备矩阵（{make} {model}）");
                return fb;
            }
            diagnosis = CoreText.F($"LibRaw 与内置后备表都没有这台相机（{make} {model}）");
            return null;
        }

        diagnosis = CoreText.F($"LibRaw 的相机矩阵（{ctx.ImageParams.Make} {ctx.ImageParams.Model}）");
        return result;
    }

    /// <summary>File/decoder evidence only; does not infer a film stock or illuminant.</summary>
    internal static RawColorMetadata ReadColorMetadata(string path)
    {
        using RawContext ctx = RawContext.OpenFile(path);
        var (make, model) = ctx.ImageParams;
        double[,]? matrix = ReadCameraMatrix(ctx, out string evidence);
        double[][]? rows = matrix is null ? null : Enumerable.Range(0, 3)
            .Select(r => Enumerable.Range(0, 3).Select(c => matrix[r,c]).ToArray()).ToArray();
        float[] wb = ctx.CameraMultipler;
        double[]? gains = wb.Take(3).All(v => float.IsFinite(v) && v > 0)
            ? new[] { (double)wb[0] / wb[1], 1d, (double)wb[2] / wb[1] } : null;
        return new(make, model, gains, rows, evidence, ctx.Levels, Native.BuildInfo);
    }

    /// <summary>
    /// The camera's AS-SHOT white balance, normalised to unit gain on green — the multipliers
    /// that turn a UniWB decode back into what the camera itself would have called neutral.
    /// Null when the file is not a RAW we can open, or carries no usable as-shot coefficients.
    ///
    /// STRICTLY A VIEWING AID, and the reason it is not part of any decode: the pipeline decodes
    /// UniWB on purpose (see <see cref="RawLibRawSession.OpenAndProcess"/>), because the density maths wants the
    /// sensor's own untouched numbers and t_base normalisation sets the white itself. But UniWB
    /// pixels shown raw are not what the negative looks like — a Bayer sensor's green channel
    /// has roughly twice the response of red and blue, so an un-inverted frame displayed at unit
    /// gain reads GREEN, and the orange film base the user is being asked to point at does not
    /// look orange. Applying these gains for display only makes the negative on screen look like
    /// the negative on the light table, while every number Stage 1 measures still comes off the
    /// UniWB buffer underneath.
    ///
    /// GREEN-NORMALISED rather than raw cam_mul so the vector has a defined scale at all: cam_mul's
    /// own is not dependable (green is typically 1.0 already, but some bodies report 256-based
    /// integers), and a consumer should not have to guess which convention it was handed.
    ///
    /// THIS DIVISION IS NOT WHAT HOLDS THE BRIGHTNESS, and was once mistaken for it. Pinning green
    /// at unit gain leaves red and blue free to rise — as-shot coefficients run roughly 2.2 / 1.0
    /// / 1.5 under daylight — which lifts the picture by about a third of a stop. The absolute
    /// level genuinely is not ours to set, and <see cref="NegativeView.ApplyWhiteBalance"/> is
    /// where that is enforced: it renormalises this vector onto constant luminance before it
    /// touches a pixel. Only the RATIOS here are meaningful, and they are all it reads.
    /// </summary>
    internal static double[]? CameraWhiteBalance(string path)
    {
        try
        {
            // Header parse only, like CameraToSrgbMatrix: cam_mul comes from metadata, and
            // Unpack() here would cost seconds to read three numbers.
            using RawContext ctx = RawContext.OpenFile(path);

            // cam_mul is (R, G1, B, G2). G2 is 0 on three-multiplier bodies, so G1 is the green
            // reference either way.
            double r = ctx.CameraMultipler[0], g = ctx.CameraMultipler[1], b = ctx.CameraMultipler[2];

            // No as-shot record (all zero), or a green of zero we cannot normalise against:
            // "unknown", not "unit gain" — the caller shows the UniWB frame rather than
            // scaling by garbage.
            if (!(g > 0) || !(r > 0) || !(b > 0)) return null;
            if (!double.IsFinite(r) || !double.IsFinite(g) || !double.IsFinite(b)) return null;

            return new[] { r / g, 1.0, b / g };
        }
        catch
        {
            return null;   // a metadata probe must never break the view it decorates
        }
    }

    internal static string NativeBuildInfo
    {
        get
        {
            try { return Native.BuildInfo; }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            { return $"RAW decoder unavailable: {ex.GetType().Name}"; }
        }
    }
}
