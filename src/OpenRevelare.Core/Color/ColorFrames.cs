using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>Stable semantic identity of the working representation.</summary>
public readonly record struct WorkingSpaceId(string Name, int Version)
{
    public static WorkingSpaceId LinearAcesCgV1 { get; } = new("linear ACEScg F32", 1);
}

public enum WorkingAdmission
{
    ConvertedFromCharacterized,
    AlreadyLinearAcesCg,
    ExplicitUncharacterizedPassthrough,
    LegacyPartialIccTransform,
    LegacyUncharacterizedPassthrough,
}

/// <summary>Where a decoded frame came from and how its original meaning was resolved.</summary>
public sealed record SourceDescriptor
{
    public string StableSourceId { get; }
    public string DisplayName { get; }
    public PixelEncoding OriginalEncoding { get; }
    public string DecodeRecipe { get; }

    public SourceDescriptor(
        string stableSourceId,
        string displayName,
        PixelEncoding originalEncoding,
        string decodeRecipe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableSourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(originalEncoding);
        ArgumentException.ThrowIfNullOrWhiteSpace(decodeRecipe);
        StableSourceId = stableSourceId;
        DisplayName = displayName;
        OriginalEncoding = originalEncoding;
        DecodeRecipe = decodeRecipe;
    }
}

/// <summary>Decoded pixels whose encoding still describes those exact numbers.</summary>
public sealed class SourceFrame
{
    public ImageBuffer Pixels { get; }
    public PixelEncoding Encoding { get; }
    public SourceDescriptor Source { get; }

    public SourceFrame(ImageBuffer pixels, PixelEncoding encoding, SourceDescriptor source)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentNullException.ThrowIfNull(source);
        if (!Equals(encoding, source.OriginalEncoding))
            throw new ArgumentException("Source descriptor encoding must describe the same pixels.", nameof(source));
        Pixels = pixels;
        Encoding = encoding;
        Source = source;
    }
}

/// <summary>
/// Pixels admitted to the render working domain. Legacy admission is explicit: it preserves the
/// v1 look without rewriting an unknown camera/scanner source as a characterized profile.
/// </summary>
public sealed class WorkingFrame
{
    public ImageBuffer Pixels { get; }
    public WorkingSpaceId Space { get; }
    public WorkingAdmission Admission { get; }
    public SourceDescriptor Source { get; }

    public WorkingFrame(
        ImageBuffer pixels,
        WorkingSpaceId space,
        WorkingAdmission admission,
        SourceDescriptor source)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentNullException.ThrowIfNull(source);
        Pixels = pixels;
        Space = space;
        Admission = admission;
        Source = source;
    }

    public WorkingFrame WithPixels(ImageBuffer pixels) => new(pixels, Space, Admission, Source);
}

public enum ColorPipelineVersion
{
    LegacyV1 = 1,
    ManagedV2 = 2,
    DiV3 = 3,
}

public enum RenderSignalKind
{
    LegacyOrAssumedWorking,
    CineonPrintingDensityLog,
    DisplayReferred,
    ExtendedLinearCarrier,
    PositiveSceneLinear,
    ReconstructedSceneLinear,
}

/// <summary>Only effective post-v6 transforms get an extension. Dormant grades are excluded.</summary>
public abstract record RenderTransformIdentity
{
    public sealed record Paper(string Stock, double Grade, double Matte, double Flash, string Toning,
        double Red, double Green, double Blue, double Contrast, DarkroomBlackPointMode Mode, int BorderPixels = 0)
        : RenderTransformIdentity;
    public sealed record Digital(double Peak, Aces2ReferenceMode ReferenceMode = Aces2ReferenceMode.ModernDisplay) : RenderTransformIdentity;
    public sealed record Creative(DigitalCinemaDrt Drt, double Peak, bool Derived, string Path,
        string FileSha256, string LatticeSha256, string Input, string Output, double MasterPeakNits, double Strength,
        Aces2ReferenceMode ReferenceMode = Aces2ReferenceMode.ModernDisplay)
        : RenderTransformIdentity;
    public sealed record Print(string FileSha256, string LatticeSha256, string Output, double PeakNits)
        : RenderTransformIdentity;
    public sealed record Companion(RenderTransformIdentity? Template, RenderTransformIdentity? Master)
        : RenderTransformIdentity;

