using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

internal static class TiffColorTransform
{
    /// <summary>
    /// Colour handling for a scanner TIFF, resolved once per file from its ICC profile
    /// and then applied per pixel. See <see cref="IccRead"/> for why both steps matter.
    /// </summary>
    internal readonly struct IccTransform
    {
        /// <summary>Per-channel encoded→linear LUTs; null when the file is already linear.</summary>
        public float[][]? Luts { get; init; }

        /// <summary>Device→working-space linear matrix; null on LUT-only profiles (step
        /// skipped). See <see cref="IccRead.ReadMatrix"/> for why the destination is the
        /// working space and not sRGB.</summary>
        public double[,]? Matrix { get; init; }

        public bool IsIdentity => Luts is null && Matrix is null;
    }

    /// <summary>
    /// Resolve the ICC transform for a file. <paramref name="inputIsSrgb"/> forces the
    /// plain sRGB inverse and bypasses the profile entirely, preserving the old
    /// caller contract; otherwise the profile's own curves and matrix are used.
    ///
    /// <paramref name="bps"/> decides the UNTAGGED case, where nothing in the file says what its
    /// numbers mean — see <see cref="UntaggedTransform"/>.
    /// </summary>
    internal static IccTransform ResolveIcc(Tiff tif, bool inputIsSrgb, string path, int bps)
    {
        if (inputIsSrgb) return default;
        byte[]? icc = TiffRuntime.ReadIccBytes(tif);
        if (icc is null) return UntaggedTransform(path, bps);

        // Step 1 — per-channel TRC. Skipped when every channel is already identity,
        // so a genuinely linear scan keeps its exact sample values.
        float[][]? luts = IccRead.BuildTrcLuts(icc, out bool allLinear);
        if (allLinear) luts = null;

        // Step 2 — device→working-space primaries. Null (skipped) on LUT-only profiles.
        return new IccTransform { Luts = luts, Matrix = IccRead.ReadMatrix(icc) };
    }

    /// <summary>
    /// The UNTAGGED case: no embedded ICC, so nothing in the file states what its numbers mean and
    /// the encoding has to be inferred from the one thing that is always present — the bit depth.
    ///
    /// A Flextight declaration wins when there is one: it is an actual statement by the scanner,
    /// not an inference. Only when that comes back empty does the bit-depth rule apply.
    ///
    /// EIGHT BITS IS NEVER LINEAR IN PRACTICE. Linear light quantised to 256 steps puts roughly
    /// half of them above 18% grey and leaves the shadows in single digits, which is unusable for
    /// a negative — the density range this pipeline exists to invert lives precisely where 8-bit
    /// linear has no codes left. That is why the sRGB convention exists for untagged 8-bit files,
    /// and why every photo viewer applies it. Reading such a file as linear does not merely
    /// darken it: it COMPRESSES CHANNEL RATIOS toward neutral (a measured orange film base moved
    /// from a true R/B of 7.5 to 2.5), so the Stage-1 film-base and D_max estimators see a mask
    /// far weaker and flatter than the real one, invert against it, and throw the residual out as
    /// a colour cast. Manual sampling could absorb that error by eye; the automatic path cannot.
    ///
    /// SIXTEEN BITS IS LEFT ALONE. There the linear assumption is at least arguable — it is the
    /// depth real linear scans are written at — and silently regamma-ing existing 16-bit rolls
    /// would move calibrations that are currently correct. An untagged 16-bit sRGB file does
    /// exist, but it needs an explicit declaration to resolve, not a guess made here.
    /// </summary>
    private static IccTransform UntaggedTransform(string path, int bps)
    {
        IccTransform flextight = FlextightTransform(path);
        if (!flextight.IsIdentity) return flextight;
        return bps == 8 ? new IccTransform { Luts = Srgb.BuildDecodeLuts() } : default;
    }

    /// <summary>
    /// Fallback for a file with NO embedded ICC: recover the transfer function from a Flextight
    /// scanner's own settings block if that is what this is.
    ///
    /// Only reached when <see cref="TiffRuntime.ReadIccBytes"/> came back empty, so it cannot override a real
    /// profile. A Flextight .fff claims <c>EmbedProfile = true</c> and then embeds nothing, which
    /// is precisely the case that used to be read as "already linear" — see
    /// <see cref="FlextightMeta"/> for what that costs.
    ///
    /// Only the TRC is filled in. No matrix is applied: the file names its space
    /// "Negative RGB standard" but carries no primaries for it, and inventing a matrix would put
    /// an uncharacterised guess in the colour path. Gamma is declared and therefore honoured;
    /// primaries are not declared and therefore left alone.
    /// </summary>
    private static IccTransform FlextightTransform(string path)
    {
        var meta = FlextightMeta.Read(path);
        if (!meta.HasEncodingGamma) return default;
        return new IccTransform { Luts = FlextightMeta.BuildGammaLuts(meta.Gamma!.Value) };
    }

