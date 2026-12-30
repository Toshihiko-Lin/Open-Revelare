namespace OpenRevelare.Core;

/// <summary>
/// DiV3 negatives enter with light scaling complete. Levels, soft contrast, joint zones,
/// curves, color balance, saturation and vibrance run on the active workflow's display controls.
/// Frozen Stage 2 (SceneBase) op-chain — port of negative/levels.py, run in the order
/// pipeline.py::_run_stage2 uses:
///   WB → exposure → levels → contrast → highlights/shadows → curves → saturation.
///
/// Stage 2 runs in the roll's OUTPUT space, after the Cineon step-4 conversion, because that is
/// what its operations mean: contrast pivots on 0.5 as mid-grey, levels' endpoints are 0 and 1,
/// curve control points are authored on a bounded perceptual ramp. None of that is true in the
/// scene-linear working space. The output space is therefore threaded in rather than assumed —
/// luminance weights and the exit curve both come from it.
///
/// ONE FUSED PASS, not seven. Every op here is pointwise — none of them reads a
/// neighbouring pixel — so running them as seven separate <c>Parallel.For</c> sweeps was
/// seven full round-trips through the frame for arithmetic that could ride along in one.
/// At 24 MP each sweep moves 288 MB, so the chain was pushing ~4 GB through memory to do
/// perhaps a dozen flops per pixel; it was bandwidth-bound, not compute-bound. Fusing is
/// exactly equivalent pixel-for-pixel (verified bit-identical) because the per-pixel
/// expression order is unchanged — only the loop nesting is.
///
/// The per-op enable flags are hoisted out of the loop, so the branches inside are
/// perfectly predicted and cost nothing next to the memory traffic they save.
/// </summary>
public static class Stage2
{
    /// <summary>
    /// Companding for the tone-curve step. Curves are authored against a perceptual ramp — a
    /// control point at 0.5 should sit at mid-grey, not at half the linear light — so the data is
    /// encoded before sampling and decoded after.
    ///
    /// This is an output-space property in principle, but 2.2 is deliberately kept as a plain
    /// constant rather than derived: it defines what the user's saved curve points MEAN. Deriving
    /// it would silently reinterpret every stored curve whenever the output space changed — and
    /// that space is now a per-roll setting the user can switch at will, so a derived value would
    /// move the curve under them on every switch. It stays 2.2 and curves keep their meaning.
    /// </summary>
    private const float Gamma = 2.2f, InvGamma = 1.0f / 2.2f;

    /// <summary>
    /// Run the whole Stage-2 chain over <paramref name="d"/> in one pass.
    ///
    /// The original operations retain the order used by pipeline.py::_run_stage2,
    /// with each op's original expression reproduced verbatim (same float narrowing, same
    /// clamps, same guard conditions) — that is what makes the fused result bit-identical to
    /// running them one after another over the whole frame.
    /// </summary>
    /// <param name="output">The space Stage 2 runs in — the roll's step-4 target. Luminance
    /// weights and the encoding curve both come from it.</param>
    /// <param name="encodeExit">Also apply <paramref name="output"/>'s TRC as the final per-pixel
    /// step. It rides along here rather than as its own sweep for the same reason the adjustments do
    /// — it is pointwise, and a separate pass over a 24 MP frame is another 288 MB of traffic for
    /// one table lookup per sample. Note this still runs when every op above is disabled.</param>
    public static void ApplyChain(float[] d, FrameParams cal, ColorSpaceDef output,
                                  bool encodeExit = false)
    {
        // This route is frozen for legacy projects. In particular, its display-referred wrapper
        // historically fed already encoded values back through the old curve companding path.
        // ManagedV2 uses ApplyManagedAfterTargetEncoding below, which states that boundary
        // explicitly and does not apply the private curve gamma a second time.
        if (cal.DisplayReferredStage2)
        {
            ApplyDisplayReferred(d, cal, output);
            return;
        }

        ApplyOperationChain(d, cal, output, encodeExit, curvesAlreadyEncoded: false, lightAlreadyApplied: false,
                            preserveColourHeadroom: false);
    }

