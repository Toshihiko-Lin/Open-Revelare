using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>
/// Processing pipeline orchestration — one frame, negative → positive.
///
/// CPU only, and deliberately so. There was a D3D12/ComputeSharp backend behind an
/// <c>IGpuAccelerator</c> hook here; it was removed (2026-08) once measurement showed it had
/// no target left. Its fused kernel covered inversion + black floor + sRGB and bailed out to
/// the CPU whenever Stage 2, geometry, sprocket masking or Path A decoupling was active —
/// i.e. essentially always, in the GUI. Meanwhile the CPU path itself came down to ~20 ms for
/// a 1600 px preview, and the one genuinely heavy operation left, RAW decode, is ~38% serial
/// entropy decoding that no GPU can touch. Re-adding it would mean a stateful frame-resident
/// session, not the stateless per-call upload/download the old interface implied.
/// </summary>
public static class Pipeline
{
    /// <summary>SDR companion of the finished HDR grade. The template chooses SDR brightness;
    /// master chroma survives differing Stage-2 encodings and HDR-only print LUTs.</summary>
    public static RenderedFrame RenderSdrRendition(WorkingFrame source, FrameParams parameters,
        ColorPipelineVersion version, IColorManagementEngine colorManagement, ColorSpaceDef? baseSpace = null)
    {
        ColorSpaceDef space = baseSpace ?? ColorSpaces.Srgb;
        var plan = EffectiveFrameParameters.ResolvePlan(parameters, version);
        parameters = plan.Parameters;
        if (version is ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3
            && parameters.OutputIntent != OutputIntent.None
            && parameters.ResolvedOutputTarget.IsExtended)
            return RenderHdrWithSdrBase(source, plan, colorManagement, space, default).SdrBase;
        RenderedFrame master = Render(source, plan, colorManagement);
        if (master.Encoding.Range != NumericRange.Extended ||
            (version == ColorPipelineVersion.DiV3 && parameters.OutputIntent == OutputIntent.None)) return master;
        parameters.ApplySdrRendition(space, version);
        RenderedFrame template = Render(source, plan, colorManagement);
        return HdrGainMap.ColourMatchedSdrBase(template, master, space);
    }

    /// <summary>Managed HDR master and its matched SDR base with one physical render and geometry pass.</summary>
    public static (RenderedFrame Master, RenderedFrame SdrBase) RenderHdrWithSdrBase(
        WorkingFrame source, FrameParams parameters, IColorManagementEngine colorManagement,
        ColorSpaceDef baseSpace, CancellationToken ct = default) =>
        RenderHdrWithSdrBase(source, parameters, ColorPipelineVersion.ManagedV2, colorManagement, baseSpace, ct);

    public static (RenderedFrame Master, RenderedFrame SdrBase) RenderHdrWithSdrBase(
        WorkingFrame source, FrameParams parameters, ColorPipelineVersion version,
        IColorManagementEngine colorManagement, ColorSpaceDef baseSpace, CancellationToken ct = default)
    {
        if (version is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(version));
        ct.ThrowIfCancellationRequested();
        return RenderHdrWithSdrBase(source, EffectiveFrameParameters.ResolvePlan(parameters, version),
            colorManagement, baseSpace, ct);
    }

