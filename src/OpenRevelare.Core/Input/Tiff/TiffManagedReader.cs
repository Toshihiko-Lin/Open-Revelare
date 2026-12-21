using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;

using RegionRequest = OpenRevelare.Core.TiffIO.RegionRequest;
using RowStage = OpenRevelare.Core.TiffRegionDecoder.RowStage;
using RowStageFactory = OpenRevelare.Core.TiffRegionDecoder.RowStageFactory;
using SampleWindow = OpenRevelare.Core.TiffRegionDecoder.SampleWindow;

namespace OpenRevelare.Core;

internal static class TiffManagedReader
{
    /// <summary>Explicit scanner input transform. Embedded ICC is rejected to prevent a second conversion.</summary>
    internal static WorkingFrame LoadWithScannerInputProfile(string path, ColorProfileRef profile,
        IColorManagementEngine colorManagement)
    {
        using (var tif = TiffRuntime.OpenInput(path) ?? throw new IOException("Could not open scanner TIFF."))
            if (tif.GetField(TiffTag.ICCPROFILE) is not null)
                throw new InvalidOperationException("Scanner input already contains an ICC profile. Use the recorded upstream workflow instead of applying another input ICC.");
        return DecodeManagedWithProfile(path, FrameSourceIds.ForPath(path), profile,
            ColorReference.SceneReferred, "explicit scanner input ICC -> LittleCMS -> linear ACEScg",
            colorManagement, null, TransformPrecision.Exact)[0];
    }

    internal static WorkingFrame[] LoadManagedWorkingFrame(
        string path,
        TiffInputAssumption inputAssumption,
        IColorManagementEngine colorManagement,
        RegionRequest[]? region,
        TransformPrecision precision)
    {
        string stableId = FrameSourceIds.ForPath(path);

        byte[]? embedded = null;
        string? fallbackDiagnostic = null;
        try
        {
            using (Tiff profileTif = TiffRuntime.OpenInput(path)
                ?? throw new IOException($"could not open TIFF: {path}"))
            {
                _ = TiffRuntime.TryReadIccPayloadStrict(profileTif, path, out embedded);
            }
        }
        catch (ColorManagementException ex)
            when (TiffInputAssumptionPolicy.AdmitsFallback(inputAssumption))
        {
            fallbackDiagnostic = OneLine(ex.Message);
        }

        if (embedded is not null)
        {
            try
            {
                var embeddedProfile = ColorProfileRef.Create(
                    embedded,
                    $"Embedded TIFF profile ({Path.GetFileName(path)})",
                    ProfileRole.Input,
                    new ProfileSource.Embedded(stableId, "TIFF"));
                return DecodeManagedWithProfile(
                    path,
                    stableId,
                    embeddedProfile,
                    ColorReference.SceneReferred,
                    "managed v2 exact embedded ICC -> LittleCMS -> linear ACEScg",
                    colorManagement,
                    region,
                    precision);
            }
            catch (Exception ex)
                // A transform-creation failure is deliberately NOT caught here: the embedded
                // profile was valid, so falling back would hide an engine fault behind a silent
                // change of colour space.
                when (ex is not OperationCanceledException and not OutOfMemoryException
                    and not ColorTransformCreationException
                    && TiffInputAssumptionPolicy.AdmitsFallback(inputAssumption))
            {
                fallbackDiagnostic = OneLine(ex.Message);
            }
        }

        // Flextight metadata is a scanner declaration, not a bit-depth guess. Keep honouring it
        // before consulting the selected fallback; its primaries remain explicitly unknown.
        // The declaration does not, however, waive managed-v2 admission: an untagged scanner
        // file still needs either a deliberate fallback choice or the frozen legacy policy.
        bool fallbackAdmitted = TiffInputAssumptionPolicy.AdmitsFallback(inputAssumption)
            || inputAssumption == TiffInputAssumption.LegacyByBitDepthCompatibility;
        if (fallbackAdmitted
            && fallbackDiagnostic is null
            && FlextightMeta.Read(path).HasEncodingGamma)
            return LoadManagedCompatibility(
                path,
                "managed v2 scanner-vendor gamma declaration; primaries uncharacterized",
                region);

        return inputAssumption switch
        {
            TiffInputAssumption.Linear => DecodeManagedLinearAssumption(
                path, stableId, ExplicitPrefix("linear", fallbackDiagnostic), region),
            TiffInputAssumption.Srgb => DecodeManagedSrgbAssumption(
                path, stableId, ExplicitPrefix("sRGB", fallbackDiagnostic), colorManagement, region, precision),
            TiffInputAssumption.LegacyByBitDepthCompatibility when fallbackDiagnostic is null =>
                LoadManagedCompatibility(
                    path,
                    "managed v2 versioned legacy-by-bit-depth compatibility",
                    region),
            TiffInputAssumption.Unspecified => DecodeManagedDetected(
                path, stableId, fallbackDiagnostic, colorManagement, region, precision),
            TiffInputAssumption.LegacyByBitDepthCompatibility =>
                throw MissingTiffInputAssumption(path, fallbackDiagnostic),
            _ => throw new ArgumentOutOfRangeException(nameof(inputAssumption), inputAssumption, null),
        };
    }