    /// <summary>Apply the resolved ICC transform to one pixel, in place.</summary>
    internal static void ApplyIcc(
        in IccTransform t,
        ref float r,
        ref float g,
        ref float b,
        bool preserveExtendedRange)
    {
        if (t.Luts is { } luts)
        {
            r = luts[0][Lut16Index(r)];
            g = luts[1][Lut16Index(g)];
            b = luts[2][Lut16Index(b)];
        }
        if (t.Matrix is { } m)
        {
            double nr = m[0, 0] * r + m[0, 1] * g + m[0, 2] * b;
            double ng = m[1, 0] * r + m[1, 1] * g + m[1, 2] * b;
            double nb = m[2, 0] * r + m[2, 1] * g + m[2, 2] * b;
            // Frozen integer scanner admission clips low-going matrix results. IEEE-float TIFF is
            // explicitly an extended-range interchange, so applying that compatibility clamp to
            // a linear ACEScg round-trip would silently destroy legitimate negative channels.
            r = preserveExtendedRange ? (float)nr : (float)Math.Max(nr, 0.0);
            g = preserveExtendedRange ? (float)ng : (float)Math.Max(ng, 0.0);
            b = preserveExtendedRange ? (float)nb : (float)Math.Max(nb, 0.0);
        }
    }

    private static int Lut16Index(float v)
        => (int)(Math.Clamp(v, 0.0f, 1.0f) * 65535.0f + 0.5f);

    /// <summary>
    /// One code step of the source file expressed in the LINEAR units the buffer actually holds —
    /// measured at the shadow end, which is the only place it matters.
    ///
    /// <paramref name="codeStep"/> (1/255 or 1/65535) is the step in the ENCODED domain. The
    /// buffer stores linearised values, so stamping the encoded step would overstate the shadow
    /// lattice by the slope of the transfer curve — on sRGB that is ~13x at the bottom of the
    /// range, which turns a guard against quantisation noise into one that discards ordinary
    /// samples (measured: it pulled a perfectly healthy red endpoint from 1.96 down to 1.56).
    ///
    /// Evaluated as the gap between the two lowest codes because that is where the density
    /// uncertainty is decided; both sRGB and a pure-power TRC have their finest linear spacing
    /// there, so this is also the conservative end. Under sRGB's linear toe the spacing is
    /// genuinely constant across the low codes, which is exactly the region the endpoint guard
    /// judges.
    ///
    /// Falls back to the encoded step when no transform applies — a genuinely linear file already
    /// stores what it encoded.
    /// </summary>
    internal static double ShadowStep(float codeStep, in IccTransform icc, bool inputIsSrgb)
    {
        if (inputIsSrgb) return Srgb.SrgbToLinear(codeStep) - Srgb.SrgbToLinear(0f);
        if (icc.Luts is { } luts)
        {
            // The TRC LUTs are indexed over the ENCODED range; sample the first two source codes.
            float[] lut = luts[1];   // green: the channel the luma-ish statistics lean on
            double lo = lut[Lut16Index(0f)];
            double hi = lut[Lut16Index(codeStep)];
            double gap = hi - lo;
            if (gap > 0) return gap;
        }
        return codeStep;
    }

    internal static void EnsureValidInputProfile(
        IColorManagementEngine colorManagement,
        ColorProfileRef profile,
        string path,
        string role)
    {
        ProfileValidationResult validation;
        try
        {
            validation = colorManagement.Validate(profile);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new ColorManagementException(
                $"Managed TIFF input could not validate the {role} ICC profile for " +
                $"'{Path.GetFileName(path)}' ({profile.Identity}).",
                ex);
        }

        if (!validation.IsValid)
        {
            throw new ColorManagementException(
                $"Managed TIFF input rejected the {role} ICC profile for " +
                $"'{Path.GetFileName(path)}' ({profile.Identity}): {validation.Message}");
        }
    }

    /// <summary>
    /// The four lattice probes — black, then one source code in each primary — through
    /// <paramref name="transform"/>. Twelve floats in, twelve out; see the caller for why they
    /// no longer ride along with the image.
    /// </summary>
    internal static double MeasureSourceStep(IColorTransformLease transform, float codeStep, string path)
    {
        var probes = new float[12];
        probes[3] = codeStep;
        probes[7] = codeStep;
        probes[11] = codeStep;
        try
        {
            transform.Apply(probes, probes, 4);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new ColorManagementException(
                $"Managed input failed while applying the ICC transform to the lattice " +
                $"probes for '{Path.GetFileName(path)}'.",
                ex);
        }
        return ManagedQuantisationStep(probes);
    }

    private static double ManagedQuantisationStep(ReadOnlySpan<float> convertedProbes)
    {
        ReadOnlySpan<float> black = convertedProbes[..3];
        double largest = 0.0;
        for (int probe = 1; probe < 4; probe++)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                double difference = Math.Abs(convertedProbes[probe * 3 + channel] - black[channel]);
                if (double.IsFinite(difference)) largest = Math.Max(largest, difference);
            }
        }
        return largest;
    }
}