    internal static RenderTransformIdentity? For(FrameParams p)
    {
        if (p.IsPositiveFilm || p.OutputIntent == OutputIntent.None) return null;
        if (p.UsesCreativeLut(ColorPipelineVersion.DiV3))
        {
            var di = p.CinemaDiSettings;
            var look = di.DigitalCreativeContract!;
            return new Creative(di.DigitalDrt, p.DerivedFromPeakNits ?? (p.ResolvedOutputTarget.IsExtended ? p.HdrPeakNits : 100),
                p.DerivedFromPeakNits.HasValue, di.DigitalCreativeLut, look.FileSha256, look.LatticeSha256,
                look.Input, look.Output, look.MasterPeakNits, di.DigitalCreativeLutStrength,
                di.DigitalDrt == DigitalCinemaDrt.Aces2V1
                    ? di.Aces2Reference : Aces2ReferenceMode.ModernDisplay);
        }
        if (PrintStockCatalog.UsesWideBound(p))
        {
            bool hdr = p.ResolvedOutputTarget.IsExtended;
            if (p.CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.DigitalCinema)
                return new Digital(hdr ? p.HdrPeakNits : 100, p.CinemaDiSettings.Aces2Reference);
            if (PrintStockCatalog.Find(p.PrintLut) is { } stock)
            {
                var member = hdr ? stock.Hdr : stock.Sdr;
                return new Print(member.Sha256, member.LatticeSha256, member.Output, hdr ? p.HdrPeakNits : 100);
            }
            var pq = p.CinemaDiSettings.ExternalContract!;
            return new Print(pq.FileSha256, pq.LatticeSha256, FormattableString.Invariant(
                $"Rec2020Pq/{pq.MasterPeakNits:R}/{(hdr ? "native" : "derived")}/{p.DerivedFromPeakNits:R}"), hdr ? p.HdrPeakNits : 100);
        }
        var d = p.DarkroomSettings;
        if (p.RenderWorkflow == RenderWorkflowMode.Darkroom &&
            (d.BlackPointMode != DarkroomBlackPointMode.PaperProof || d.PrePaperContrast != 1))
        {
            var stock = DarkroomPaperCatalog.Resolve(d.PaperStock, p.Monochrome);
            var u = d.EnlargerLogExposure;
            return new Paper(stock.Id, stock.IsMonochrome ? d.PaperGrade : 2, d.PaperSurfaceMatte, d.PaperPreflash,
                stock.IsMonochrome ? d.BwToning : "", u[0], u[1], u[2], d.PrePaperContrast, d.BlackPointMode);
        }
        if (p.AllowsPrintLut(ColorPipelineVersion.DiV3) && p.CinemaDiSettings.ExternalContract is { } contract
            && (contract.Output != nameof(LutOutputEncoding.Rec2020Pq) || p.ResolvedOutputTarget.IsExtended))
            return new Print(contract.FileSha256, contract.LatticeSha256, contract.Output,
                p.ResolvedOutputTarget.IsExtended ? p.HdrPeakNits : 0);
        return null;
    }

    internal void Write(BinaryWriter writer)
    {
        switch (this)
        {
            case Paper p:
                writer.Write("paper/v1");
                writer.Write(p.Stock); writer.Write(p.Grade); writer.Write(p.Matte); writer.Write(p.Flash);
                writer.Write(p.Toning); writer.Write(p.Red); writer.Write(p.Green); writer.Write(p.Blue);
                writer.Write(p.Contrast); writer.Write((int)p.Mode); writer.Write(p.BorderPixels);
                break;
            case Creative c:
                writer.Write("digital/creative/v1/" + NegativeSceneAdapter.Id);
                writer.Write((int)c.Drt); writer.Write(c.Peak); writer.Write(c.Derived);
                writer.Write(c.Path); writer.Write(c.FileSha256); writer.Write(c.LatticeSha256);
                writer.Write(c.Input); writer.Write(c.Output); writer.Write(c.MasterPeakNits); writer.Write(c.Strength); writer.Write((int)c.ReferenceMode);
                break;
            case Digital digital:
                writer.Write("aces2/v1/" + NegativeSceneAdapter.Id);
                writer.Write(digital.Peak); writer.Write((int)digital.ReferenceMode);
                break;
            case Print p:
                writer.Write("film_print/cineon_print_density_full/v1");
                writer.Write(p.FileSha256); writer.Write(p.LatticeSha256); writer.Write(p.Output); writer.Write(p.PeakNits);
                break;
            case Companion c:
                writer.Write(c.Master is Digital || c.Master is Print print && print.Output.StartsWith("Rec2020Pq", StringComparison.Ordinal) ? "matched_base/v2" : "matched_base/v1");
                writer.Write(c.Template != null); c.Template?.Write(writer);
                writer.Write(c.Master != null); c.Master?.Write(writer);
                break;
            default: throw new NotSupportedException("Unknown render transform.");
        }
    }
}

