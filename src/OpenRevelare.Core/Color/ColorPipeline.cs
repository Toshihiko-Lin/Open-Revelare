using System.Numerics;
using System.Runtime.Intrinsics;
﻿using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>
/// Colour rendering after Stage 1. The calibrated negative carries exponential
/// printing density. In DiV3 all print LUTs receive graded Cineon codes directly.
/// The analytic exit converts linear light after decoding. A cube defines its
/// own native output, converted by the CMM for SDR or decoded from PQ for HDR.
/// V1/V2 retain the historical clipped Rec.709 input path for print LUTs.
/// </summary>
public static class ColorPipeline
{
    /// <summary>
    /// The SCENE-REFERRED working space: steps 1–3 of the Cineon workflow (linear decode, the
    /// log domain, inversion and three-channel alignment) all happen here.
    ///
    /// ACEScg, because its gamut encloses every space we render into. That is the whole point of
    /// putting it upstream: a saturated film dye that falls outside sRGB survives the inversion
    /// intact instead of being clipped before the output transform ever gets to place it. The
    /// density domain has no primaries of its own — −log10 rescales each channel independently —
    /// so whatever enters the log domain is what leaves it, and entering it wide is what keeps
    /// the colour available.
    ///
    /// This is DiVERE's arrangement, and it is why ACEScg belongs HERE rather than at Stage 2:
    /// it is scene-linear, and Stage 2's operations are display-referred by definition.
    /// </summary>
    public static ColorSpaceDef Working => ColorSpaces.AcesCg;

    /// <summary>
    /// The default step-4 target when a roll does not name one — the display space the positive is
    /// converted into, and therefore the space Stage 2 adjusts in and the space the file is
    /// written in.
    ///
    /// sRGB, because it is what an unmanaged viewer assumes and therefore the safe thing to hand
    /// someone. The Cineon workflow's step 4 names Rec709, and that space stays registered for
    /// projects that select it, but the two share primaries exactly — they differ only in transfer
    /// function (Rec709's pure 2.4 against sRGB's piecewise curve, visible only in the shadows) —
    /// so defaulting to Rec709 bought a subtly different picture for no gamut benefit.
    /// </summary>
    public static ColorSpaceDef DefaultOutput => ColorSpaces.Srgb;

    /// <summary>
    /// Step 4: convert a finished scene-linear positive from <see cref="Working"/> into
    /// <paramref name="output"/> and apply that space's encoding curve — "colour space AND gamma
    /// together", which is what restores brightness and contrast.
    ///
    /// After this the data is display-encoded in <paramref name="output"/>, which is exactly the
    /// precondition Stage 2 needs.
    /// </summary>
    public static void ToOutputSpace(float[] data, ColorSpaceDef output,
                                     GamutMapping mapping = GamutMapping.Desaturate,
                                     bool positiveFilm = false)
    {
        LogEncoding.ToCineon(data);
        CineonToDisplay(data, shoulderAsymptote: 1.0f, positiveFilm, frozen: true);
        OutputRender.Convert(data, Working, output, mapping);
        OutputRender.Encode(data, output);
    }

    /// <summary>
    /// The pass-through path's display rendering: the Cineon log → display transform, the
    /// analytic equivalent of a Cineon→Rec709 conversion LUT followed by a normalisation.
    ///
    /// THIS IS THE STEP THE PASS-THROUGH PATH WAS MISSING, and its absence is what made the two
    /// exits disagree. A print-film cube IS a display rendering — it takes code 95 to its own toe
    /// and rolls the highlights off into its shoulder — while pass-through went from the linear
    /// positive straight to the output space's TRC with nothing in between. Stage 1 compensated by
    /// normalising the film base to linear zero, which put the black decision in the CALIBRATION
    /// rather than in the rendering and left D_min as the only control over a print stock's toe.
    ///
    /// A DECODE ALONE IS NOT THIS TRANSFORM. Undoing the log and handing the result to the output
    /// space's gamma is the identity in all but name: the picture arrives display-encoded but with
    /// none of the contrast a display rendering supplies, which reads on screen as a flat, grey,
    /// log-looking plate. The transform is a decode with a RESPONSE GAMMA folded in, and that
    /// gamma is the contrast. A plain Colour Space Transform — decode without the gamma — is
    /// FLATTER still, not sharper: it renders the base near 0.29 against this transform's 0.
    ///
    ///   linear = (10^((code − 685) · 0.002 / 0.6) − k) / (1 − k),   k = the value at code 95
    ///
    /// CODE 95 MAPS TO DISPLAY BLACK, via that normalisation. This reverses an earlier judgement
    /// recorded here, and the reversal is worth stating because the earlier reasoning was checked
    /// and found wrong rather than merely re-weighed. The claim was that subtracting at 95 shifted
    /// the curve AWAY from cubes authored against the same encoding — "2383 reaches 0.18 at code
    /// 328, the subtracting version at 214". Measured, the normalised curve renders code 328 at
    /// 0.259 against 2383's 0.18, and code 250 at 0.172 against 2383's 0.10: it is CLOSER to the
    /// stock at both points than the un-normalised version (0.282 and 0.208) was. The old note had
    /// the direction of the error backwards. The mid-tone crossing, which is the one place the two
    /// renderings must agree, barely moves — 486 goes from 0.503 to 0.494.
    ///
    /// The film base therefore renders as black rather than as a grey. That is a deliberate
    /// departure from a literal reading of the standard, where 95 is merely the bottom of the CODE
    /// domain and renders around 0.10: the roll's calibration has already pinned the base to 95,
    /// so nothing a picture contains lies below it, and leaving it as a lifted grey read as a
    /// defect next to every print-stock cube. Real stocks do not go to zero either (2383 gives
    /// 0.037), so this is slightly deeper than a print — the trade is that the base and anything
    /// darker than it (sprocket cores, mask edges) collapse to a common 0.
    ///
    /// WHERE TO CHANGE THE LOOK, IF THE LOOK NEEDS CHANGING. This function is the log→display
    /// rendering, and it is the ONLY place a tonal decision belongs. The encoding upstream of it
    /// is calibration output: it says where the negative's two ends landed, and subtracting,
    /// clamping or renormalising THERE corrupts a measurement to buy an appearance. Note the
    /// distinction the earlier note lost: the prohibition covers <see cref="LogEncoding"/> and the
    /// endpoints, NOT this function. Normalising the rendering is a look decision, which is what
    /// this function is for; normalising the encoding would destroy the measurement both exits
    /// depend on.
    ///
    /// So if the pass-through picture wants different contrast, adjust THIS transform — its
    /// response gamma above all, which is empirical and documented as such at its declaration.
    /// Do not reach back into <see cref="LogEncoding"/> or the endpoints. The two exits stay
    /// comparable only as long as both consume the same untouched Cineon signal and differ solely
    /// in what they do with it.
    ///
    /// <see cref="FrameParams.DMaxPerChannel"/> is the film's density ceiling and maps
    /// to 1023 in DiV3, or 1032 in v1/v2. Code 685 is where a
    /// PICTURE's white sits under the standard placement, with everything above it latitude. The
    /// encoding carries the whole negative; the rendering shows the picture.
    ///
    /// That latitude is ROLLED OFF rather than clipped — see <see cref="Shoulder"/>. It used to
    /// clip, which silently discarded the 3.842 exposure stops between 685 and 1032 (v1/v2) and made every switch to
    /// a print-film cube look like the cube had darkened the highlights, when in fact the cube was
    /// the only one of the two keeping them.
    ///
    /// A REVERSAL SLIDE DOES NOT HAVE THAT LATITUDE. Its calibrated white end is the clear film,
    /// and the encoding pins that end to 1032. Feeding those codes to the negative curve treats
    /// every tone above 685 — most of a slide's highlights — as super-white and rolls them into
    /// the last few percent under 1. <see cref="PositiveResponseGamma"/> moves picture white to
    /// 1032 while keeping code 470 at the same 0.183, so the shoulder lands the clear end where a
    /// negative's diffuse white lands instead of spending the slide's highlight detail as headroom.
    ///
    /// THE OTHER END IS CORRECTED TOO — see <see cref="Toe"/>. The base normalisation a few lines
    /// below is a subtraction, and a subtraction flattens ratios near the point it subtracts, so
    /// the shadows arrived carrying separation that was the arithmetic's rather than the
    /// negative's. Both corrections are LOCAL, and deliberately so: the toe ends at 0.05 and the
    /// shoulder starts at 0.5, which leaves mid-grey, the mid-tone crossing and diffuse white set
    /// by the decode and the response gamma alone.
    /// </summary>
    public static void CineonToDisplay(float[] data) =>
        CineonToDisplay(data, shoulderAsymptote: 1.0f);