    internal static (RenderedFrame Master, RenderedFrame SdrBase) RenderHdrWithSdrBase(
        WorkingFrame source, ResolvedRenderPlan plan, IColorManagementEngine colorManagement,
        ColorSpaceDef baseSpace, CancellationToken ct, RenderedFrame? verifiedMaster = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(colorManagement);
        PreparedFilmFrame physical = PrepareFilm(source, plan);
        ct.ThrowIfCancellationRequested();
        RenderedFrame master = verifiedMaster ?? RenderPreparedFilm(physical, plan, colorManagement);
        ct.ThrowIfCancellationRequested();
        // The preparation is local to this call. Once the master owns its copy, finish
        // the preparation's buffer in place for the SDR template.
        plan = plan.Sdr(baseSpace);
        FinishManaged(physical.Pixels, physical.Fill, plan, colorManagement);
        var template = DescribeRenderedPixels(physical.Pixels, plan);
        ct.ThrowIfCancellationRequested();
        return (master, HdrGainMap.ColourMatchedSdrBase(template, master, baseSpace));
    }
    /// <summary>
    /// Typed render boundary for new callers. M1 deliberately delegates the pixel math to the
    /// frozen v1 implementation below; it adds truthful identity and diagnostics without changing
    /// a single sample. M2 replaces the legacy print-LUT compatibility profile with a real CMM
    /// conversion and computes a versioned fingerprint.
    /// </summary>
    public static RenderedFrame Render(WorkingFrame source, FrameParams cal)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cal);

        return RenderLegacy(source, EffectiveFrameParameters.ResolvePlan(cal, ColorPipelineVersion.LegacyV1));
    }

    private static RenderedFrame RenderLegacy(WorkingFrame source, ResolvedRenderPlan plan) =>
        DescribeRenderedPixels(ProcessFrame(source.Pixels, plan), plan);

    /// <summary>
    /// Attaches the canonical output semantics to pixels already produced by the named pipeline.
    /// Full-frame and regional renderers share this boundary so compatibility profiles, effective
    /// LUT identity, mismatch diagnostics and fingerprint availability cannot drift apart.
    /// </summary>
    internal static RenderedFrame DescribeRenderedPixels(ImageBuffer pixels, ResolvedRenderPlan plan)
    {
        var cal = plan.Parameters;
        var pipelineVersion = plan.Version;
        return pipelineVersion switch
        {
            ColorPipelineVersion.LegacyV1 => DescribeLegacyPixels(pixels, cal),
            ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3 => DescribeManagedPixels(pixels, cal, pipelineVersion),
            _ => throw new ArgumentOutOfRangeException(
                nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version."),
        };
    }

    private static RenderedFrame DescribeLegacyPixels(ImageBuffer pixels, FrameParams cal)
    {
        ColorProfileRef requested;
        ColorProfileRef actual;
        ColorReference reference;
        TransferState transfer;
        NumericRange range;
        string gamutPolicy;
        bool mismatch;
        string effectivePrintLut = string.Empty;

        if (cal.OutputIntent == OutputIntent.None)
        {
            requested = actual = BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output);
            reference = ColorReference.SceneReferred;
            transfer = TransferState.LinearInProfilePrimaries;
            range = NumericRange.Extended;
            gamutPolicy = "none (scene-linear ACEScg)";
            mismatch = false;
        }
        else
        {
            ColorSpaceDef selected = cal.ResolvedOutputSpace;
            requested = BuiltInColorProfiles.For(selected, ProfileRole.Output);
            bool hasPrintLut = PrintLuts.Resolve(cal.PrintLut) is not null;
            if (cal.DisplayReferredStage2 && hasPrintLut)
                effectivePrintLut = cal.PrintLut ?? string.Empty;
            actual = !cal.DisplayReferredStage2
                ? BuiltInColorProfiles.LegacyLinearStage2Output(selected)
                : hasPrintLut
                    ? BuiltInColorProfiles.LegacyPrintLutOutput(selected)
                    : requested;
            reference = ColorReference.DisplayReferred;
            transfer = TransferState.ProfileEncoded;
            range = NumericRange.Normalized;
            gamutPolicy = !cal.DisplayReferredStage2
                ? "legacy v1 ACEScg primaries / selected transfer; print LUT ignored"
                : hasPrintLut
                    ? "print-LUT v1 primaries-only exit"
                    : "legacy explicit gamut policy";
            mismatch = actual.Identity != requested.Identity;
        }

        var encoding = new CharacterizedPixelEncoding(
            actual,
            reference,
            transfer,
            range);
        var recipe = new OutputRecipe(
            ColorPipelineVersion.LegacyV1,
            requested,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            gamutPolicy,
            effectivePrintLut,
            mismatch)
        {
            SignalKind = cal.OutputIntent == OutputIntent.None
                ? RenderSignalKind.LegacyOrAssumedWorking : RenderSignalKind.DisplayReferred,
        };
        return new RenderedFrame(
            pixels,
            encoding,
            recipe,
            new RenderFingerprint.Unavailable(
                FingerprintUnavailableReason.LegacyPipelineHasNoVersionedRecipe));
    }

    private static RenderedFrame DescribeManagedPixels(ImageBuffer pixels, FrameParams cal, ColorPipelineVersion version)
    {
        ColorProfileRef requested;
        CharacterizedPixelEncoding encoding;
        bool di = version == ColorPipelineVersion.DiV3;
        bool native = di && !cal.IsPositiveFilm && cal.RenderWorkflow == RenderWorkflowMode.Native;
        bool darkroom = di && !cal.IsPositiveFilm && cal.RenderWorkflow == RenderWorkflowMode.Darkroom;
        RenderSignalKind signal;
        string gamutPolicy;
        string effectivePrintLut = string.Empty;

        if (cal.OutputIntent == OutputIntent.None)
        {
            signal = !di ? RenderSignalKind.LegacyOrAssumedWorking
                : cal.IsPositiveFilm ? RenderSignalKind.PositiveSceneLinear : RenderSignalKind.CineonPrintingDensityLog;
            // RenderedFrame requires a non-null working profile. For DI the recipe describes
            // the uncharacterized channels and forbids embedding this compatibility profile.
            requested = BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output);
            encoding = new CharacterizedPixelEncoding(
                requested,
                ColorReference.SceneReferred,
                TransferState.LinearInProfilePrimaries,
                NumericRange.Extended);
            gamutPolicy = signal == RenderSignalKind.CineonPrintingDensityLog
                ? CineonPolicy(native || darkroom ? ExportDeliveryIntent.CineonBase : ExportDeliveryIntent.CineonGraded)
                : "none (scene-linear ACEScg)";
        }
        else
        {
            ColorSpaceDef selected = cal.ResolvedOutputSpace;
            requested = BuiltInColorProfiles.For(selected, ProfileRole.Output);
            OutputTarget target = cal.ResolvedOutputTarget;

            // The same question the render asked, answered by the same function, so the recipe
            // can never claim a cube the render skipped or omit one it ran (D-033). A cube from a
            // file is recorded by what it CONTAINED, not where it was: a path is machine-local and
            // would put a non-portable token into a fingerprint meant to be reproducible.
            (CubeLut Lut, LutContract Contract)? applied = ColorPipeline.PrintLutFor(cal, target, version);
            if (applied is { } lutUse)
            {
                effectivePrintLut = PrintLuts.IsBuiltin(cal.PrintLut)
                    ? cal.PrintLut!.ToLowerInvariant()
                    : "sha256:" + lutUse.Lut.ContentIdentity;
            }

            signal = target.IsExtended ? RenderSignalKind.ExtendedLinearCarrier : RenderSignalKind.DisplayReferred;
            if (target.IsExtended)
            {
                // The pixels are LINEAR in the canonical carrier's primaries, so they must be
                // tagged with the carrier's profile and not with the roll's display-referred
                // output selection — an sRGB or Adobe RGB profile asserts a TRC these numbers do
                // not carry, which is exactly the "relabel without converting" failure D-003
                // exists to prevent. The encoding model already had every term for this; it is
                // how OutputIntent.None describes scene-linear ACEScg.
                //
                // An HDR LUT is the rendering (D-033); an SDR print stock is its colour with the
                // analytic family's tone (D-034). Either way the recipe says so, contract
                // included, because the contract changes the pixels.
                requested = BuiltInColorProfiles.LinearExtendedSrgb(ProfileRole.Output);
                encoding = new CharacterizedPixelEncoding(
                    requested,
                    ColorReference.SceneReferred,
                    TransferState.LinearInProfilePrimaries,
                    NumericRange.Extended);
                gamutPolicy = cal.IsPositiveFilm ? "positive RAW viewing map with a luminance toe and highlight roll-off" : applied switch
                {
                    { Contract.IsExtendedOutput: true } hdrLut =>
                        $"print-LUT {hdrLut.Contract} -> PQ decoded at {OutputTarget.ReferenceWhiteNits:0} nits = 1.0, BT.2020 -> carrier unclamped, bounded at {target.HighlightHeadroom:0.###}× diffuse white",
                    { } print when di =>
                        $"print-LUT {print.Contract} D-038 monotone luminance-driven HDR shoulder to {target.HighlightHeadroom:0.###}× diffuse white",
                    { } print =>
                        $"print-LUT {print.Contract} colour x analytic luminance ratio (D-034), shoulder to {target.HighlightHeadroom:0.###}× diffuse white",
                    _ => $"scene-referred extended, unclamped primaries, shoulder to {target.HighlightHeadroom:0.###}× diffuse white",
                };
            }
            else
            {
                gamutPolicy = applied is { Contract.IsExtendedOutput: true } ? "PQ print, derived SDR" : applied is { } sdrLut
                    ? $"print-LUT {sdrLut.Contract} native {ColorPipeline.NativeSpaceOf(sdrLut.Contract.Output).Name} -> exact output ICC (relative colorimetric, BPC off)"
                    : "managed exact built-in output profile";
                encoding = new CharacterizedPixelEncoding(
                    requested,
                    ColorReference.DisplayReferred,
                    TransferState.ProfileEncoded,
                    NumericRange.Normalized);
            }
            if (native)
            {
                gamutPolicy = target.IsExtended
                    ? $"native optical-to-digital extended, unclamped primaries, shoulder to {target.HighlightHeadroom:0.###}× diffuse white"
                    : "native optical-to-digital analytic display rendering (Cineon 95..1023, no print LUT)";
            }
            else if (darkroom)
            {
                var s = cal.DarkroomSettings;
                var u = s.EnlargerLogExposure;
                gamutPolicy = FormattableString.Invariant(
                    $"Darkroom reflective SDR, linear sRGB -> managed output (desaturate), paper={s.PaperStock}, matte={s.PaperSurfaceMatte:R}, preflash={s.PaperPreflash:R}, u=[{u[0]:R},{u[1]:R},{u[2]:R}]");
                if (DarkroomPaperCatalog.Get(s.PaperStock).IsMonochrome)
                    gamutPolicy += FormattableString.Invariant($", grade={s.PaperGrade:R}, toning={(string.IsNullOrEmpty(s.BwToning) ? "neutral" : s.BwToning)}");
            }
            else if (di && !cal.IsPositiveFilm)
            {
                gamutPolicy = "DI printing-density Cineon (95..1023), " + gamutPolicy;
                if (applied is { Lut.HasDeclaredInput: false } && !PrintLuts.IsBuiltin(cal.PrintLut))
                    gamutPolicy += "; warning: external LUT input undeclared, assuming Cineon printing density";
            }
        }

        var recipe = new OutputRecipe(
            version,
            requested,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            gamutPolicy,
            effectivePrintLut,
            pixelProfileMismatch: false)
        {
            SignalKind = signal,
            TransformIdentity = di ? RenderTransformIdentity.For(cal) : null,
            IsPositiveFilm = di && cal.IsPositiveFilm,
            DeliveryIntent = signal != RenderSignalKind.CineonPrintingDensityLog ? ExportDeliveryIntent.Finished
                : native || darkroom ? ExportDeliveryIntent.CineonBase : ExportDeliveryIntent.CineonGraded,
            OmitIccOnExport = signal == RenderSignalKind.CineonPrintingDensityLog,
        };
        return new RenderedFrame(
            pixels,
            encoding,
            recipe,
            () => RenderFingerprint.ComputeManaged(pixels, encoding, recipe));
    }

    private static string CineonPolicy(ExportDeliveryIntent intent) =>
        (intent == ExportDeliveryIntent.CineonGraded
            ? "DI Cineon printing-density log graded pre-LUT (exposure+lights then contrast around 470; "
            : "DI Cineon printing-density log ungraded base (")
        + "95..1023, 0.002 D/code, q/1023 signed float32; uncharacterized capture primaries, untagged float32 TIFF)";

    public static RenderedFrame RenderForDelivery(WorkingFrame source, FrameParams cal, ColorPipelineVersion version,
        IColorManagementEngine colorManagement, ExportDeliveryIntent deliveryIntent)
    {
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (!Enum.IsDefined(deliveryIntent)) throw new ArgumentOutOfRangeException(nameof(deliveryIntent));
        var plan = EffectiveFrameParameters.ResolvePlan(cal, version);
        var effective = plan.Parameters;
        if (deliveryIntent == ExportDeliveryIntent.Finished)
        {
            effective.OutputIntent = OutputIntent.Basic;
            return Render(source, plan, colorManagement);
        }
        if (version != ColorPipelineVersion.DiV3 || cal.IsPositiveFilm)
            throw new ArgumentException("Scientific delivery requires a DiV3 negative.");
        if (deliveryIntent == ExportDeliveryIntent.CineonGraded && effective.RenderWorkflow != RenderWorkflowMode.CinemaDi)
            throw new ArgumentException("A graded Cineon handoff requires Cinema DI.");
        if (deliveryIntent != ExportDeliveryIntent.SceneLinearDng)
        {
            effective.OutputIntent = OutputIntent.None;
            if (deliveryIntent == ExportDeliveryIntent.CineonBase)
            {
                effective.RenderWorkflow = RenderWorkflowMode.Modern;
                effective.CinemaDiSettings = new();
            }
            return Render(source, plan, colorManagement);
        }

        ArgumentNullException.ThrowIfNull(source);
        var physical = PrepareFilm(source, plan);
        ImageBuffer pixels = physical.Pixels;
        ColorPipeline.DecodeSceneLinearFromPrepared(pixels.Data);
        if (physical.Fill is { } fill)
            for (int i = 0; i < fill.Length; i++)
                if (fill[i]) pixels.Data.AsSpan(3 * i, 3).Fill(LinearDng.SceneLinearScale);
        var profile = BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(profile, ColorReference.SceneReferred,
            TransferState.LinearInProfilePrimaries, NumericRange.Extended);
        var recipe = new OutputRecipe(version, profile, RenderingIntent.RelativeColorimetric, false,
            "Unclipped scene-linear reconstruction (uncharacterized capture primaries, ACEScg working approximation)",
            string.Empty, false)
        {
            SignalKind = RenderSignalKind.ReconstructedSceneLinear,
            DeliveryIntent = deliveryIntent,
        };
        return new RenderedFrame(pixels, encoding, recipe, () => RenderFingerprint.ComputeManaged(pixels, encoding, recipe));
    }

    /// <summary>
    /// Explicit versioned render boundary. LegacyV1 delegates to the frozen overload above and
    /// never touches the supplied CMM. ManagedV2 converts a print-film look from its declared
    /// native Rec709 encoding to the exact selected profile before Stage 2, so every adjustment
    /// operates in the encoding its controls declare. No process-wide CMM is consulted or created.
    /// </summary>
    public static RenderedFrame Render(
        WorkingFrame source,
        FrameParams cal,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
    {
        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
            return Render(source, cal);
        if (pipelineVersion is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cal);
        ArgumentNullException.ThrowIfNull(colorManagement);

        return Render(source, EffectiveFrameParameters.ResolvePlan(cal, pipelineVersion), colorManagement);
    }

    private static RenderedFrame Render(WorkingFrame source, ResolvedRenderPlan plan,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (plan.Version == ColorPipelineVersion.LegacyV1) return RenderLegacy(source, plan);
        if (plan.Version is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(plan));
        ArgumentNullException.ThrowIfNull(colorManagement);
        // A handoff needs neither a layout mask nor a prepared-film snapshot.
        bool trackFill = plan.Parameters.OutputIntent != OutputIntent.None;
        var pixels = ProcessPhysical(source.Pixels, plan, trackFill, out var fill);
        FinishManaged(pixels, fill, plan, colorManagement);
        var rendered = DescribeRenderedPixels(pixels, plan);
        if (trackFill && plan.Version == ColorPipelineVersion.DiV3 && PrintStockCatalog.UsesWideBound(plan.Parameters))
            rendered.CinemaStamp = CinemaMasterStamp.Capture(source, plan, pixels);
        return rendered;
    }

    /// <summary>Prepare the physical and geometric stage. No output look or creative controls
    /// are baked in. The caller must invalidate after any change to those upstream inputs.</summary>
    public static PreparedFilmFrame PrepareFilm(WorkingFrame source, FrameParams cal) =>
        PrepareFilm(source, cal, ColorPipelineVersion.ManagedV2);

    public static PreparedFilmFrame PrepareFilm(WorkingFrame source, FrameParams cal, ColorPipelineVersion version)
    {
        if (!Enum.IsDefined(version)) throw new ArgumentOutOfRangeException(nameof(version));
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cal);
        return PrepareFilm(source, EffectiveFrameParameters.ResolvePlan(cal, version));
    }

    internal static PreparedFilmFrame PrepareFilm(WorkingFrame source, ResolvedRenderPlan plan)
    {
        var pixels = ProcessPhysical(source.Pixels, plan, trackFill: true, out var fill);
        return new(pixels, fill, plan.Version);
    }

    /// <summary>Finish a fixed preparation with output/creative parameters only. Upstream fields
    /// on <paramref name="cal"/> do not re-prepare the film; their compatibility is the caller's
    /// responsibility. The preparation is never mutated or exposed through returned pixels.</summary>
    public static RenderedFrame RenderPreparedFilm(PreparedFilmFrame prepared, FrameParams cal,
        ColorPipelineVersion version, IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(cal);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (!Enum.IsDefined(version)) throw new ArgumentOutOfRangeException(nameof(version));
        // LegacyV1 and ManagedV2 share the same frozen physical calibration.
        if (FrameParams.OutputRangeFor(prepared.PipelineVersion) != FrameParams.OutputRangeFor(version))
            throw new ArgumentException("Prepared film uses a different density range.", nameof(prepared));
        return RenderPreparedFilm(prepared, EffectiveFrameParameters.ResolvePlan(cal, version), colorManagement);
    }

    internal static RenderedFrame RenderPreparedFilm(PreparedFilmFrame prepared, ResolvedRenderPlan plan,
        IColorManagementEngine colorManagement)
    {
        var cal = plan.Parameters;
        ImageBuffer original = prepared.Pixels;
        if (plan.Version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm && cal.OutputIntent != OutputIntent.None
            && GpuAcceleration.Mode != GpuAccelerationMode.Off
            && cal.RenderWorkflow is RenderWorkflowMode.Modern or RenderWorkflowMode.Darkroom)
        {
            var target = cal.ResolvedOutputTarget;
            float[] Cpu()
            {
                var reference = (float[])original.Data.Clone();
                ColorPipeline.ApplyManagedOutput(reference, plan, target, colorManagement);
                return reference;
            }
            bool finished = cal.RenderWorkflow == RenderWorkflowMode.Modern
                ? GpuAcceleration.TryRenderPreparedModern(prepared, cal, target, Cpu, out var data)
                : GpuAcceleration.TryRenderPreparedDarkroomColor(prepared, cal, target, Cpu, out data);
            if (finished)
            {
                var rendered = new ImageBuffer(original.Width, original.Height, data).InheritSourceFrom(original);
                FinishAfterTarget(rendered, prepared.Fill, plan, target);
                return DescribeRenderedPixels(rendered, plan);
            }
        }
        var pixels = new ImageBuffer(original.Width, original.Height, (float[])original.Data.Clone())
            .InheritSourceFrom(original);
        if (plan.Version != ColorPipelineVersion.LegacyV1)
            FinishManaged(pixels, prepared.Fill, plan, colorManagement);
        else if (cal.OutputIntent != OutputIntent.None)
        {
            ApplyLegacyOutput(pixels, prepared.Fill, cal);
        }
        return DescribeRenderedPixels(pixels, plan);
    }

    internal static void FinishManaged(ImageBuffer pixels, bool[]? fill, ResolvedRenderPlan plan,
        IColorManagementEngine colorManagement)
    {
        var cal = plan.Parameters;
        var version = plan.Version;
        if (cal.OutputIntent == OutputIntent.None)
        {
            if (version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm)
                LogEncoding.ToCineonDi(pixels.Data, cal);
            return;
        }
        OutputTarget target = cal.ResolvedOutputTarget;
        ColorPipeline.ApplyManagedOutput(pixels.Data, plan, target, colorManagement);
        FinishAfterTarget(pixels, fill, plan, target);
    }

    private static void FinishAfterTarget(ImageBuffer pixels, bool[]? fill, ResolvedRenderPlan plan, OutputTarget target)
    {
        var cal = plan.Parameters;
        var version = plan.Version;

        if (target.IsExtended)
        {
            // The shoulder itself ran inside step 4, exactly where the SDR rendering runs
            // its own — they are one family of curves and differ only in where they aim
            // (D-021). Stage 2 then runs against the roll's own range (D-032), and what is
            // left is the same guard the display-referred path ends with: exposure is
            // multiplicative and levels/contrast/curves are open-ended above, so they can push
            // a rendered value back past the ceiling the shoulder established.
            Stage2.ApplyManagedToExtendedTarget(pixels.Data, cal, target.HighlightHeadroom, version);
            if (version == ColorPipelineVersion.DiV3 && PrintStockCatalog.UsesWideBound(cal))
                HighlightRolloff.BoundBt2020(pixels.Data, target.HighlightHeadroom);
            else HighlightRolloff.BoundAbove(pixels.Data, target.HighlightHeadroom);

        }
        else
        {
            Stage2.ApplyManagedAfterTargetEncoding(pixels.Data, cal, target.Space, version);
        }
        // Geometry and negative-mask fill are layout white; slides never create a brightness mask.
        if (fill is not null) Sprocket.ApplyMask(pixels.Data, fill);
    }

    /// <summary>
    /// Which chroma matrix the inversion should use.
    ///
    /// Path A wins when present: its matrix is solved for that roll's own narrow-band light
    /// source, so it describes a real measurement of THIS setup, where the C-41 matrix describes
    /// the process in general. They occupy the same slot in the inversion and must not stack.
    /// </summary>
    public static double[,]? ResolveChromaMatrix(FrameParams cal) =>
        cal.DecoupleChromaMatrix ?? (cal.UseC41Crosstalk ? C41Crosstalk.Direction : null);

    /// <summary>Run Stage 1 and optionally the Basic rendering. None returns the physical
    /// buffer. Use the typed Render boundary for a graded DiV3 Cineon handoff.</summary>
    public static ImageBuffer ProcessFrame(ImageBuffer img, FrameParams cal,
        ColorPipelineVersion pipelineVersion = ColorPipelineVersion.ManagedV2)
    {
        if (!Enum.IsDefined(pipelineVersion)) throw new ArgumentOutOfRangeException(nameof(pipelineVersion));
        return ProcessFrame(img, EffectiveFrameParameters.ResolvePlan(cal, pipelineVersion));
    }

    internal static ImageBuffer ProcessFrame(ImageBuffer img, ResolvedRenderPlan plan)
    {
        var cal = plan.Parameters;
        var result = ProcessPhysical(img, plan, cal.OutputIntent == OutputIntent.Basic, out var fill);
        if (cal.OutputIntent == OutputIntent.None) return result;
        if (plan.Version == ColorPipelineVersion.DiV3)
        {
            if (cal.Monochrome && cal.IsPositiveFilm)
            {
                Monochrome.CollapseEndpoints(cal);
                Monochrome.CollapseColourControls(cal);
            }
            using var engine = new LittleCmsEngine();
            FinishManaged(result, fill, plan, engine);
        }
        else ApplyLegacyOutput(result, fill, cal);
        return result;
    }

    internal static void ApplyLegacyOutput(ImageBuffer pixels, bool[]? fill, FrameParams cal)
    {
        if (cal.Monochrome)
        {
            if (cal.IsPositiveFilm) Monochrome.CollapseEndpoints(cal);
            Monochrome.CollapseColourControls(cal);
        }
        Stage2.ApplyChain(pixels.Data, cal, cal.ResolvedOutputSpace, encodeExit: true);
        if (fill is not null) Sprocket.ApplyMask(pixels.Data, fill);
    }

    // Preparation stops after geometry, without changing the plan's output intent.
    private static ImageBuffer ProcessPhysical(ImageBuffer img, ResolvedRenderPlan plan, bool trackFill,
        out bool[]? fill)
    {
        var cal = plan.Parameters;
        var pipelineVersion = plan.Version;
        fill = null;

        // ── Pre-inversion linear-domain corrections (distortion → vignette) ───────
        // Order mirrors pipeline.py: (lensfun) → distortion → (lcc) → vignette → (decouple).
        //
        // THE CALLER'S BUFFER IS NEVER WRITTEN. Every op here except distortion is in-place and
        // so needs a private copy; distortion is not, and that distinction is what decides
        // whether a copy is made at all.
        //
        // It used to clone unconditionally, up front, before asking which ops were active. When
        // distortion was one of them the clone was pure waste: ApplyDistortion resamples OUT OF
        // PLACE — it has to, since a distortion reads source pixels a corrected pixel has already
        // overwritten — so it allocates its own output and the freshly cloned input is read once
        // and dropped. On a 24 MP frame that is a 288 MB allocation plus a full memcpy, thrown
        // away microseconds later, and the export path pays it per frame.
        //
        // So: run distortion FIRST, off the caller's buffer, and let its output be the working
        // copy the in-place ops then need. Clone only when distortion is inactive and an
        // in-place op still has to write somewhere private.
        ImageBuffer src = img;
        if (cal.DustEnabled && cal.AutomaticDustMask is { } automatic)
        {
            src = new ImageBuffer(img.Width, img.Height, (float[])img.Data.Clone()).InheritSourceFrom(img);
            automatic.Repair(src, src.Width, src.Height);
        }

        bool embedded = cal.EmbeddedLens is { IsUsable: true };
        bool lensfun = !embedded && LensfunCorrections.IsActive(cal);
        if (embedded) src = EmbeddedLensCorrections.Apply(src, cal);
        else if (lensfun) src = LensfunCorrections.Apply(src, cal);
        if (cal.DistortionK1 != 0.0)
            src = LensCorrections.ApplyDistortion(src, cal.DistortionK1);

        // Every remaining pre-inversion op writes src.Data IN PLACE, so all of them have to be
        // counted here — including the input-primaries transform further below, which is applied
        // to the same buffer. It is null on every roll today (nothing sets it) but a project file
        // can carry one, and leaving it out of this set would let it write through to the
        // caller's buffer on the one configuration that reaches it.
        double[,]? inputMatrix = InputTransform.ToWorking(cal.InputPrimaries, cal.InputWhitePoint);
        bool inPlaceOps = cal.LccFlatField != null || cal.VignetteAmount != 0.0
                          || (cal.DustEnabled && cal.DustSpots.Count > 0)
                          || cal.DecoupleMatrix != null || inputMatrix != null || cal.Monochrome || cal.IsPositiveFilm
                          || (cal.IsPositiveFilm && cal.PositiveCameraToWorking is not null);
        if (inPlaceOps && ReferenceEquals(src, img))
            src = new ImageBuffer(img.Width, img.Height, (float[])img.Data.Clone())
                      .InheritSourceFrom(img);

        if (inPlaceOps)
        {
            if (cal.LccFlatField != null && !lensfun && !embedded)
                Lcc.Apply(src.Data, src.Width, src.Height, cal.LccFlatField);
            if (cal.VignetteAmount != 0.0)
                LensCorrections.ApplyVignette(src.Data, src.Width, src.Height,
                                              cal.VignetteAmount, cal.VignetteFalloff);
            if (cal.DustEnabled && cal.DustSpots.Count > 0)
                DustRemoval.Apply(src, cal.DustSpots);
        }

        // Sprocket/light-board mask — detected on the raw negative BEFORE decouple
        // (the neutral over-bright board would otherwise skew the chroma statistic).
        bool[]? sprocketMask = null;
        if (!cal.IsPositiveFilm && cal.SprocketEnabled && cal.SprocketThreshold is double thr)
            sprocketMask = Sprocket.MakeMask(src.Data, src.PixelCount, (float)thr);

        // ── Input colour space: declared primaries → WORKING (ACEScg), on the NEGATIVE ──
        // Before the inversion, because that is where t_base and the rest of Stage 1 are
        // calibrated; and before decouple, because decouple's matrix is solved in this space.
        //
        // Skipped entirely when InputPrimaries is null, which is every roll today — nothing
        // sets it. A profiled scanner TIFF is already carried into the working space by
        // IccRead.ReadMatrix at load; RAW and unprofiled TIFF are not, and are treated as
        // working-space data without being converted. That gap does not affect the density
        // inversion (which is self-referential through t_base) but it does affect step 4.
        if (cal.IsPositiveFilm) PositiveFilmCalibration.Apply(src.Data, cal, collapseWhite: cal.Monochrome);

        if (inputMatrix != null)
            InputTransform.Apply(src.Data, inputMatrix);

        // ── Path A: RGB-light decoupling (linear domain, after vignette) ──────────
        // Only applies to C-41 negative rolls; positive film (E-6) does not use C-41 dye decoupling.
        if (cal.DecoupleMatrix != null && !cal.IsPositiveFilm)
            Decouple.Apply(src.Data, cal.DecoupleMatrix, cal.DecoupleMode);

        // ── Stage 1: density inversion (chroma_amp / chroma_matrix from decouple) ─
        //
        // NO BLACK-POINT NORMALISATION. Stage 1 used to end by mapping the sampled film base to
        // linear zero — (v - floor)/(1 - floor) — so that the base came out pure black. That was
        // Stage 1 deciding, on the display rendering's behalf, that a calibrated film base is
        // black. In the Cineon workflow it is not: the base lands on code 95, which reads as a
        // GREY, and it only becomes black when a display transform takes it there. Normalising
        // here forced the two exits to disagree — pass-through rendered the base at 0 while a
        // print-film cube rendered code 95 as its own toe — and the only lever a user had to
        // reconcile them was D_min, which is calibration, not rendering.
        //
        // So Stage 1 now stops at 10^D_adj and both exits go through the same Cineon encoding.
        // ── Black and white: one silver image, folded out of three samples ───────
        // After every linear-domain correction (they are per-channel operations on what the sensor
        // saw) and before the density conversion (which is where three channels would start being
        // read as three dye layers). See Monochrome.
        if (cal.Monochrome) Monochrome.FoldInPlace(src.Data);

        double[]? chromaAmp = cal.IsPositiveFilm ? null : cal.DecoupleChromaAmp;
        double[,]? chromaMatrix = cal.IsPositiveFilm ? null : ResolveChromaMatrix(cal);
        // Pre-inversion corrections already own this buffer when they copied or resampled
        // the source. Density inversion reads and writes only the current RGB triplet.
        ImageBuffer result = cal.IsPositiveFilm ? src
            : ReferenceEquals(src, img) ? Inversion.Invert(src, cal, chromaAmp, chromaMatrix, version: pipelineVersion)
            : Inversion.InvertInPlace(src, cal, chromaAmp, chromaMatrix, pipelineVersion);

        // Apply sprocket mask after inversion + black floor: fill masked pixels white.
        if (sprocketMask != null)
            Sprocket.ApplyMask(result.Data, sprocketMask);

        // ── Geometry (export path): orientation → straighten → crop ───────────
        if (cal.QuarterTurns != 0 || cal.FlipH || cal.FlipV)
            result = Geometry.ApplyOrientation(result, cal.QuarterTurns, cal.FlipH, cal.FlipV);
        if (cal.Rotation != 0.0)
            result = Geometry.ApplyRotation(result, cal.Rotation);
        if (cal.CropRect != null)
            result = Geometry.ApplyCrop(result, cal.CropRect.Value);

        if (trackFill && (sprocketMask != null || cal.Rotation != 0.0))
            fill = MapFillThroughGeometry(sprocketMask, src.Width, src.Height, cal);

        return result;
    }

    /// <summary>
    /// The fill mask in OUTPUT coordinates. The mask is known on the source grid; the picture
    /// then goes through the geometry ops, so the mask goes through the very same ops — as a
    /// 1.0/0.0 image, with the rotation's own fill so its corners are counted — rather than
    /// through a second, hand-kept copy of their arithmetic. Any non-zero share of fill after the
    /// rotation's bilinear marks the pixel; see the tracking overload of <c>ProcessFrame</c>.
    /// </summary>
    private static bool[] MapFillThroughGeometry(bool[]? sprocketMask, int width, int height, FrameParams cal)
    {
        var mask = new ImageBuffer(width, height);
        if (sprocketMask != null)
            Sprocket.ApplyMask(mask.Data, sprocketMask);

        if (cal.QuarterTurns != 0 || cal.FlipH || cal.FlipV)
            mask = Geometry.ApplyOrientation(mask, cal.QuarterTurns, cal.FlipH, cal.FlipV);
        if (cal.Rotation != 0.0)
            mask = Geometry.ApplyRotation(mask, cal.Rotation, fill: 1.0f);
        if (cal.CropRect != null)
            mask = Geometry.ApplyCrop(mask, cal.CropRect.Value);

        var fill = new bool[mask.PixelCount];
        float[] data = mask.Data;
        ParallelSweep.Over(fill.Length, (from, to) =>
        {
            for (int p = from; p < to; p++)
                fill[p] = data[p * 3] > 0.0f;
        });
        return fill;
    }
}