public sealed record OutputRecipe
{
    public RenderTransformIdentity? TransformIdentity { get; init; }
    public ColorPipelineVersion PipelineVersion { get; }
    public ColorProfileRef RequestedOutputProfile { get; }
    public RenderingIntent Intent { get; }
    public bool BlackPointCompensation { get; }
    public string GamutPolicy { get; }
    public string PrintLutIdentity { get; }
    public bool PixelProfileMismatch { get; }
    /// <summary>Authoritative sample interpretation, including non-ICC DI handoffs.</summary>
    public RenderSignalKind SignalKind { get; init; }
    public ExportDeliveryIntent DeliveryIntent { get; init; } = ExportDeliveryIntent.Finished;
    internal bool IsPositiveFilm { get; init; }
    public bool OmitIccOnExport { get; init; }

    public OutputRecipe(
        ColorPipelineVersion pipelineVersion,
        ColorProfileRef requestedOutputProfile,
        RenderingIntent intent,
        bool blackPointCompensation,
        string gamutPolicy,
        string printLutIdentity,
        bool pixelProfileMismatch)
    {
        ArgumentNullException.ThrowIfNull(requestedOutputProfile);
        ArgumentException.ThrowIfNullOrWhiteSpace(gamutPolicy);
        ArgumentNullException.ThrowIfNull(printLutIdentity);
        PipelineVersion = pipelineVersion;
        RequestedOutputProfile = requestedOutputProfile;
        Intent = intent;
        BlackPointCompensation = blackPointCompensation;
        GamutPolicy = gamutPolicy;
        PrintLutIdentity = printLutIdentity;
        PixelProfileMismatch = pixelProfileMismatch;
    }
}

public enum FingerprintUnavailableReason
{
    LegacyPipelineHasNoVersionedRecipe,
    TransientPreview,
}

public abstract record RenderFingerprint
{
    private static readonly byte[] SchemaMarker =
        Encoding.UTF8.GetBytes("OpenRevelare.RenderFingerprint/v1");

    private RenderFingerprint() { }

    public sealed record Computed : RenderFingerprint
    {
        public string Sha256Hex { get; }

        public Computed(string sha256Hex) => Sha256Hex = Validate(sha256Hex);

        private static string Validate(string value)
        {
            _ = ProfileIdentity.Parse(value);
            return value.ToLowerInvariant();
        }
    }

    public sealed record Unavailable(FingerprintUnavailableReason Reason) : RenderFingerprint;

    /// <summary>
    /// Computes the stable managed identity of the exact rendered handoff. Integers and
    /// IEEE-754 sample bits are serialized little-endian so the same pixels/profile/recipe hash
    /// identically on every supported platform. Display state is deliberately absent.
    /// </summary>
    public static Computed ComputeManaged(
        ImageBuffer pixels,
        CharacterizedPixelEncoding encoding,
        OutputRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.PipelineVersion is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentException(
                "Only managed renders have a versioned fingerprint recipe.", nameof(recipe));

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SchemaMarker);

        AppendInt32(hash, pixels.Width);
        AppendInt32(hash, pixels.Height);
        AppendInt32(hash, pixels.Data.Length);
        AppendFloatBits(hash, pixels.Data);

        AppendProfile(hash, encoding.Profile);
        AppendInt32(hash, (int)encoding.Reference);
        AppendInt32(hash, (int)encoding.Transfer);
        AppendInt32(hash, (int)encoding.Range);