    /// <summary>
    /// <see cref="CineonToDisplay(float[])"/> for a reversal slide: picture white is the
    /// calibrated clear end (code 1032), not the negative's diffuse-white code 685.
    /// </summary>
    public static void CineonToDisplay(float[] data, bool positiveFilm) =>
        CineonToDisplay(data, shoulderAsymptote: 1.0f, positiveFilm, frozen: true);

    /// <summary>
    /// <see cref="CineonToDisplay"/> aimed at an explicit shoulder asymptote.
    ///
    /// <para>
    /// ONE FAMILY, NOT TWO RENDERINGS (D-021). <see cref="HighlightRolloff"/> exists to keep the
    /// 3.743 exposure stops from 685 to 1023 (3.842 to 1032 in v1/v2) from clipping, and it does that by compressing
    /// them asymptotically toward a ceiling. For a display-referred target that ceiling can only
    /// be <c>1.0</c>, which is what <c>shoulderAsymptote: 1.0f</c> means and what the established
    /// rendering has always done. An extended target has room above one, so it aims the SAME
    /// curve at its own headroom instead — it does not get a different curve, and it must not,
    /// because that is what keeps the two agreeing below the knee.
    /// </para>
    ///
    /// <para>
    /// WHERE THEY AGREE AND WHERE THEY DO NOT. At and below <see cref="HighlightRolloff.Knee"/>
    /// the curve is the identity for every member of the family, so shadows and mid-tones are
    /// bit-identical. Above it the renderings diverge progressively, and that divergence IS the
    /// feature: the SDR path spends the negative's latitude compressing it into <c>[0.5, 1)</c>,
    /// the extended path spreads the same latitude over <c>[0.5, headroom)</c>.
    /// </para>
    /// </summary>
    /// <summary>
    /// The response gamma folded into <see cref="CineonToDisplay"/>, and the source of its
    /// contrast. Not the output space's encoding gamma — that is applied afterwards, by
    /// OutputRender.Encode.
    ///
    /// 0.6 is the average gamma of a print stock's D-logE curve: a negative's density difference
    /// ΔD prints onto positive stock as roughly 0.6·ΔD, so dividing by it asks "how bright would
    /// this negative density be once printed". It is an EMPIRICAL typical value, not a defined
    /// constant of the encoding the way 685 and 0.002 are — real stocks and processes vary around
    /// it. It is therefore the legitimate knob for overall contrast, and lowering it (0.5 lands
    /// the shadows nearly on 2383's measured points) is a look decision rather than a departure
    /// from the standard.
    ///
    /// Public because it is also the sensitivity the Deep-WB loop needs: a log10 gain the net asks
    /// for on the rendered picture is <c>ResponseGamma</c>× that much density at the encoding
    /// (<see cref="WhiteBalance.HighlightSpanStep"/>).
    /// </summary>
    public const double ResponseGamma = 0.6;

    /// <summary>
    /// Response gamma for a reversal slide, paired with picture white at
    /// <see cref="FrameParams.CineonWhiteCode"/> rather than at 685.
    ///
    /// Solved so code 470 still normalises to 0.183 — the same 18% grey the negative curve
    /// produces at <see cref="ResponseGamma"/> — once the exponent's zero moves from 685 to 1032.
    /// The shoulder is unchanged in the linear domain, so that white end then renders where a
    /// negative's diffuse white renders (linear 0.75), and the tones just below it stay on the
    /// body of the curve instead of being packed against the display ceiling.
    /// </summary>
    public const double PositiveResponseGamma = 2.04459170208853;

    private static readonly float CineonBlackLinear = MathF.Pow(10f, (float)((FrameParams.CineonBlackCode
        - FrameParams.CineonDiffuseWhiteCode) * FrameParams.CineonDensityPerCode / ResponseGamma));
    private static readonly float CineonLinearSpan = 1f - CineonBlackLinear;

    public static float DecodeSceneLinearFromCineon(float normalizedCineonCode)
    {
        if (!float.IsFinite(normalizedCineonCode)) return 0;
        float code = normalizedCineonCode * (float)FrameParams.CineonStandardWhiteCode;
        float exponent = (code - (float)FrameParams.CineonDiffuseWhiteCode)
            * (float)(FrameParams.CineonDensityPerCode / ResponseGamma);
        float raw = (MathF.Pow(10f, exponent) - CineonBlackLinear) / CineonLinearSpan;
        return float.IsFinite(raw) && raw > 0 ? raw : 0;
    }

    // 10^((1023 + log10(d)/.002 - 685) * .002 / .6) = scale * d^(5/3).
    private static readonly float DensityScale = (float)Math.Pow(10, (FrameParams.CineonStandardWhiteCode
        - FrameParams.CineonDiffuseWhiteCode) * FrameParams.CineonDensityPerCode / ResponseGamma);

    public static float DecodeSceneLinearFromDensity(float exponentialDensity)
    {
        if (!float.IsFinite(exponentialDensity) || exponentialDensity <= 0) return 0;
        // Over-range codes amplify the original float log/code rounding by several
        // ppm. Preserve those codes exactly above the calibrated white endpoint.
        if (exponentialDensity > 1f)
        {
            const float invCodeSpan = (float)(1 / (FrameParams.CineonDensityPerCode * FrameParams.CineonStandardWhiteCode));
            return DecodeSceneLinearFromCineon(1f + MathF.Log10(exponentialDensity) * invCodeSpan);
        }
        float root = FastColorMath.FastCbrt(exponentialDensity);
        float power = exponentialDensity * root * root;
        float raw = (DensityScale * power - CineonBlackLinear) / CineonLinearSpan;
        return float.IsFinite(raw) && raw > 0 ? raw : 0;
    }

    public static float DecodeSceneLinearSample(float exponentialDensity) =>
        DecodeSceneLinearFromDensity(exponentialDensity);