    /// <param name="rangeTop">The encoded value the RANGE-DEFINED ops span up to: 1 on an SDR
    /// target, and on an extended target the encoded headroom (D-036). Highlights/shadows and the
    /// curves are defined over <c>[0, rangeTop]</c> — that is what lets the highlights slider reach
    /// the highlights above SDR white. Levels and contrast are NOT: they are anchored to SDR white
    /// whatever the range, so the picture below diffuse white is graded as it is in SDR. Above 1
    /// the chain also refuses to turn a non-negative component negative (see the loop).</param>
    private static void ApplyOperationChain(
        float[] d,
        FrameParams cal,
        ColorSpaceDef output,
        bool encodeExit,
        bool curvesAlreadyEncoded,
        bool lightAlreadyApplied,
        float rangeTop = 1f,
        bool preserveColourHeadroom = true,
        ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        if (!float.IsFinite(rangeTop) || rangeTop < 1f)
            throw new ArgumentOutOfRangeException(nameof(rangeTop), rangeTop, "The range top must be finite and at least 1.");
        // On an extended target the affine ops must not manufacture out-of-gamut colour. In SDR
        // the final clamp floors whatever they push below zero; here nothing below is clamped
        // (D-005 keeps the carrier's real out-of-gamut negatives), so the floor is applied at
        // the op, and only to a component that ARRIVED non-negative — a D-005 negative passes
        // through the affine as it always did. Never taken on an SDR target: rangeTop is 1 and
        // every SDR result stays bit-identical.
        bool extended = rangeTop > 1f;
        static float KeepSign(float before, float after) => before >= 0f && after < 0f ? 0f : after;

        Stage2Luma luma = Stage2Luma.For(output);

        bool di = version == ColorPipelineVersion.DiV3 && !cal.IsPositiveFilm;
        Stage2OpPlan plan = Stage2OpPlan.From(cal, version, lightAlreadyApplied);
        var vibrance = plan.Vibrance == 0 ? null : new OkLabVibrance(output, extended, plan.Vibrance);
        Stage2LightScaling light = plan.LightScaling;

        if (!plan.HasAnyOp)
        {
            if (encodeExit) OutputRender.Encode(d, output);
            return;
        }

        // With vibrance alone, avoid testing every other operation on every pixel.
        if (vibrance is not null && !encodeExit && !light.HasAny && !plan.DoLevels && !plan.DoContrast
            && !plan.DoHighlightsShadows && !plan.DoCurves && !plan.DoColorBalance && !plan.DoSaturation)
        {
            ParallelSweep.OverPixels(d.Length / 3, (from, to) => vibrance.ApplyRange(d, from, to));
            return;
        }

        // The LUT fast path only exists for the piecewise sRGB/P3 curve. Every other space is a
        // power curve, applied as a separate sweep after the chain — one extra pass over the
        // frame, which is the honest cost of not having a table for it.
        bool lutExit = encodeExit && UsesSrgbCurve(output);
        float[]? srgbLut = lutExit ? Srgb.ForwardLut : null;

        ParallelSweep.OverPixels(d.Length / 3, (from, to) =>
        {
            for (int b = from; b < to; b += 3)
            {
                float r = d[b], g = d[b + 1], bl = d[b + 2];

                // 1 — white balance gains
                if (light.DoWhiteBalance) { r *= light.Wb0; g *= light.Wb1; bl *= light.Wb2; }

                // 2 — exposure (clamps negatives, as the standalone op did)
                if (light.DoExposure)
                {
                    r *= light.ExposureGain; g *= light.ExposureGain; bl *= light.ExposureGain;
                    if (r < 0.0f) r = 0.0f;
                    if (g < 0.0f) g = 0.0f;
                    if (bl < 0.0f) bl = 0.0f;
                }

                // 3 — levels. Black and white are SDR's 0 and 1 on every target: the affine
                // continues above 1 on an extended range, so the white slider still moves the
                // HDR highlights, but it does not re-anchor to the headroom (D-036).
                if (plan.DoLevels)
                {
                    if (extended)
                    {
                        r = KeepSign(r, (r - plan.Black) * plan.LevelsScale);
                        g = KeepSign(g, (g - plan.Black) * plan.LevelsScale);
                        bl = KeepSign(bl, (bl - plan.Black) * plan.LevelsScale);
                    }
                    else
                    {
                        r = (r - plan.Black) * plan.LevelsScale;
                        g = (g - plan.Black) * plan.LevelsScale;
                        bl = (bl - plan.Black) * plan.LevelsScale;
                    }
                }

                // 4 — contrast about 0.5 — SDR's encoded mid-grey on every target. Pivoting on the
                // midpoint of an HDR range instead put the pivot at diffuse white, and then every
                // tone below it (all of the picture) was pushed down per channel: at +0.3 a dark
                // 0.15/0.12/0.10 became 0.07/0.03/0.008, red nine times blue, which is the
                // red/blue blow-out D-032 was seen to produce on an HDR panel. Anchored at SDR
                // mid-grey the shadows and mid-tones grade exactly as in SDR (D-036).
                if (plan.DoContrast)
                {
                    if (di)
                    {
                        r = SoftContrast(r, plan.SoftContrastAmount);
                        g = SoftContrast(g, plan.SoftContrastAmount);
                        bl = SoftContrast(bl, plan.SoftContrastAmount);
                    }
                    else if (extended)
                    {
                        r = KeepSign(r, (r - 0.5f) * plan.ContrastGain + 0.5f);
                        g = KeepSign(g, (g - 0.5f) * plan.ContrastGain + 0.5f);
                        bl = KeepSign(bl, (bl - 0.5f) * plan.ContrastGain + 0.5f);
                    }
                    else
                    {
                        r = (r - 0.5f) * plan.ContrastGain + 0.5f;
                        g = (g - 0.5f) * plan.ContrastGain + 0.5f;
                        bl = (bl - 0.5f) * plan.ContrastGain + 0.5f;
                    }
                }

                // 5 — highlights / shadows (luma-driven, hue preserving). Defined over
                // [0, rangeTop]: on an SDR target that is [0,1] and this is the original op, on an
                // extended target the top is the encoded headroom, so the highlights slider
                // reaches the highlights above SDR white (the reason D-032 gave the ops a range).
                if (plan.DoHighlightsShadows)
                {
                    float lum = luma.Of(r, g, bl);
                    float lumaC = lum < 0.0f ? 0.0f : (lum > rangeTop ? rangeTop : lum);
                    float outv = lumaC / rangeTop;
                    if (di)
                        outv = JointZones(outv, plan.Shadows, plan.Highlights);
                    else if (plan.Shadows != 0.0f)
                    {
                        float c = Math.Clamp(outv, 0.0f, 1.0f);
                        outv = (1.0f - plan.ShadowAmount) * outv
                             + plan.ShadowAmount * (float)Math.Pow(c, plan.ShadowGamma);
                    }
                    if (!di && plan.Highlights != 0.0f)
                    {
                        float c = Math.Clamp(outv, 0.0f, 1.0f);
                        outv = (1.0f - plan.HighlightAmount) * outv
                             + plan.HighlightAmount * (1.0f - (float)Math.Pow(1.0f - c, plan.HighlightGamma));
                    }
                    float scale = lumaC > 1e-6f ? outv * rangeTop / Math.Max(lumaC, 1e-6f) : 1.0f;

                    // Keep the intermediate colour RAW-like, but do not let a shadow lift
                    // overflow one component and rely on the final per-channel clamp.  That
                    // would change the channel ratios (and therefore hue/saturation).  Limit
                    // the whole colour by its largest non-negative component instead, leaving
                    // the operation's hue-preserving contract intact.  Extended targets use
                    // their actual headroom; SDR uses the display white at 1.
                    if (preserveColourHeadroom)
                    {
                        float maxComponent = Math.Max(r, Math.Max(g, bl));
                        if (float.IsFinite(maxComponent) && maxComponent > 0.0f)
                            scale = Math.Min(scale, rangeTop / maxComponent);
                    }
                    r *= scale; g *= scale; bl *= scale;
                }

                // 6 — tone curves. Legacy enters a private gamma-2.2 domain; ManagedV2 enters
                // with curvesAlreadyEncoded because its values are already target-profile encoded.
                //
                // Values outside [0,1] are carried THROUGH rather than truncated. The curve is only
                // defined on [0,1], so out-of-range samples keep their original value and rejoin
                // afterwards; clamping them here (as this did) destroyed exactly the headroom a
                // wider working space exists to provide — an ACEScg red lands at 1.23 in sRGB terms,
                // and truncating it before the curve throws that away permanently.
                //
                // On an extended target the curve's [0,1] is the roll's [0, rangeTop]: its right
                // end is the HDR peak, as D-032 defined it, so a pulled top point reaches the
                // highlights above SDR white. On SDR rangeTop is 1 and this is the original op.
                //
                // Negatives are still floored: Pow of a negative base is NaN, and a negative here
                // means the colour left the gamut entirely, which the output stage handles.
                if (plan.DoCurves)
                {
                    float rn = r / rangeTop, gn = g / rangeTop, bn = bl / rangeTop;
                    float kr = rn > 1.0f ? r : 0.0f, kg = gn > 1.0f ? g : 0.0f, kb = bn > 1.0f ? bl : 0.0f;
                    float cr = curvesAlreadyEncoded
                        ? Math.Clamp(rn, 0.0f, 1.0f)
                        : (float)Math.Pow(Math.Clamp(rn, 0.0f, 1.0f), InvGamma);
                    float cg = curvesAlreadyEncoded
                        ? Math.Clamp(gn, 0.0f, 1.0f)
                        : (float)Math.Pow(Math.Clamp(gn, 0.0f, 1.0f), InvGamma);
                    float cb = curvesAlreadyEncoded
                        ? Math.Clamp(bn, 0.0f, 1.0f)
                        : (float)Math.Pow(Math.Clamp(bn, 0.0f, 1.0f), InvGamma);

                    if (plan.LutM != null)
                    {
                        if (plan.PreserveHue)
                        {
                            float lum = luma.Of(cr, cg, cb);
                            float lumaOut = Stage2CurveLut.Sample(plan.LutM, lum);
                            float scale = lum > 1e-6f ? lumaOut / Math.Max(lum, 1e-6f) : 1.0f;
                            cr = Math.Clamp(cr * scale, 0.0f, 1.0f);
                            cg = Math.Clamp(cg * scale, 0.0f, 1.0f);
                            cb = Math.Clamp(cb * scale, 0.0f, 1.0f);
                        }
                        else
                        {
                            cr = Stage2CurveLut.Sample(plan.LutM, cr);
                            cg = Stage2CurveLut.Sample(plan.LutM, cg);
                            cb = Stage2CurveLut.Sample(plan.LutM, cb);
                        }
                    }
                    if (plan.LutR != null) cr = Stage2CurveLut.Sample(plan.LutR, cr);
                    if (plan.LutG != null) cg = Stage2CurveLut.Sample(plan.LutG, cg);
                    if (plan.LutB != null) cb = Stage2CurveLut.Sample(plan.LutB, cb);

                    // Restore anything that was above the top on the way in: the curve had nothing
                    // to say about it, so it passes through untouched rather than being flattened.
                    // The legacy (private-gamma) branch only ever runs on an SDR range, so only the
                    // encoded branch scales back up.
                    r = di && extended && rn < 0 ? r : kr > 0.0f ? kr : curvesAlreadyEncoded
                        ? Math.Max(cr, 0.0f) * rangeTop
                        : Math.Max((float)Math.Pow(cr, Gamma), 0.0f);
                    g = di && extended && gn < 0 ? g : kg > 0.0f ? kg : curvesAlreadyEncoded
                        ? Math.Max(cg, 0.0f) * rangeTop
                        : Math.Max((float)Math.Pow(cg, Gamma), 0.0f);
                    bl = di && extended && bn < 0 ? bl : kb > 0.0f ? kb : curvesAlreadyEncoded
                        ? Math.Max(cb, 0.0f) * rangeTop
                        : Math.Max((float)Math.Pow(cb, Gamma), 0.0f);
                }

                // Grade the curved output before saturation and vibrance.
                if (plan.DoColorBalance)
                    ApplyColorBalance(ref r, ref g, ref bl, in plan, luma, rangeTop);

                // 7 — saturation
                if (plan.DoSaturation)
                {
                    float lum = luma.Of(r, g, bl);
                    r = lum + (r - lum) * plan.SaturationFactor;
                    g = lum + (g - lum) * plan.SaturationFactor;
                    bl = lum + (bl - lum) * plan.SaturationFactor;
                }

                vibrance?.Apply(ref r, ref g, ref bl);

                // 8 — output TRC (same shared table Srgb.ApplyForwardInPlace uses), when the
                // destination is one of the piecewise-curve spaces. Others fall to the sweep below.
                if (srgbLut != null)
                {
                    r = srgbLut[Srgb.LutIndex(r)];
                    g = srgbLut[Srgb.LutIndex(g)];
                    bl = srgbLut[Srgb.LutIndex(bl)];
                }

                d[b] = r; d[b + 1] = g; d[b + 2] = bl;
            }
        });

        // Power-curve spaces: the exit TRC could not ride along in the fused loop, so it runs here.
        if (encodeExit && !lutExit) OutputRender.Encode(d, output);
    }