    /// <summary>
    /// Resolves an untagged file from what it actually carries. A file that characterized itself
    /// through TIFF 6.0 or Exif tags gets an exact profile built from those tags — a better answer
    /// than the two-way Linear/sRGB question could ever produce. Everything else lands on one of
    /// the two assumption routes below, carrying the detector's reason into the decode recipe so
    /// the choice stays auditable.
    /// </summary>
    private static WorkingFrame[] DecodeManagedDetected(
        string path,
        string stableId,
        string? fallbackDiagnostic,
        IColorManagementEngine colorManagement,
        RegionRequest[]? region,
        TransformPrecision precision)
    {
        // This route is reached only after no embedded profile existed or one failed admission.
        // Do not rediscover the failed profile and report it as conclusive evidence.
        TiffInputDetection detection = TiffInputDetector.DetectWithoutEmbeddedIcc(path);
        string prefix = fallbackDiagnostic is null
            ? "managed v2 detected input"
            : $"managed v2 embedded ICC unavailable ({fallbackDiagnostic}); detected input";
        string reason = $"{detection.Evidence}: {detection.Diagnostic}";

        if (detection.CharacterizedSpace is ColorSpaceDef characterized)
        {
            var profile = ColorProfileRef.Create(
                IccProfiles.Build(characterized),
                $"Detected TIFF input ({characterized.Name})",
                ProfileRole.Input,
                new ProfileSource.Generated(
                    "OpenRevelare.TiffInputDetector", detection.Evidence.ToString()));
            return DecodeManagedWithProfile(
                path,
                stableId,
                profile,
                characterized.Transfer == TransferFunction.Linear
                    ? ColorReference.SceneReferred
                    : ColorReference.DisplayReferred,
                $"{prefix} [{reason}] -> exact profile from file tags -> LittleCMS -> linear ACEScg",
                colorManagement,
                region,
                precision);
        }

        // Normally unreachable — LoadManagedWorkingFrame honours the vendor declaration before
        // it gets here — but the detector now reports it, so route it the same way rather than
        // let the two-way fallback below apply an sRGB curve the file never declared.
        if (detection.Evidence == TiffInputEvidence.VendorGammaDeclaration)
            return LoadManagedCompatibility(
                path,
                $"{prefix} [{reason}] -> scanner-vendor gamma declaration; primaries uncharacterized",
                region);

        return detection.Assumption == TiffInputAssumption.Linear
            ? DecodeManagedLinearAssumption(path, stableId, $"{prefix} [{reason}]", region)
            : DecodeManagedSrgbAssumption(path, stableId, $"{prefix} [{reason}]", colorManagement, region, precision);
    }

    /// <summary>Recipe wording for a user-selected roll override.</summary>
    private static string ExplicitPrefix(string kind, string? fallbackDiagnostic) =>
        fallbackDiagnostic is null
            ? $"managed v2 explicit roll fallback {kind}"
            : $"managed v2 embedded ICC unavailable ({fallbackDiagnostic}); " +
              $"explicit roll fallback {kind}";

    private static WorkingFrame[] DecodeManagedSrgbAssumption(
        string path,
        string stableId,
        string prefix,
        IColorManagementEngine colorManagement,
        RegionRequest[]? region,
        TransformPrecision precision)
    {
        return DecodeManagedWithProfile(
            path,
            stableId,
            BuiltInColorProfiles.Srgb(ProfileRole.Input),
            ColorReference.DisplayReferred,
            $"{prefix} -> exact built-in sRGB -> LittleCMS -> linear ACEScg",
            colorManagement,
            region,
            precision);
    }