        AppendInt32(hash, (int)recipe.PipelineVersion);
        AppendProfile(hash, recipe.RequestedOutputProfile);
        AppendInt32(hash, (int)recipe.Intent);
        AppendBoolean(hash, recipe.BlackPointCompensation);
        AppendString(hash, recipe.GamutPolicy);
        AppendString(hash, StablePrintLutFingerprintIdentity(recipe.PrintLutIdentity));
        AppendBoolean(hash, recipe.PixelProfileMismatch);
        if (recipe.PipelineVersion == ColorPipelineVersion.DiV3)
        {
            AppendInt32(hash, (int)recipe.SignalKind);
            AppendBoolean(hash, recipe.OmitIccOnExport);
            if (!recipe.IsPositiveFilm) AppendInt32(hash, (int)recipe.DeliveryIntent);
            if (recipe.TransformIdentity is { } transform)
            {
                using var block = new MemoryStream();
                using (var writer = new BinaryWriter(block, Encoding.UTF8, leaveOpen: true)) transform.Write(writer);
                AppendString(hash, "OpenRevelare.RenderTransform/v1");
                AppendInt32(hash, checked((int)block.Length));
                hash.AppendData(block.GetBuffer().AsSpan(0, (int)block.Length));
            }
        }

        return new Computed(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    /// <summary>
    /// A project from the legacy era may still carry an external .cube filesystem path in the
    /// recipe. A path is diagnostic context, not render identity: the same file moves between
    /// machines. ManagedV2 currently rejects uncharacterized external cubes, so successful
    /// managed recipes use a portable built-in sentinel. Keep the fingerprint future-proof by
    /// accepting an explicit content identity and otherwise hashing only a stable external-LUT
    /// marker; the rendered pixel bits still distinguish different looks.
    /// </summary>
    private static string StablePrintLutFingerprintIdentity(string identity)
    {
        if (string.IsNullOrWhiteSpace(identity)) return string.Empty;
        if (PrintLuts.IsBuiltin(identity)) return identity.ToLowerInvariant();

        const string ContentPrefix = "sha256:";
        if (identity.StartsWith(ContentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                ProfileIdentity content = ProfileIdentity.Parse(identity[ContentPrefix.Length..]);
                return ContentPrefix + content.Sha256Hex;
            }
            catch (FormatException)
            {
                // An invalid content token is not allowed to smuggle a path-like, machine-local
                // value back into a supposedly deterministic fingerprint.
            }
            catch (ArgumentException)
            {
                // Empty/whitespace payload: treat it like every other unstable external token.
            }
        }

        return "external-print-lut:path-excluded";
    }

    private static void AppendProfile(IncrementalHash hash, ColorProfileRef profile)
    {
        byte[] bytes = profile.IccBytes.ToArray();
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }

    private static void AppendBoolean(IncrementalHash hash, bool value)
    {
        Span<byte> bytes = stackalloc byte[1];
        bytes[0] = value ? (byte)1 : (byte)0;
        hash.AppendData(bytes);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }

    private static void AppendFloatBits(IncrementalHash hash, ReadOnlySpan<float> values)
    {
        // Hash bounded views of the backing bytes. A float frame can have a valid sample
        // count while its total byte length exceeds the limit of a byte span.
        if (BitConverter.IsLittleEndian)
        {
            const int chunkSamples = 1 << 20;
            while (!values.IsEmpty)
            {
                int count = Math.Min(chunkSamples, values.Length);
                hash.AppendData(MemoryMarshal.AsBytes(values[..count]));
                values = values[count..];
            }
            return;
        }

        const int BatchFloats = 1024;
        Span<byte> bytes = stackalloc byte[BatchFloats * sizeof(float)];
        int offset = 0;
        while (offset < values.Length)
        {
            int count = Math.Min(BatchFloats, values.Length - offset);
            Span<byte> batch = bytes[..(count * sizeof(float))];
            for (int i = 0; i < count; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(
                    batch.Slice(i * sizeof(float), sizeof(float)),
                    BitConverter.SingleToInt32Bits(values[offset + i]));
            }
            hash.AppendData(batch);
            offset += count;
        }
    }
}

/// <summary>Immutable semantic handoff produced by the render boundary.</summary>
public sealed class RenderedFrame
{
    private readonly Func<RenderFingerprint>? _deferredFingerprint;
    private readonly RenderFingerprint? _eagerFingerprint;
    private RenderFingerprint? _fingerprint;
    internal CinemaMasterStamp? CinemaStamp { get; set; }

    public ImageBuffer Pixels { get; }
    public CharacterizedPixelEncoding Encoding { get; }
    /// <summary>Compatibility profile. When Recipe.OmitIccOnExport is true, the recipe
    /// defines a log signal without characterized primaries and no ICC conversion applies.</summary>
    public ColorProfileRef OutputProfile => Encoding.Profile;
    public OutputRecipe Recipe { get; }