    public static void DecodeSceneLinearFromPrepared(float[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ParallelSweep.Over(data.Length, (from, to) =>
        {
            for (int i = from; i < to; i++) data[i] = DecodeSceneLinearFromDensity(data[i]);
        });
    }

    internal static void CineonToDisplay(float[] data, float shoulderAsymptote, bool positiveFilm = false,
        bool frozen = false)
    {
        var decode = new CineonDecoder(positiveFilm, frozen);
        ParallelSweep.Over(data.Length, (from, to) =>
        {
            for (int i = from; i < to; i++)
            {
                float normalized = decode.BeforeShoulder(data[i]);
                // A slide's measured hole light is the top of its captured range, not a
                // negative's diffuse white with more scene latitude above it. Pin that finite
                // reference to the HDR ceiling instead of approaching it through a shoulder.
                data[i] = positiveFilm && shoulderAsymptote > 1.0f
                    ? MathF.Min(normalized, 1.0f) * shoulderAsymptote
                    : HighlightRolloff.Of(normalized, shoulderAsymptote);
            }
        });
    }

    // D-038 computes luminance here, before the per-channel analytic shoulder.
    private readonly struct CineonDecoder
    {
        private readonly float _scale, _white, _blackLin, _span;

        private readonly bool _reconstruct;

        public CineonDecoder(bool positiveFilm, bool frozen = false)
        {
            _reconstruct = !positiveFilm && !frozen;
            double refWhite = positiveFilm ? FrameParams.CineonWhiteCode : FrameParams.CineonDiffuseWhiteCode;
            double responseGamma = positiveFilm ? PositiveResponseGamma : ResponseGamma;
            const double codeFullScale = FrameParams.CineonStandardWhiteCode;
            _scale = (float)(codeFullScale * FrameParams.CineonDensityPerCode / responseGamma);
            _white = (float)(refWhite / codeFullScale);
            float blackNorm = (float)(FrameParams.CineonBlackCode / codeFullScale);
            _blackLin = MathF.Pow(10.0f, (blackNorm - _white) * _scale);
            _span = 1.0f - _blackLin;
        }

        public float BeforeShoulder(float code)
        {
            if (_reconstruct) return Toe(DecodeSceneLinearFromCineon(code));
            float lin = MathF.Pow(10.0f, (code - _white) * _scale);
            return Toe(MathF.Max((lin - _blackLin) / _span, 0.0f));
        }
    }

    /// <summary>
    /// Where the toe ends, in the normalised linear domain. Above it the transform is untouched.
    ///
    /// 18% mid-grey (code <see cref="FrameParams.CineonGreyCode"/>, 470) lands at 0.183 in this
    /// domain; 0.05 corresponds to code ≈ 319, about 1.6 stops below it. The constraint is that
    /// mid-grey, the mid-tone crossing and the diffuse white are all set by the decode and the
    /// response gamma alone, so the toe has to end well under 0.183 — and it does, with room.
    /// Everything from there up passes through unchanged. (An earlier note put mid-grey at 0.0585;
    /// that figure did not come from this transform — 470 through the decode above gives 0.183.)
    /// </summary>
    private const float ToeKnee = 0.05f;

    /// <summary>
    /// The exponent applied below <see cref="ToeKnee"/>. 1.0 would be no toe at all.
    ///
    /// 1.3 is measured against the shadow launch rather than fitted to a stock. Out of the film
    /// base the bare transform climbs at 31.4 output levels per 100 code — 9.1× the 3.45 measured
    /// on Kodak 2383 — because the base normalisation is a subtraction and a subtraction flattens
    /// ratios near the point it subtracts. At 1.3 the launch is 5.2× the stock's, which is still
    /// clearly more open than a print (correct for a rendering meant to be neutral) while no
    /// longer manufacturing separation the negative does not contain. It also lands code 150 at
    /// 9.9 against the stock's 9.6, which is the corroboration rather than the target.
    /// </summary>
    private const float ToeGamma = 1.3f;

    /// <summary>
    /// Restores the shadow ratios the film-base normalisation flattens.
    ///
    /// WHAT THIS FIXES. Taking the base to black is a SUBTRACTION, <c>(lin − base)/(1 − base)</c>,
    /// and a subtraction destroys ratios near the point it subtracts. Two shadow values a few per
    /// cent apart in the negative arrive within a few thousandths of each other, and the output
    /// TRC — whose near-black segment is steep by design — magnifies that residue into tens of
    /// visible levels. The result reads as lifted, muddy shadows with no density: the separation
    /// on screen is not detail the negative recorded, it is the normalisation's own arithmetic
    /// being amplified.
    ///
    /// The toe undoes exactly that amplification and nothing else. It is a power curve below the
    /// knee, pinned at both ends — 0 stays 0 and the knee is the identity — so the film base still
    /// renders as black and no tone from mid-grey up moves at all. It is the shadow counterpart of
    /// <see cref="Shoulder"/>, and for the same reason: a correction aimed at one end of the range
    /// has to be local to that end, or it drags the placements the rest of the transform exists to
    /// establish.
    ///
    /// NOT C¹ AT THE KNEE, unlike <see cref="Shoulder"/>. The slope steps from
    /// <see cref="ToeGamma"/>× to 1× there. It is invisible in practice because the knee sits at
    /// 0.05, where the output TRC is already compressing hard, and buying continuity would mean a
    /// curve with a free parameter to fit rather than one number with a measured justification.
    /// </summary>
    private static float Toe(float v)
    {
        if (v >= ToeKnee) return v;
        return ToeKnee * MathF.Pow(v / ToeKnee, ToeGamma);
    }

    /// <summary>
    /// Step 4 as the roll has configured it — its print-film emulation if it names one, and the
    /// standard display rendering otherwise.
    ///
    /// THE TWO ARE NOT VARIATIONS OF ONE THING. They differ in who performs the display rendering:
    ///
    ///   • A CUBE performs it, fitted to a real stock. Its toe and shoulder are the look.
    ///   • The STANDARD path performs it analytically — <see cref="CineonToDisplay"/>, a decode
    ///     with Kodak's response gamma folded in and the film base normalised to display black.
    ///     This is a display rendering, not a bare conversion: it is doing the job a cube would.
    ///
    /// Every path here RENDERS. There was briefly a third — a pure CST that decoded the encoding
    /// and stopped, handing back a flat log plate for grading elsewhere — and it was removed
    /// because nobody used it: an unrendered picture is a step in someone else's pipeline, not a
    /// look a roll picks. The default is the standard rendering, because a roll that names nothing
    /// should show a picture.
    /// </summary>
    public static void ToOutputSpaceFor(float[] data, FrameParams cal)
    {
        ColorSpaceDef output = cal.ResolvedOutputSpace;
        if (cal.IsPositiveFilm)
        {
            RenderPositive(data, cal, OutputTarget.Sdr(output));
            return;
        }
        if (PrintLuts.Resolve(cal.PrintLut) is CubeLut lut)
            ToOutputSpaceVia(data, lut, output);
        else
            ToOutputSpace(data, output, positiveFilm: cal.IsPositiveFilm);
    }

    /// <summary>
    /// Versioned step-4 boundary. LegacyV1 is the exact overload above. ManagedV2 keeps a
    /// print-film cube's native output characterized as Rec709 and then asks the injected CMM to
    /// convert those colours into the exact selected output profile.
    /// </summary>
    public static void ToOutputSpaceFor(
        float[] data,
        FrameParams cal,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
    {
        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
        {
            ToOutputSpaceFor(data, cal);
            return;
        }
        if (pipelineVersion is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        ArgumentNullException.ThrowIfNull(colorManagement);
        ColorSpaceDef output = cal.ResolvedOutputSpace;
        if (pipelineVersion == ColorPipelineVersion.DiV3)
        {
            ToOutputTargetFor(data, cal, OutputTarget.Sdr(output), pipelineVersion, colorManagement);
            return;
        }
        if (cal.IsPositiveFilm)
        {
            RenderPositive(data, cal, OutputTarget.Sdr(output));
            return;
        }
        if (PrintLutFor(cal, OutputTarget.Sdr(output)) is { } applied)
            ToOutputSpaceVia(data, applied.Lut, applied.Contract, output, colorManagement);
        else
            ToOutputSpace(data, output, positiveFilm: cal.IsPositiveFilm);
    }

    /// <summary>
    /// The cube the roll renders through on <paramref name="target"/>, with the contract it is
    /// rendered under — or null when the roll names no cube, or names an HDR LUT on an SDR
    /// target, which stands aside (D-033). An SDR print on an extended target is applied, as
    /// colour (D-034).
    ///
    /// <para>
    /// THE ONE PLACE THIS IS DECIDED. The render, the recipe that describes it and the GUI's
    /// hint all ask here, so they cannot disagree about whether the cube was applied.
    /// </para>
    ///
    /// <para>
    /// Two situations are errors rather than "not applied", because in both the roll asked for
    /// a rendering nobody can perform: a cube that cannot be loaded, and a cube whose output
    /// neither its header nor the roll declares. Rendering the standard picture instead would be
    /// a silent substitution; the exception carries the reason to whoever chose the file.
    /// </para>
    /// </summary>
    public static (CubeLut Lut, LutContract Contract)? PrintLutFor(FrameParams cal, OutputTarget target,
        ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        ArgumentNullException.ThrowIfNull(cal);
        ArgumentNullException.ThrowIfNull(target);
        bool cinema = version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm
            && cal.RenderWorkflow == RenderWorkflowMode.CinemaDi;
        if (cal.IsPositiveFilm || !cal.AllowsPrintLut(version)) return null;
        if (string.IsNullOrWhiteSpace(cal.PrintLut))
        {
            if (cinema) throw new NotSupportedException("Film Print requires a stock. Select or relink a LUT.");
            return null;
        }

        if (cinema && PrintStockCatalog.Find(cal.PrintLut) is { } stock)
        {
            var member = PrintStockCatalog.Load(target.IsExtended ? stock.Hdr : stock.Sdr);
            return (member, new LutContract(member.InputEncoding, member.OutputEncoding, version));
        }
        CubeLut? lut = PrintLuts.ResolveForPrint(cal.PrintLut)
            ?? throw new NotSupportedException(CoreText.F(
                $"无法载入胶片 LUT「{cal.PrintLut}」，因此无法确定它渲染到哪个色彩空间。"));

        if (cinema && cal.CinemaDiSettings.ExternalContract is { } external)
        {
            PrintLuts.RequireCurrent(cal.PrintLut);
            external.Verify(lut, cal.PrintLut, cal.PrintLutOutput);
            if (!target.IsExtended && external.Output == nameof(LutOutputEncoding.Rec2020Pq))
            {
                if (!external.DeriveSdr) throw new NotSupportedException("Select derived SDR for this HDR-only stock.");
                return (lut, cal.LutContractFor(lut, version));
            }
        }
        LutContract contract = cal.LutContractFor(lut, version);
        if (contract.Output == LutOutputEncoding.Unknown)
        {
            throw new NotSupportedException(
                CoreText.F($"胶片 LUT「{lut.Title}」的文件头没有声明输出色彩空间，无法确定它渲染到哪个空间。")
                + CoreText.T("请在「LUT 合同」里声明它的输出（Resolve 生成 LUT 时的输出色彩空间），或改用内置的胶片风格。"));
        }
        return contract.AppliesTo(target) ? (lut, contract) : null;
    }

    /// <summary>
    /// Step 4 against a parameterized terminal (D-022). This is the single place that decides what
    /// the render puts above diffuse white, and both consumers — preview on an HDR display and an
    /// HDR deliverable — go through it.
    ///
    /// <para>
    /// AN SDR TARGET IS NOT REIMPLEMENTED HERE. It delegates to the existing overload verbatim, so
    /// the established rendering cannot drift by being described twice; the golden renders are the
    /// gate that proves it.
    /// </para>
    /// </summary>
    public static void ToOutputTargetFor(
        float[] data,
        FrameParams cal,
        OutputTarget target,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(cal);
        ArgumentNullException.ThrowIfNull(target);

        if (pipelineVersion == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm)
            cal = EffectiveFrameParameters.ResolvePlan(cal, pipelineVersion).Parameters;
        ApplyOutput(data, cal, target, pipelineVersion, colorManagement);
    }

    internal static void ApplyManagedOutput(float[] data, ResolvedRenderPlan plan, OutputTarget target,
        IColorManagementEngine colorManagement) =>
        ApplyOutput(data, plan.Parameters, target, plan.Version, colorManagement);

    private static void ApplyOutput(float[] data, FrameParams cal, OutputTarget target,
        ColorPipelineVersion pipelineVersion, IColorManagementEngine colorManagement)
    {
        if (pipelineVersion == ColorPipelineVersion.DiV3)
        {
            ArgumentNullException.ThrowIfNull(colorManagement);
            if (cal.IsPositiveFilm) RenderPositive(data, cal, target);
            else ToDiTarget(data, cal, target, colorManagement);
            return;
        }
        if (!target.IsExtended)
        {
            ToOutputSpaceFor(data, cal, pipelineVersion, colorManagement);
            return;
        }

        if (pipelineVersion != ColorPipelineVersion.ManagedV2)
            throw new ArgumentOutOfRangeException(nameof(pipelineVersion), pipelineVersion, "Extended targets require a managed pipeline.");

        if (cal.IsPositiveFilm)
        {
            RenderPositive(data, cal, target);
            return;
        }

        if (PrintLutFor(cal, target) is { } applied)
        {
            if (applied.Contract.IsExtendedOutput)
                ToExtendedOutputTargetVia(data, applied.Lut, applied.Contract, target);
            else
                ToExtendedOutputTargetViaPrint(data, applied.Lut, applied.Contract, target, colorManagement, cal.IsPositiveFilm);
        }
        else
            ToExtendedOutputTarget(data, target, cal.IsPositiveFilm);
    }

    private static float MapModern(float density, float gain, float headroom)
    {
        float e = DecodeSceneLinearFromDensity(density) * gain;
        return HighlightRolloff.Of(Toe(e > 0 ? e : 0), headroom);
    }

    private static void MapEight(Vector256<float> d, Vector256<float> gain, float headroom, Span<float> mapped)
    {
        var root = FastColorMath.CbrtNonNegative(d);
        var linear = (DensityScale * (d * root * root) - Vector256.Create(CineonBlackLinear))
            / Vector256.Create(CineonLinearSpan);
        var e = Vector256.Max(linear * gain, Vector256<float>.Zero);
        var knee = Vector256.Create(HighlightRolloff.Knee);
        var span = Vector256.Create(headroom) - knee;
        var delta = e - knee;
        var rolled = knee + span * delta / (delta + span);
        Vector256.ConditionalSelect(Vector256.GreaterThan(e, knee), rolled, e).CopyTo(mapped);

        // Keep the original toe power and over-range code rounding. Invalid
        // densities and overflow also go through the scalar guards.
        var outside = Vector256.GreaterThan(d.AsUInt32(), Vector256.Create(0x3f800000u)).AsSingle();
        var toe = Vector256.GreaterThan(e, Vector256<float>.Zero) & Vector256.LessThan(e, Vector256.Create(ToeKnee));
        uint mask = (outside | toe | Vector256.Equals(e, Vector256.Create(float.PositiveInfinity))).ExtractMostSignificantBits();
        while (mask != 0)
        {
            int lane = BitOperations.TrailingZeroCount(mask);
            mapped[lane] = d[lane] is >= 0 and <= 1 ? HighlightRolloff.Of(Toe(e[lane]), headroom)
                : MapModern(d[lane], gain[lane], headroom);
            mask &= mask - 1;
        }
    }

    private static (float Red, float Green, float Blue) ModernGains(FrameParams cal)
    {
        float ev = (float)cal.ExposureEv;
        float exposure = float.IsFinite(ev) ? MathF.Pow(2f, ev) : 1f;
        float Gain(int channel)
        {
            float wb = (float)cal.WbGains[channel];
            return exposure * (float.IsFinite(wb) && wb > 0 ? wb : 1f);
        }
        return (Gain(0), Gain(1), Gain(2));
    }

    internal static FilmParams ModernParameters(FrameParams cal, OutputTarget target)
    {
        var p = new FilmParams(Working, target);
        (p.Red, p.Green, p.Blue) = ModernGains(cal);
        p.DensityScale = DensityScale;
        p.Black = CineonBlackLinear;
        p.Span = CineonLinearSpan;
        p.Toe = ToeKnee;
        p.ToeGamma = ToeGamma;
        p.Knee = HighlightRolloff.Knee;
        return p;
    }

    private static void ToDiTarget(float[] data, FrameParams cal, OutputTarget target,
        IColorManagementEngine colorManagement)
    {
        if (cal.RenderWorkflow == RenderWorkflowMode.Darkroom)
        {
            DarkroomRenderer.RenderToOutput(data, cal, OutputTarget.Sdr(cal.ResolvedOutputSpace), colorManagement);
            return;
        }
        if (cal.RenderWorkflow == RenderWorkflowMode.Modern)
        {
            var (red, green, blue) = ModernGains(cal);
            var output = new OutputRender.PixelOutput(Working, target);
            float headroom = target.HighlightHeadroom;
            var (rgb, brg, gbr) = FastColorMath.RepeatRgb(red, green, blue);
            ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
            {
                int p = from;
                if (Vector256.IsHardwareAccelerated)
                {
                    Span<float> block = stackalloc float[24];
                    for (; p <= to - 24; p += 24)
                    {
                        MapEight(Vector256.LoadUnsafe(ref data[p]), rgb, headroom, block);
                        MapEight(Vector256.LoadUnsafe(ref data[p + 8]), brg, headroom, block[8..]);
                        MapEight(Vector256.LoadUnsafe(ref data[p + 16]), gbr, headroom, block[16..]);
                        for (int i = 0; i < 24; i += 3)
                            output.Write(data, p + i, block[i], block[i + 1], block[i + 2]);
                    }
                }
                for (; p < to; p += 3)
                    output.Write(data, p, MapModern(data[p], red, headroom), MapModern(data[p + 1], green, headroom),
                        MapModern(data[p + 2], blue, headroom));
            });
            return;
        }
        var applied = PrintLutFor(cal, target, ColorPipelineVersion.DiV3);
        if (target.IsExtended && applied is { Contract.IsExtendedOutput: false } print)
        {
            ToExtendedOutputTargetViaPrintDi(data, cal, print.Lut, print.Contract, target, colorManagement);
            return;
        }

        // Exponential density is not linear RGB. Only rotate primaries after decoding.
        LogEncoding.ToCineonDi(data, cal);
        if (applied is { } use)
        {
            var stock = PrintStockCatalog.Find(cal.PrintLut);
            use.Lut.Apply(data);
            if (use.Contract.IsExtendedOutput)
            {
                Pq.DecodeToCarrier(data, OutputTarget.ReferenceWhiteNits);
                double? peak = stock?.Hdr.PeakNits
                    ?? cal.CinemaDiSettings.ExternalContract?.MasterPeakNits;
                if (peak.HasValue)
                {
                    if (!target.IsExtended && cal.DerivedFromPeakNits is { } effective)
                    {
                        PrintStockCatalog.MapPeak(data, peak.Value, OutputTarget.Hdr((float)effective));
                        peak = effective;
                    }
                    PrintStockCatalog.MapPeak(data, peak.Value, target);
                }
                OutputRender.Convert(data, ColorSpaces.Rec2020, target.Space,
                    target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
                if (!target.IsExtended) OutputRender.Encode(data, target.Space);
            }
            else
                ConvertPrintLutNativeOutput(data, NativeSpaceOf(use.Contract.Output), target.Space, colorManagement);
            return;
        }

        var di = cal.CinemaDiSettings;
        if (cal.UsesCreativeLut(ColorPipelineVersion.DiV3, target))
        {
            var contract = di.DigitalCreativeContract!;
            var lut = PrintLuts.ResolveCreative(di.DigitalCreativeLut, contract)!;
            if (contract.Input == nameof(LutInputEncoding.Rec2020Pq))
                RenderCreativePq(data, cal, target, lut, contract.MasterPeakNits);
            else
            {
                var input = contract.Input == nameof(LutInputEncoding.Rec709) ? ColorSpaces.Rec709 : ColorSpaces.Srgb;
                RenderDigital(data, di.DigitalDrt, OutputTarget.Sdr(input), di.Aces2Reference);
                ApplyCreative(data, lut, di.DigitalCreativeLutStrength);
                ConvertPrintLutNativeOutput(data, NativeSpaceOf(Enum.Parse<LutOutputEncoding>(contract.Output)),
                    target.Space, colorManagement);
            }
            return;
        }
        RenderDigital(data, di.DigitalDrt, target, di.Aces2Reference);
    }

    private static void RenderDigital(float[] data, DigitalCinemaDrt drt, OutputTarget target,
        Aces2ReferenceMode referenceMode = Aces2ReferenceMode.ModernDisplay)
    {
        if (drt == DigitalCinemaDrt.Aces2V1)
        {
            Aces2Output.Render(data, target, referenceMode);
            return;
        }
        CineonToDisplay(data, target.HighlightHeadroom);
        OutputRender.Convert(data, Working, target.Space,
            target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
        if (!target.IsExtended) OutputRender.Encode(data, target.Space);
    }

    private static void ApplyCreative(float[] data, CubeLut lut, double strength)
    {
        float[]? before = strength < 1 ? (float[])data.Clone() : null;
        lut.Apply(data);
        if (before == null) return;
        float weight = (float)strength;
        for (int i = 0; i < data.Length; i++)
            data[i] = before[i] + (data[i] - before[i]) * weight;
    }

    private static void RenderCreativePq(float[] data, FrameParams cal, OutputTarget target,
        CubeLut lut, double masterPeak)
    {
        var hdr = target.IsExtended ? target : OutputTarget.Hdr((float)cal.DerivedFromPeakNits!.Value);
        bool aces = cal.CinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1;
        bool cinema = cal.CinemaDiSettings.Aces2Reference == Aces2ReferenceMode.CinemaReference;
        if (aces) Aces2Output.RenderRec2020Linear(data, cinema ? hdr.PeakNits : Aces2Output.RelativeHdrPeakNits(hdr),
            cinema ? 1d : Aces2Output.ModernDisplaySceneGain);
        else
        {
            CineonToDisplay(data, hdr.HighlightHeadroom);
            OutputRender.Convert(data, Working, ColorSpaces.Rec2020, GamutMapping.PreserveExtended);
        }
        float scale = aces && cinema ? 100f : OutputTarget.ReferenceWhiteNits;
        ParallelSweep.OverPixels(data.Length / 3, (start, end) =>
        {
            for (int i = start; i < end; i++) data[i] = Pq.FromNits(data[i] * scale);
        });
        ApplyCreative(data, lut, cal.CinemaDiSettings.DigitalCreativeLutStrength);
        Pq.DecodeToCarrier(data, OutputTarget.ReferenceWhiteNits);
        PrintStockCatalog.MapPeak(data, masterPeak, hdr);
        if (!target.IsExtended) PrintStockCatalog.MapPeak(data, hdr.PeakNits, target);
        OutputRender.Convert(data, ColorSpaces.Rec2020, target.Space,
            target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
        if (!target.IsExtended) OutputRender.Encode(data, target.Space);
    }

    private static void ToExtendedOutputTargetViaPrintDi(float[] data, FrameParams cal,
        CubeLut lut, LutContract contract, OutputTarget target, IColorManagementEngine colorManagement)
    {
        LogEncoding.ToCineonDi(data, cal);
        float[] cineon = (float[])data.Clone();
        lut.Apply(data);
        ConvertPrintLutNativeOutput(data, NativeSpaceOf(contract.Output), target.Space, colorManagement);

        // Evaluate both shoulders at one pre-shoulder luminance. A ratio of luminances
        // *after* channel-wise shoulders can decrease as the dominant channels saturate.
        var decode = new CineonDecoder(positiveFilm: false);
        ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
        {
            for (int p = from; p < to; p += 3)
            {
                float yLin = 0.2126f * decode.BeforeShoulder(cineon[p])
                    + 0.7152f * decode.BeforeShoulder(cineon[p + 1])
                    + 0.0722f * decode.BeforeShoulder(cineon[p + 2]);
                float ySdr = HighlightRolloff.Of(yLin, 1f);
                float yHdr = HighlightRolloff.Of(yLin, target.HighlightHeadroom);
                float gain = ySdr > 1e-6f ? MathF.Max(yHdr / ySdr, 1f) : 1f;
                data[p] *= gain;
                data[p + 1] *= gain;
                data[p + 2] *= gain;
            }
        });
    }

    private static void RenderPositive(float[] data, FrameParams cal, OutputTarget target)
    {
        PositiveFilmCalibration.ApplyViewingMap(data, cal, target.HighlightHeadroom);
        OutputRender.Convert(data, Working, target.Space,
            target.IsExtended ? GamutMapping.PreserveExtended : GamutMapping.Desaturate);
        if (!target.IsExtended) OutputRender.Encode(data, target.Space);
    }

    /// <summary>
    /// The extended terminal with no cube: scene-linear working RGB → Cineon log → the analytic
    /// display rendering → the target's primaries, unclamped → highlight shoulder.
    ///
    /// <para>
    /// An SDR print LUT does not run HERE (D-021): a print stock emulation IS a display
    /// rendering whose shoulder compresses the negative's highlights into paper white, and
    /// claiming headroom above that white would produce a brighter SDR picture, not an HDR one.
    /// What a roll with a print stock gets on an extended target is
    /// <see cref="ToExtendedOutputTargetViaPrint"/> (D-034); a cube whose output IS an HDR
    /// encoding takes <see cref="ToExtendedOutputTargetVia"/> (D-033).
    /// </para>
    ///
    /// <para>
    /// NO ENCODING CURVE IS APPLIED. The result is scene-referred linear in the target's
    /// primaries with diffuse white at <c>1.0</c>. That is what the scRGB/CCCS carrier wants
    /// verbatim, and it is what a PQ or float-TIFF encoder wants as ITS input; baking a display
    /// TRC in here would have to be undone by every one of them.
    /// </para>
    ///
    /// <para>
    /// THE SHOULDER RUNS HERE, IN THE SAME PLACE THE SDR RENDERING RUNS ITS OWN — inside
    /// <see cref="CineonToDisplay"/>, aimed at this target's headroom instead of at one. What is
    /// deferred to the end of the render is only the ceiling GUARD: exposure and white balance are
    /// multiplicative and arrive after step 4 in ManagedV2, so they can push a rendered value back
    /// past the ceiling the shoulder established. The SDR path ends with exactly the same guard,
    /// as the clamp into <c>[0,1]</c> at the tail of Stage 2.
    /// </para>
    /// </summary>
    private static void ToExtendedOutputTarget(float[] data, OutputTarget target, bool positiveFilm)
    {
        LogEncoding.ToCineon(data);
        CineonToDisplay(data, target.HighlightHeadroom, positiveFilm, frozen: true);
        OutputRender.Convert(data, Working, target.Space, GamutMapping.PreserveExtended);
    }

    /// <summary>
    /// The extended terminal through a cube that renders to an HDR encoding (D-033): the cube's
    /// declared input is prepared, the cube runs, its PQ output is decoded to absolute luminance
    /// and rescaled so <see cref="OutputTarget.ReferenceWhiteNits"/> is the carrier's 1.0, and
    /// the BT.2020 primaries are rotated into the carrier's WITHOUT clamping — negative
    /// components are how the carrier holds colours outside its own triangle (D-024).
    ///
    /// <para>
    /// THE CUBE IS THE DISPLAY RENDERING, SHOULDER INCLUDED. <see cref="HighlightRolloff"/> is
    /// not applied on top: a LUT generated from a Resolve HDR grade already carries its tone
    /// mapping into the peak its author chose, and rolling that off a second time toward the
    /// roll's headroom would re-grade a finished picture — the same reasoning that keeps the SDR
    /// cube's own curve untouched on exit. What the roll's headroom still does is bound the
    /// result (<see cref="HighlightRolloff.BoundAbove"/>, at the tail of the render) and label
    /// the master; it is a ceiling, not a curve.
    /// </para>
    ///
    /// <para>
    /// PQ IS ABSOLUTE, SO THE LUT'S WHITE IS THE LUT'S. A cube mastered with diffuse white at
    /// 203 nits (BT.2408) lands on the carrier's 1.0 and agrees with the roll's SDR rendition
    /// below the knee; one mastered at 100 nits sits a stop under it. That is the author's
    /// decision faithfully carried, not something to normalise away here.
    /// </para>
    /// </summary>
    private static void ToExtendedOutputTargetVia(
        float[] data, CubeLut lut, LutContract contract, OutputTarget target)
    {
        if (!contract.IsExtendedOutput)
            throw new ArgumentException("The cube's declared output is not an HDR encoding.", nameof(contract));

        EncodeLutInput(data, contract.Input);
        lut.Apply(data);
        Pq.DecodeToCarrier(data, OutputTarget.ReferenceWhiteNits);
        OutputRender.Convert(data, ColorSpaces.Rec2020, target.Space, GamutMapping.PreserveExtended);
    }

    /// <summary>
    /// The extended terminal through an SDR print stock (D-034): THE PRINT'S COLOUR, THE HDR
    /// RENDERING'S TONE.
    ///
    /// <para>
    /// The print is rendered exactly as it is on an SDR target — cube, then the CMM into the
    /// carrier's linear light — and then multiplied, per pixel, by ONE scalar: the ratio between
    /// the analytic rendering's luminance aimed at this target's headroom and the same
    /// rendering's luminance aimed at 1.0. Those two are one family of curves (D-021), identical
    /// at and below the knee, so the ratio is exactly 1 through the shadows and mid-tones and the
    /// print picture passes through UNTOUCHED there; above the knee the ratio grows toward the
    /// headroom, and the print's highlights — which its own shoulder had folded into paper
    /// white — are lifted to where the analytic shoulder would have placed them.
    /// </para>
    ///
    /// <para>
    /// WHY A SCALAR AND NOT PER CHANNEL. A per-channel ratio would re-saturate the highlights
    /// the way the analytic path does, i.e. put back colour the print never showed. The print's
    /// hue and saturation are the look the user chose, highlight desaturation included, so the
    /// RGB ratios are the print's everywhere and only the luminance opens up. That is also what
    /// makes this the same picture as its SDR rendition (D-031): the SDR member of this
    /// rendering is the print itself, bit-identical below the knee, and a luminance-only gain
    /// map (D-030) carries the whole difference.
    /// </para>
    ///
    /// <para>
    /// WHY THE ANALYTIC FAMILY'S RATIO AND NOT THE PRINT'S OWN SHOULDER INVERTED. The print's
    /// shoulder is inside the cube and cannot be undone; nothing above paper white survives it.
    /// The analytic rendering still has the negative's full latitude, so it is the one that can
    /// say how much brighter a given pixel should be. Where the analytic SDR luminance is zero
    /// (the calibrated base and anything below it) the ratio is undefined and taken as 1.
    /// </para>
    /// </summary>
    private static void ToExtendedOutputTargetViaPrint(
        float[] data, CubeLut lut, LutContract contract, OutputTarget target,
        IColorManagementEngine colorManagement, bool positiveFilm)
    {
        if (contract.IsExtendedOutput)
            throw new ArgumentException("The cube's declared output is an HDR encoding; use the PQ exit.", nameof(contract));
        ArgumentNullException.ThrowIfNull(colorManagement);

        // The two members of the analytic family, in the carrier's linear light.
        float[] sdr = (float[])data.Clone();
        float[] hdr = (float[])data.Clone();
        LogEncoding.ToCineon(sdr);
        CineonToDisplay(sdr, shoulderAsymptote: 1.0f, positiveFilm, frozen: true);
        OutputRender.Convert(sdr, Working, target.Space, GamutMapping.PreserveExtended);
        LogEncoding.ToCineon(hdr);
        CineonToDisplay(hdr, target.HighlightHeadroom, positiveFilm, frozen: true);
        OutputRender.Convert(hdr, Working, target.Space, GamutMapping.PreserveExtended);

        // The print, exactly as the SDR target renders it, decoded into the same linear light.
        EncodeLutInput(data, contract.Input);
        lut.Apply(data);
        ConvertPrintLutNativeOutput(data, NativeSpaceOf(contract.Output), target.Space, colorManagement);

        // Luminance weights of the carrier's primaries (sRGB / Rec.709, D65).
        const float wr = 0.2126f, wg = 0.7152f, wb = 0.0722f;
        ParallelSweep.OverPixels(data.Length / 3, (from, to) =>
        {
            for (int p = from; p < to; p += 3)
            {
                float ySdr = wr * sdr[p] + wg * sdr[p + 1] + wb * sdr[p + 2];
                float yHdr = wr * hdr[p] + wg * hdr[p + 1] + wb * hdr[p + 2];
                float gain = ySdr > 1e-6f ? MathF.Max(yHdr / ySdr, 1.0f) : 1.0f;
                data[p] *= gain;
                data[p + 1] *= gain;
                data[p + 2] *= gain;
            }
        });
    }

    /// <summary>
    /// The native space of the LEGACY print-film exit, frozen: v1 only ever knew Rec709 / 2.4,
    /// the encoding Resolve's shipped film looks render to, and D-013 keeps v1 rendering exactly
    /// as it did. The managed path asks <see cref="NativeSpaceOf"/> instead.
    /// </summary>
    private static ColorSpaceDef LutOutput => ColorSpaces.Rec709;

    /// <summary>
    /// The colour space a cube's declared SDR output is decoded as — the source side of the CMM
    /// transform into the roll's exact output profile.
    /// </summary>
    public static ColorSpaceDef NativeSpaceOf(LutOutputEncoding output) => output switch
    {
        LutOutputEncoding.Rec709 => ColorSpaces.Rec709,
        LutOutputEncoding.DciP3 => ColorSpaces.DciP3,
        LutOutputEncoding.Srgb => ColorSpaces.Srgb,
        LutOutputEncoding.Rec2020Pq => throw new ArgumentException(
            "PQ output is absolute and has no ICC display space; it is decoded by Pq.DecodeToCarrier.", nameof(output)),
        _ => throw new ArgumentOutOfRangeException(nameof(output), output, "Undeclared LUT output."),
    };

    /// <summary>
    /// Prepares scene-linear working RGB for a cube's declared input (D-033) — Cineon, the only
    /// encoding this pipeline feeds a cube: into the cube's own primaries first (Rec709 shares
    /// sRGB's, so for the common case this is the same matrix the pass-through path applies),
    /// then the affine log. Order and mapping are the frozen v1 ones, so a Cineon cube renders
    /// bit-for-bit as before.
    /// </summary>
    private static void EncodeLutInput(float[] data, LutInputEncoding input)
    {
        switch (input)
        {
            case LutInputEncoding.Cineon:
                OutputRender.Convert(data, Working, ColorSpaces.Rec709, GamutMapping.Clip);
                LogEncoding.ToCineon(data);
                return;

            default:
                throw new NotSupportedException($"未支持的 LUT 输入编码：{input}");
        }
    }

    /// <summary>
    /// Step 4 with a print-film emulation in the middle: scene-linear positive → Cineon log →
    /// the cube → <paramref name="output"/>.
    ///
    /// WHY THE CUBE REPLACES THE GAMUT MAP RATHER THAN FOLLOWING IT. A print stock emulation IS a
    /// display rendering transform — its shoulder, toe and cross-channel coupling are precisely a
    /// tone and gamut compression, fitted to a real stock. Running
    /// <see cref="GamutMapping.Desaturate"/> before it would compress the picture twice, once by
    /// a generic per-pixel rule and again by the stock's own curve, and the stock would be fed a
    /// signal already stripped of the saturation it was characterised against. So the conversion
    /// into the cube's primaries is a plain matrix and the cube does the rest.
    ///
    /// THE EXIT DOES NOT RE-APPLY A TONE CURVE, AND THAT IS THE WHOLE POINT. The cube's output is
    /// a FINISHED display rendering — the stock's toe and shoulder ARE the tone curve, already
    /// baked into the numbers. What the roll's output space still gets to decide is its PRIMARIES;
    /// what it does not get to decide is the tone response, because the cube has spent it.
    ///
    /// It used to decode with Rec709's curve and re-encode with the destination's, on the reading
    /// that "the render is finished, the container is not". That reading is right for
    /// <see cref="OutputRender.FromSrgbEncoded"/>, whose input really is sRGB-encoded data being
    /// re-containered. It is wrong here, because Rec709's 2.4 power and sRGB's piecewise curve are
    /// genuinely different transfer functions: converting between them is a legitimate operation
    /// that legitimately CHANGES the numbers, and applying it to a finished render re-interprets
    /// the stock's own toe as if it had been a container artefact.
    ///
    /// Measured on the real Kodak 2383 cube: the film base at Cineon code 95 leaves the cube at
    /// 3.74% luminance, and the round trip delivered it to an sRGB roll at 0.49% — under the 2%
    /// mark <see cref="ClippingDetect"/> flags, so the base and every shadow the stock had placed
    /// below 0.0675 lit up as under-exposed in an sRGB or Display P3 roll while looking correct in
    /// a Rec709 one. Nothing was under-exposed; the exit was crushing them.
    ///
    /// This mirrors what a finishing application does with a rendered frame — DaVinci's Grab Still
    /// writes the timeline's display-encoded values out as they stand and lets the container
    /// DECLARE the space, rather than re-transforming a finished picture on the way to disk. The
    /// declaration is <see cref="IccProfiles"/>'s job here, and it now reads the same
    /// <see cref="TransferFunction"/> field this path respects.
    ///
    /// So a wider-gamut roll (Display P3, AdobeRGB) still gets its matrix — the cube's Rec709
    /// primaries are mapped into the destination's, in the linear light the tone curve implies —
    /// but the curve that goes back on is the cube's own, never the destination's.
    /// </summary>
    public static void ToOutputSpaceVia(float[] data, CubeLut lut, ColorSpaceDef output)
    {
        PrintLuts.RequireCineon(lut);
        // Into the cube's own primaries. Rec709 shares sRGB's, so for the common case this is the
        // same matrix the pass-through path applies — what differs is what happens after it.
        OutputRender.Convert(data, Working, LutOutput, GamutMapping.Clip);

        switch (lut.InputEncoding)
        {
            case LutInputEncoding.Cineon:
                LogEncoding.ToCineon(data);
                break;
            default:
                throw new NotSupportedException($"未支持的 LUT 输入编码：{lut.InputEncoding}");
        }

        lut.Apply(data);

        // Primaries only. Same primaries (sRGB, Rec709) ⇒ nothing to do at all: the cube's values
        // pass through byte-for-byte, which is what keeps an sRGB roll agreeing with a Rec709 one.
        if (output.Red == LutOutput.Red && output.Green == LutOutput.Green
            && output.Blue == LutOutput.Blue && output.White == LutOutput.White)
            return;

        // A real gamut change. Undo the cube's OWN curve to reach linear light, rotate the
        // primaries there, then put the cube's own curve back — not the destination's, which
        // would re-grade the finished render.
        OutputRender.Decode(data, LutOutput);
        OutputRender.Convert(data, LutOutput, output);
        OutputRender.Encode(data, LutOutput);
    }

    /// <summary>
    /// Versioned print-film rendering. LegacyV1 delegates byte-for-byte to the overload above.
    /// ManagedV2 treats the cube result as exact Rec709-encoded RGB and performs one complete CMM
    /// transform into the selected exact profile; it never preserves Rec709 code values while
    /// changing only the profile label.
    /// </summary>
    public static void ToOutputSpaceVia(
        float[] data,
        CubeLut lut,
        ColorSpaceDef output,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
    {
        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
        {
            ToOutputSpaceVia(data, lut, output);
            return;
        }
        if (pipelineVersion is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        ArgumentNullException.ThrowIfNull(colorManagement);
        ToOutputSpaceVia(
            data, lut, new LutContract(lut.InputEncoding, lut.OutputEncoding, pipelineVersion), output, colorManagement);
    }

    /// <summary>
    /// Managed print-film rendering under an explicit contract (D-033): the declared input is
    /// prepared, the cube runs, and its declared SDR output is converted by the CMM into the
    /// exact selected output profile. Never preserves native code values while changing only the
    /// profile label.
    /// </summary>
    public static void ToOutputSpaceVia(
        float[] data,
        CubeLut lut,
        LutContract contract,
        ColorSpaceDef output,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(lut);
        PrintLuts.RequireCineon(lut);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (contract.Output == LutOutputEncoding.Unknown)
        {
            throw new NotSupportedException(
                CoreText.F($"胶片 LUT「{lut.Title}」的文件头没有声明输出色彩空间，无法确定它渲染到哪个空间。")
                + CoreText.T("请在「LUT 合同」里声明它的输出（Resolve 生成 LUT 时的输出色彩空间），或改用内置的胶片风格。"));
        }
        if (contract.IsExtendedOutput)
        {
            throw new NotSupportedException(
                CoreText.F($"胶片 LUT「{lut.Title}」渲染到 HDR（Rec2020 PQ），不能用于 SDR 目标。"));
        }

        // Render only into the cube's declared native output. The legacy overload's manual
        // primaries-only exit is intentionally not called here: it creates the hybrid
        // target-primaries/Rec709-TRC encoding that ManagedV2 exists to remove.
        if (contract.InputSpace == LutInputSpace.PrintingDensity)
            LogEncoding.ToCineonDi(data);
        else
            EncodeLutInput(data, contract.Input);
        lut.Apply(data);

        ConvertPrintLutNativeOutput(data, NativeSpaceOf(contract.Output), output, colorManagement);
    }

    /// <summary>
    /// Converts pixels already rendered into the print cube's native Rec709 encoding to the exact
    /// selected profile before target-space Stage 2. The source array is replaced only after
    /// transform creation and application both succeed.
    /// </summary>
    internal static void ConvertPrintLutNativeOutput(
        float[] data,
        ColorSpaceDef output,
        IColorManagementEngine colorManagement) =>
        ConvertPrintLutNativeOutput(data, ColorSpaces.Rec709, output, colorManagement);

    /// <summary>
    /// Converts pixels already rendered into the cube's declared native encoding
    /// (<paramref name="native"/>, from <see cref="NativeSpaceOf"/>) to the exact selected
    /// profile before target-space Stage 2. The source array is replaced only after transform
    /// creation and application both succeed.
    /// </summary>
    internal static void ConvertPrintLutNativeOutput(
        float[] data,
        ColorSpaceDef native,
        ColorSpaceDef output,
        IColorManagementEngine colorManagement)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(colorManagement);
        if (data.Length % 3 != 0)
            throw new ArgumentException("Print-LUT RGB data length must be divisible by three.", nameof(data));

        ColorProfileRef nativeProfile = BuiltInColorProfiles.For(native, ProfileRole.Input);
        ColorProfileRef outputProfile = BuiltInColorProfiles.For(output, ProfileRole.Output);
        if (nativeProfile.Identity == outputProfile.Identity)
            return;

        var request = new ColorTransformRequest(
            nativeProfile,
            outputProfile,
            TransformPurpose.PrintLutOutput,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            adaptationState: 1.0);
        float[] converted = new float[data.Length];

        try
        {
            using (IColorTransformLease transform = colorManagement.Lease(request))
                transform.Apply(data, converted, data.Length / 3);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            throw new ColorManagementException(
                $"Managed print-LUT output conversion failed ({nativeProfile.Identity} -> " +
                $"{outputProfile.Identity}, output={output.Name}); the native pixels were left unchanged.",
                ex);
        }

        converted.CopyTo(data, 0);
    }

}