    private static WorkingFrame[] DecodeManagedLinearAssumption(
        string path,
        string stableId,
        string prefix,
        RegionRequest[]? region)
    {
        using Tiff tif = TiffRuntime.OpenInput(path)
            ?? throw new IOException($"could not open TIFF for managed linear admission: {path}");
        (SampleWindow[] windows, int bitsPerSample, float[][] encoded, float codeStep, NumericRange range) =
            ReadTiffSamples(tif, path, region, stage: null);
        ImageBuffer[] pixels = TiffRegionDecoder.Buffers(windows, encoded, codeStep);
        CaptureKind captureKind = bitsPerSample switch
        {
            8 => CaptureKind.TiffUntagged8Bit,
            16 => CaptureKind.TiffUntagged16Bit,
            _ => CaptureKind.Other,
        };
        var original = new UncharacterizedPixelEncoding(
            captureKind,
            stableId,
            CompatibilityPolicy.None,
            TransferState.LinearInProfilePrimaries,
            range);
        var source = new SourceDescriptor(
            stableId,
            Path.GetFileName(path),
            original,
            $"{prefix}; primaries uncharacterized; numeric working-space passthrough");
        return TiffReader.Frames(pixels, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.ExplicitUncharacterizedPassthrough, source);
    }

    private static WorkingFrame[] LoadManagedCompatibility(string path, string prefix, RegionRequest[]? region)
    {
        WorkingFrame[] legacy = TiffReader.LoadWorkingFrame(path, inputIsSrgb: false, region);
        var source = new SourceDescriptor(
            legacy[0].Source.StableSourceId,
            legacy[0].Source.DisplayName,
            legacy[0].Source.OriginalEncoding,
            $"{prefix} -> {legacy[0].Source.DecodeRecipe}");
        var frames = new WorkingFrame[legacy.Length];
        for (int k = 0; k < legacy.Length; k++)
        {
            frames[k] = new WorkingFrame(
                legacy[k].Pixels,
                legacy[k].Space,
                WorkingAdmission.LegacyUncharacterizedPassthrough,
                source);
        }
        return frames;
    }

    private static ColorManagementException MissingTiffInputAssumption(
        string path,
        string? fallbackDiagnostic)
    {
        string reason = fallbackDiagnostic is null
            ? "has no embedded ICC profile"
            : $"has no usable embedded ICC profile ({fallbackDiagnostic})";
        return new ColorManagementException(
            $"Managed TIFF input '{Path.GetFileName(path)}' {reason}. " +
            "Select an explicit roll-level Linear or sRGB input assumption; " +
            "bit depth is not a ManagedV2 colour policy.");
    }