    /// <summary>
    /// The render's stable identity, computed on first read.
    ///
    /// <para>
    /// DEFERRED ON PURPOSE. Computing it hashes every sample, which is not a rounding error:
    /// measured on a 5600X at ~2.06 GB/s, that is 2.3 ms for one drag frame, 9.3 ms for a 1600 px
    /// preview and 130 ms for a 24 MP export frame. Rendering paid all of it eagerly — including
    /// inline on the UI thread in the drag path, and a second time for the thumbnail copy — while
    /// the only consumer in the application is one line of the colour-diagnostics panel, which
    /// nobody reads on most renders. A diagnostic must not cost a fifth of a drag frame's budget.
    /// </para>
    ///
    /// <para>
    /// The value therefore describes the pixels as they are when first read, not as they were the
    /// instant the render returned. Rendered pixels are final by contract — every consumer either
    /// reads them or produces a new buffer — so the two coincide.
    /// </para>
    /// </summary>
    public RenderFingerprint Fingerprint =>
        _fingerprint ??= _eagerFingerprint ?? _deferredFingerprint!();

    /// <summary>
    /// Whether this frame carries a real fingerprint, answered WITHOUT computing one. Callers that
    /// only need to propagate the distinction must use this rather than testing
    /// <see cref="Fingerprint"/>, which would force the very work being deferred.
    /// </summary>
    public bool HasComputedFingerprint =>
        _deferredFingerprint is not null || _eagerFingerprint is RenderFingerprint.Computed;

    public RenderedFrame(
        ImageBuffer pixels,
        CharacterizedPixelEncoding encoding,
        OutputRecipe recipe,
        RenderFingerprint fingerprint)
        : this(pixels, encoding, recipe)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        _eagerFingerprint = fingerprint;
    }

    internal RenderedFrame(
        ImageBuffer pixels,
        CharacterizedPixelEncoding encoding,
        OutputRecipe recipe,
        Func<RenderFingerprint> deferredFingerprint)
        : this(pixels, encoding, recipe)
    {
        ArgumentNullException.ThrowIfNull(deferredFingerprint);
        _deferredFingerprint = deferredFingerprint;
    }

    private RenderedFrame(
        ImageBuffer pixels,
        CharacterizedPixelEncoding encoding,
        OutputRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentNullException.ThrowIfNull(encoding);
        ArgumentNullException.ThrowIfNull(recipe);
        Pixels = pixels;
        Encoding = encoding;
        Recipe = recipe;
    }

    /// <summary>
    /// Retains the exact encoding/profile/recipe identity when a post-render spatial operation
    /// (for example export downsampling) replaces only the pixel storage.
    /// </summary>
    public RenderedFrame WithPixels(ImageBuffer pixels) => WithPixels(pixels, Recipe);

    public RenderedFrame WithPaperBorder(ImageBuffer pixels)
    {
        if (Recipe.TransformIdentity is not RenderTransformIdentity.Paper paper) return WithPixels(pixels);
        return WithPixels(pixels, Recipe with
        {
            TransformIdentity = paper with { BorderPixels = (pixels.Width - Pixels.Width) / 2 },
        });
    }

    private RenderedFrame WithPixels(ImageBuffer pixels, OutputRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        // HasComputedFingerprint, not Fingerprint: the export path calls this for every
        // downsampled frame, and testing the value would hash the ORIGINAL buffer just to decide
        // whether the new one deserves a hash.
        return HasComputedFingerprint
            ? new RenderedFrame(
                pixels,
                Encoding,
                recipe,
                () => RenderFingerprint.ComputeManaged(pixels, Encoding, recipe))
            : new RenderedFrame(pixels, Encoding, recipe, Fingerprint);
    }
}

/// <summary>LCC calibration field; not a display/render image.</summary>
public sealed class FlatFieldFrame
{
    public ImageBuffer Pixels { get; }

    public FlatFieldFrame(ImageBuffer pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        Pixels = pixels;
    }
}

/// <summary>Normalized sRGB-encoded frame at the Deep-WB model boundary.</summary>
public sealed class SrgbModelFrame
{
    public ImageBuffer Pixels { get; }

    public SrgbModelFrame(ImageBuffer pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        Pixels = pixels;
    }
}