    private static void ApplyColorBalance(ref float r, ref float g, ref float b,
        in Stage2OpPlan plan, Stage2Luma luma, float rangeTop)
    {
        static float SmoothStep(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        // Only the masks are bounded by paper white. Preserve the extended carrier.
        float y = Math.Clamp(luma.Of(r, g, b), 0f, 1f);
        if (y is 0f or 1f) return;
        float s = SmoothStep((.55f - y) / .55f), h = SmoothStep((y - .45f) / .55f);
        var shift = plan.BalanceShadows * (s * s)
                  + plan.BalanceMidtones * (4f * y * (1f - y))
                  + plan.BalanceHighlights * (h * h);
        // The outer masks peak at the endpoints. Ease them back to neutral there
        // so that even low-luma blue shifts approach paper white continuously.
        shift *= SmoothStep(Math.Min(y, 1f - y) / .14f);

        // Yellow versus blue and magenta versus green, projected onto constant luma.
        float dr = .5f * (shift.X + shift.Y), dg = .25f * shift.X - .5f * shift.Y, db = .5f * (shift.Y - shift.X);
        float delta = luma.Of(dr, dg, db);
        dr -= delta; dg -= delta; db -= delta;

        // Limit the whole shift at gamut edges instead of clipping individual channels.
        static float Room(float channel, float change, float top) =>
            change < -channel && change < 0 ? Math.Max(0, -channel / change) :
            change > top - channel && change > 0 ? Math.Max(0, (top - channel) / change) : 1f;
        float amount = Math.Min(Room(r, dr, rangeTop), Math.Min(Room(g, dg, rangeTop), Room(b, db, rangeTop)));
        r += dr * amount; g += dg * amount; b += db * amount;
    }

    // The linear extensions match the cubic's value and derivative at black and white.
    internal static float SoftContrast(float x, float a) =>
        x < 0 ? (1 - a) * x : x > 1 ? 1 + (1 - a) * (x - 1) : x + a * x * (1 - x) * (2 * x - 1);

    internal static float JointZones(float t, float shadows, float highlights)
    {
        static float Smoothstep(float start, float end, float x)
        {
            float u = Math.Clamp((x - start) / (end - start), 0, 1);
            return u * u * (3 - 2 * u);
        }
        float shadow = Math.Clamp(shadows, -1, 1) * (1 - Smoothstep(0, .7f, t));
        float highlight = Math.Clamp(highlights, -1, 1) * Smoothstep(.3f, 1, t);
        return Math.Clamp(t + .85f * (t * (1 - t)) * (shadow + highlight), 0, 1);
    }

    /// <summary>
    /// Whether <paramref name="space"/> encodes with sRGB's piecewise curve — the one curve we
    /// hold a LUT for. Display P3 shares it exactly; everything else is a pure power curve.
    /// </summary>
    private static bool UsesSrgbCurve(ColorSpaceDef space) =>
        space.Name.Equals("sRGB", StringComparison.OrdinalIgnoreCase)
     || space.Name.Equals("DisplayP3", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the roll asks for any Stage 2 operation whose definition is display-referred —
    /// levels, contrast, highlights/shadows, curves or saturation.
    ///
    /// <para>
    /// These are not merely "tuned for" a display range, they are DEFINED against one: contrast
    /// pivots about 0.5, levels map a black and white point onto <c>[0,1]</c>, the curves are
    /// lookups indexed by a normalised value. Handing them scene-referred data with highlights
    /// at 6.0 does not produce a slightly different picture, it produces a meaningless one.
    /// </para>
    ///
    /// <para>
    /// An extended-range render therefore gives them a range to be defined against: SDR's own,
    /// continued above white, with the span-defined ops told where the roll's headroom is
    /// (D-032 superseding D-023's refusal, amended by D-036). See
    /// <see cref="ApplyManagedToExtendedTarget"/>.
    /// </para>
    /// </summary>
    public static bool HasDisplayReferredAdjustments(FrameParams cal) =>
        HasDisplayReferredAdjustments(cal, ColorPipelineVersion.ManagedV2);

    public static bool HasDisplayReferredAdjustments(FrameParams cal, ColorPipelineVersion version)
    {
        ArgumentNullException.ThrowIfNull(cal);
        var display = EffectiveFrameParameters.Display(cal, version);
        var finish = display.Finish;
        if (display.Vibrance != 0 || Stage2OpPlan.UsesColorBalance(cal, version)) return true;
        if ((finish.BlackPoint != 0.0 || finish.WhitePoint != 1.0) && finish.BlackPoint < finish.WhitePoint) return true;
        if (display.Contrast != 0.0 || finish.Highlights != 0.0 || finish.Shadows != 0.0 || finish.Saturation != 0.0) return true;
        bool ends = finish.CurveHasEndpoints;
        if (Stage2CurveLut.HasValidCurve(finish.CurvePointsM, ends)) return true;
        if (display.SkipChannelCurves) return false;
        return Stage2CurveLut.HasValidCurve(finish.CurvePointsR, ends)
            || Stage2CurveLut.HasValidCurve(finish.CurvePointsG, ends)
            || Stage2CurveLut.HasValidCurve(finish.CurvePointsB, ends);
    }

    /// <summary>
    /// Stage 2 for a scene-referred extended render: white balance and exposure in linear light,
    /// then the perceptual ops in SDR's encoding continued above white, with the span-defined
    /// ops reaching the roll's headroom (D-032 / D-036).
    ///
    /// <para>
    /// WHITE BALANCE AND EXPOSURE SURVIVE THE MOVE BECAUSE THEY ARE MULTIPLICATIVE IN LINEAR
    /// LIGHT. The managed display-referred form already decodes to linear, multiplies, and
    /// re-encodes; here the data is linear to begin with, so the decode and encode are simply
    /// absent rather than skipped. The result is the same operation on the same quantity.
    /// </para>
    ///
    /// <para>
    /// THE PERCEPTUAL FIVE ARE DEFINED AGAINST A RANGE, SO THEY ARE GIVEN ONE — BUT NOT ALL THE
    /// SAME ONE (D-036, amending D-032). They mean nothing on unbounded linear light (the reason
    /// D-023 refused them), but the extended target is not unbounded: it has a headroom. D-032
    /// normalised the whole carrier by that headroom and ran the five unchanged, so that a
    /// curve's right end was the HDR peak and the highlights slider reached above SDR white.
    /// On a real HDR panel that put contrast's pivot at diffuse white instead of mid-grey, and
    /// every tone below it — the whole picture — was pushed down per channel into saturated red
    /// and blue. So the range is now handed to the ops that are defined by their span
    /// (highlights/shadows, curves: <c>[0, encoded headroom]</c>, as under D-032) while the ops
    /// that are defined by an anchor (contrast about mid-grey, levels between black and white)
    /// keep SDR's anchor and simply continue above white. The carrier is encoded with diffuse
    /// white at 1 — the SDR encoding, continued — by the same sRGB curve the SDR ops run under.
    /// </para>
    ///
    /// <para>
    /// WHAT THAT BUYS AND WHAT IT STILL COSTS. Contrast, levels and saturation now grade the
    /// SDR range of an extended render exactly as they grade the SDR rendition (D-031).
    /// Highlights/shadows and the curves are still defined over the roll's range, so for those
    /// two the same parameters still give a different SDR-range picture on the two targets, and
    /// the gain map carries the difference — the cost D-032 stated, kept for the two ops whose
    /// reach above white was the point.
    /// </para>
    ///
    /// <para>
    /// NEGATIVES ARE NOT CLAMPED, unlike the display-referred form. There a negative component
    /// could only be an out-of-range artefact of the destination encoding; here it is a colour
    /// outside the target's primaries, which the extended carrier represents exactly and which
    /// D-005 keeps on purpose. The encoding is therefore sign-mirrored so those components pass
    /// through the affine ops intact. What the affine ops may NOT do is create one: a component
    /// that arrived non-negative and would leave negative is floored at zero, which is what the
    /// SDR path's final clamp did for it. Two ops floor everything by their own definition — the
    /// curve step cannot sample a negative and highlights/shadows work on a clamped luma —
    /// exactly as they do in SDR. Values above the headroom are not clamped here either: the
    /// caller's <see cref="HighlightRolloff.BoundAbove"/> is the single place that enforces the
    /// ceiling.
    /// </para>
    /// </summary>
    /// <param name="headroom">The target's highlight headroom in units of diffuse white — the
    /// top of the range the perceptual ops are defined against.</param>
    internal static void ApplyManagedToExtendedTarget(float[] d, FrameParams cal, float headroom,
        ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(cal);
        if (!float.IsFinite(headroom) || headroom <= 0.0f)
            throw new ArgumentOutOfRangeException(nameof(headroom), headroom, "Headroom must be finite and positive.");

        // Slides apply viewing exposure once, in linear light before the output transform.
        Stage2LightScaling light = Stage2LightScaling.From(cal, version);
        if (light.HasAny)
        {
            ParallelSweep.OverPixels(d.Length / 3, (from, to) =>
            {
                for (int index = from; index < to; index += 3)
                {
                    if (light.DoWhiteBalance)
                    {
                        d[index] *= light.Wb0;
                        d[index + 1] *= light.Wb1;
                        d[index + 2] *= light.Wb2;
                    }
                    if (light.DoExposure)
                    {
                        d[index] *= light.ExposureGain;
                        d[index + 1] *= light.ExposureGain;
                        d[index + 2] *= light.ExposureGain;
                    }
                }
            });
        }

        if (!HasDisplayReferredAdjustments(cal, version)) return;

        // Enter the encoded domain the ops are defined in, with diffuse white at 1 — the SDR
        // encoding, continued above white. The curve is sRGB's — the same one the SDR ops see
        // when the roll targets sRGB or Display P3 — applied by the closed form rather than the
        // [0,1] table because the domain here is open at both ends: overshoot above the headroom
        // (exposure is multiplicative and lands first) and negative out-of-gamut components both
        // have to come back out intact. The range-defined ops are told where the roll's top is;
        // the anchored ones never ask (D-036).
        ParallelSweep.Over(d.Length, (from, to) =>
        {
            for (int index = from; index < to; index++)
                d[index] = Srgb.LinearToSrgbExtended(d[index]);
        });

        ApplyOperationChain(
            d,
            cal,
            ColorSpaces.LinearExtendedSrgb,
            encodeExit: false,
            curvesAlreadyEncoded: true, lightAlreadyApplied: true,
            rangeTop: Srgb.LinearToSrgbExtended(headroom),
            preserveColourHeadroom: true, version: version);

        ParallelSweep.Over(d.Length, (from, to) =>
        {
            for (int index = from; index < to; index++)
                d[index] = Srgb.SrgbToLinearExtended(d[index]);
        });
    }

    /// <summary>
    /// ManagedV2 Stage 2 boundary for pixels already encoded by the exact target profile.
    /// White balance and exposure retain their light-scaling semantics through one target
    /// decode/encode round trip. Perceptual controls then operate directly on encoded values;
    /// most importantly, authored curve coordinates are sampled without the legacy private
    /// gamma round trip. The final display-referred result is normalized exactly once here.
    /// </summary>
    internal static void ApplyManagedAfterTargetEncoding(
        float[] d,
        FrameParams cal,
        ColorSpaceDef output,
        ColorPipelineVersion version = ColorPipelineVersion.ManagedV2)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(cal);

        // Slides apply viewing exposure once, in linear light before the output transform.
        Stage2LightScaling light = Stage2LightScaling.From(cal, version);
        if (light.HasAny)
        {
            OutputRender.Decode(d, output);
            ParallelSweep.OverPixels(d.Length / 3, (from, to) =>
            {
                for (int index = from; index < to; index += 3)
                {
                    float red = d[index];
                    float green = d[index + 1];
                    float blue = d[index + 2];
                    if (light.DoWhiteBalance)
                    {
                        red *= light.Wb0;
                        green *= light.Wb1;
                        blue *= light.Wb2;
                    }
                    if (light.DoExposure)
                    {
                        red *= light.ExposureGain;
                        green *= light.ExposureGain;
                        blue *= light.ExposureGain;
                    }
                    d[index] = red < 0.0f ? 0.0f : red;
                    d[index + 1] = green < 0.0f ? 0.0f : green;
                    d[index + 2] = blue < 0.0f ? 0.0f : blue;
                }
            });
            OutputRender.Encode(d, output);
        }

        if (version != ColorPipelineVersion.DiV3 || cal.IsPositiveFilm || HasDisplayReferredAdjustments(cal, version))
        {
            ApplyOperationChain(
                d,
                cal,
                output,
                encodeExit: false,
                curvesAlreadyEncoded: true, lightAlreadyApplied: true,
                // SDR ManagedV2 deliberately keeps the carrier open during all Display operations.
                // The final presentation bound below is the first place that resolves overshoot.
                preserveColourHeadroom: false, version: version);
        }

        ParallelSweep.Over(d.Length, (from, to) =>
        {
            for (int index = from; index < to; index++)
                if (d[index] < 0.0f) d[index] = 0.0f;
        });
        HighlightRolloff.BoundAbove(d, 1.0f);
    }

    /// <summary>
    /// The display-referred chain: step 4 first, then the light-scaling ops around a linear
    /// round trip, then the perceptual operations — all after the render.
    ///
    /// WHY THE SPLIT. Each Stage-2 operation is one of two kinds, and an older chain ran both
    /// kinds in linear light:
    ///
    ///   • White balance and exposure SCALE LIGHT. A gain of 2 means twice the photons, which is
    ///     a multiply in linear and nothing so simple once encoded — measured, linear 0.25×2
    ///     encodes to 0.735, whereas doubling the encoded value clips to 1.0 outright.
    ///   • Levels, contrast, highlights/shadows, curves and saturation are PERCEPTUAL. Contrast
    ///     pivots on 0.5 meaning mid-grey; in linear light 0.5 is 73.5% display brightness, so
    ///     that chain rotated about a point well above mid-grey and crushed the shadows.
    ///
    /// ManagedV2 removes the private gamma the curve step used to apply and undo around itself:
    /// the data is already in the exact target encoding when the curve sees it, so the curve
    /// samples those coordinates directly. LegacyV1 deliberately retains the historical private
    /// round trip so existing project pixels stay bit-compatible.
    ///
    /// STEP 4 COMES FIRST, ahead of every Stage-2 op including the light-scaling pair. Stage 2 is
    /// display-referred by definition, so it belongs after the print-film LUT or the standard
    /// Cineon conversion, never before it. Running white balance and exposure ahead of the render
    /// used to defeat the rendering's black normalisation — a gain lifted the calibrated film base
    /// off code 95 before the encoding could take it to display black — and, more seriously,
    /// rescaled a calibrated signal whose endpoints are measurements. See the body.
    ///
    /// The light-scaling pair keeps its linear semantics by decoding and re-encoding around
    /// itself rather than by running earlier. That is the one op group that pays for a round trip;
    /// everything perceptual is defined in the encoded space and needs no such thing.
    ///
    /// Step 4 converts PRIMARIES as well as applying the transfer curve. That is what makes the
    /// output space a real choice — the ops below run in whatever space the roll targets, so the
    /// on-screen result and the exported file are the same render rather than one being a
    /// simulation of the other.
    /// </summary>
    private static void ApplyDisplayReferred(float[] d, FrameParams cal, ColorSpaceDef output)
    {
        // ── STEP 4: scene-linear working space → output space, primaries AND gamma ────
        // This is the Cineon step 4 proper, and it comes FIRST because everything after it is
        // DEFINED in the output space. Applied unconditionally, not only when the caller's
        // encodeExit is set: the perceptual ops NEED the encoded domain to mean what they say. Under
        // OutputIntent.None the caller never reaches Stage 2 at all, so this cannot encode
        // linear output.
        //
        // Note this converts primaries as well as applying the curve — an earlier version only
        // did the curve, because working and output were the same space by assumption.
        //
        // With a print-film emulation selected, the cube performs the display rendering instead:
        // same entry (scene-linear working space), same exit (display-encoded output space), a
        // stock's response in between. Everything below is unaffected — the perceptual ops need
        // display-encoded data in the output space, and both routes deliver exactly that, which
        // is why this feature adds no Stage-2 controls of its own.
        //
        // WHY THIS MOVED ABOVE WHITE BALANCE AND EXPOSURE. It used to run after them, and that
        // ordering silently defeated the display rendering's black normalisation. The rendering
        // takes code 95 — where calibration pins the film base — to display black, but a gain
        // applied BEFORE the encoding lifts the base off 95 first (LogEncoding.ToCineon clamps at
        // 95, so only gains above 1 show it), and the normalisation then returns a non-zero value.
        // Measured: a neutral frame rendered the base at 0.000, the same frame at +0.5 EV at
        // 0.090, at +1 EV at 0.167. Worse than the cosmetics, a linear-domain gain rescales a
        // CALIBRATED signal — D_min and D_max are measurements pinned to codes 95 and 1032, and
        // multiplying through them makes the calibration mean less than it says.
        //
        // Stage 2 is display-referred by definition: it belongs after the LUT or the standard
        // conversion, not before it.
        ColorPipeline.ToOutputSpaceFor(d, cal);

        // ── Stage A: light-scaling ops, in linear, around the encoded render ──────
        //
        // White balance and exposure SCALE LIGHT: a gain of 2 means twice the photons, which is a
        // multiply in linear and nothing so simple once encoded. Measured, linear 0.25×2 encodes
        // to 0.735, whereas doubling the ENCODED value clips to 1.0 outright — and a mid grey
        // (0.18) goes to 0.923 encoded against 0.634 done properly. So they cannot simply move
        // into the encoded domain along with step 4.
        //
        // They round-trip instead: decode to linear, scale, re-encode. Same round trip
        // ToOutputSpaceVia performs after a cube, for the same reason — the render is finished,
        // but this particular operation is only meaningful in linear light. The cost is one
        // decode/encode pair; the alternative was running the gain before the render, which is
        // what broke the black normalisation above.
        // Slides apply viewing exposure once, in linear light before the output transform.
        Stage2LightScaling light = Stage2LightScaling.From(cal);
        if (light.HasAny)
        {
            OutputRender.Decode(d, output);

            ParallelSweep.OverPixels(d.Length / 3, (from, to) =>
            {
                for (int b = from; b < to; b += 3)
                {
                    float r = d[b], g = d[b + 1], bl = d[b + 2];
                    if (light.DoWhiteBalance) { r *= light.Wb0; g *= light.Wb1; bl *= light.Wb2; }
                    if (light.DoExposure) { r *= light.ExposureGain; g *= light.ExposureGain; bl *= light.ExposureGain; }
                    d[b] = r < 0f ? 0f : r;
                    d[b + 1] = g < 0f ? 0f : g;
                    d[b + 2] = bl < 0f ? 0f : bl;
                }
            });

            OutputRender.Encode(d, output);
        }

        // ── Stage B: output space ────────────────────────────────────────────────
        // Keep legacy curve companding even though these samples are already encoded.
        ApplyOperationChain(d, cal, output, encodeExit: false, curvesAlreadyEncoded: false,
            lightAlreadyApplied: true, preserveColourHeadroom: false);

        // Final clamp. In the old chain the sRGB exit TRC came LAST and quietly bounded
        // everything; here the encoding happens before the perceptual ops, so an op that
        // overshoots has nothing after it. Contrast is the one that does — measured 1.049 on a
        // 0.2 setting, because rotating about mid-grey lifts highlights above white by design.
        // Display-encoded values have no meaning outside [0,1], so this is the correct place to
        // resolve it rather than letting it reach the exporter.
        ParallelSweep.Over(d.Length, (from, to) =>
        {
            for (int i = from; i < to; i++)
                d[i] = d[i] < 0f ? 0f : (d[i] > 1f ? 1f : d[i]);
        });
    }
}