    private static string OneLine(string text) =>
        string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));

    private static WorkingFrame[] DecodeManagedWithProfile(
        string path,
        string stableId,
        ColorProfileRef sourceProfile,
        ColorReference sourceReference,
        string decodeRecipe,
        IColorManagementEngine colorManagement,
        RegionRequest[]? region,
        TransformPrecision precision)
    {
        ColorProfileRef workingProfile = BuiltInColorProfiles.LinearAcesCg(ProfileRole.Working);
        // The recipe says which precision made these pixels: a preview-precision frame must never
        // be mistaken for the exact decode in diagnostics or by a caller that writes files.
        if (precision == TransformPrecision.Preview)
            decodeRecipe += " [preview precision: 16-bit optimised transform]";

        TiffColorTransform.EnsureValidInputProfile(colorManagement, sourceProfile, path, "source");
        TiffColorTransform.EnsureValidInputProfile(colorManagement, workingProfile, path, "working destination");

        var request = new ColorTransformRequest(
            sourceProfile,
            workingProfile,
            TransformPurpose.InputToWorking,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            adaptationState: 1.0,
            precision: precision);

        // Lease creation constructs the complete native transform. It happens before any
        // scanline is decoded, so failure cannot leave a half-transformed frame to fall back
        // into the legacy path.
        IColorTransformLease LeaseTransform()
        {
            try
            {
                return colorManagement.Lease(request);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                throw new ColorTransformCreationException(
                    $"Managed TIFF input could not create the complete ICC transform for " +
                    $"'{Path.GetFileName(path)}' ({sourceProfile.Identity} -> {workingProfile.Identity}).",
                    ex);
            }
        }

        using Tiff tif = TiffRuntime.OpenInput(path)
            ?? throw new IOException($"could not reopen TIFF for managed decode: {path}");
        float codeStep = TiffRuntime.ProbeCodeStep(tif);

        using IColorTransformLease transform = LeaseTransform();

        // Four private probe pixels estimate the source lattice after the full colour
        // conversion: black plus one code in each source primary. Same lease, same native
        // transform, their own Apply call — a per-pixel conversion gives the same answer for a
        // pixel whether it is batched with the image or on its own. Because a 3-D colour
        // conversion has no exact scalar lattice, SourceQuantisationStep records the
        // conservative largest first-code component in working-space units.
        double quantisationStep = TiffColorTransform.MeasureSourceStep(transform, codeStep, path);

        // Converted row by row as the reader produces it, in place, before any box average —
        // the average has to be taken in the working space, the same order as converting the
        // whole frame and then cropping and boxing it, so the pixels agree bit for bit. The
        // reader may cut the rows into bands on several threads; a LittleCMS lease is
        // thread-affine, so a band on THIS thread uses the lease above and a band on any other
        // leases the same transform for itself and releases it with its rows. Nothing partial is
        // ever admitted: a failure anywhere throws and the frame is not produced.
        int ownerThread = Environment.CurrentManagedThreadId;
        SampleWindow[] windows;
        float[][] encoded;
        NumericRange sourceRange;
        try
        {
            (windows, _, encoded, _, sourceRange) = ReadTiffSamples(
                tif,
                path,
                region,
                () =>
                {
                    if (Environment.CurrentManagedThreadId == ownerThread)
                        return new RowStage((rgb, count) => transform.Apply(rgb, rgb, count), null);
                    IColorTransformLease lease = LeaseTransform();
                    return new RowStage((rgb, count) => lease.Apply(rgb, rgb, count), lease);
                });
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException
                                   and not IOException and not NotSupportedException
                                   and not ArgumentException and not ColorTransformCreationException)
        {
            // The reader's own failures (file, layout, an empty window) pass through as they
            // always did; anything the transform raised is reported as the transform's.
            throw new ColorManagementException(
                $"Managed TIFF input failed while applying the atomic ICC transform for " +
                $"'{Path.GetFileName(path)}'; no legacy or partial result was admitted.",
                ex);
        }

        ImageBuffer[] pixels = TiffRegionDecoder.Buffers(windows, encoded, quantisationStep);
        var original = new CharacterizedPixelEncoding(
            sourceProfile,
            sourceReference,
            TransferState.ProfileEncoded,
            sourceRange);
        var source = new SourceDescriptor(
            stableId,
            Path.GetFileName(path),
            original,
            decodeRecipe);
        return TiffReader.Frames(pixels, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.ConvertedFromCharacterized, source);
    }

    /// <summary>
    /// The managed decode's sample reader: the whole frame, or the window <paramref name="region"/>
    /// resolves to, through <see cref="TiffRegionDecoder.ReadWindows"/>. <see cref="TiffRegionDecoder.RowTransform"/> runs on each
    /// window row before it is stored or averaged — the hook a per-row colour transform needs;
    /// <paramref name="stage"/> makes one per reading thread. One sample array per window, sized
    /// by that window.
    /// </summary>
    private static (SampleWindow[] Windows, int BitsPerSample, float[][] Encoded, float CodeStep, NumericRange Range)
        ReadTiffSamples(Tiff tif, string path, RegionRequest[]? region, RowStageFactory? stage)
    {
        int w = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int h = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int bps = tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt();
        int spp = tif.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToInt();

        var planarField = tif.GetField(TiffTag.PLANARCONFIG);
        var planar = planarField != null ? (PlanarConfig)planarField[0].ToInt() : PlanarConfig.CONTIG;
        if (planar != PlanarConfig.CONTIG)
            throw new NotSupportedException("only chunky (CONTIG) TIFF is supported in managed input");
        bool isFloat = TiffRuntime.ValidateSampleStorage(tif, bps);
        if (spp < 1)
            throw new NotSupportedException($"unexpected SamplesPerPixel {spp}");

        float codeStep = isFloat ? TiffRuntime.CaptureSourceStep(tif) : bps == 16 ? 1.0f / 65535.0f : 1.0f / 255.0f;
        float sampleScale = isFloat ? 1.0f : codeStep;
        SampleWindow[] windows = SampleWindow.Resolve(w, h, region);
        float[][] encoded = TiffRegionDecoder.ReadWindows(tif, path, spp, bps, sampleScale, windows, stage);
        return (windows, bps, encoded, codeStep,
            isFloat ? NumericRange.Extended : NumericRange.Normalized);
    }
}
