using OpenRevelare.ColorManagement;

namespace OpenRevelare.Core;

/// <summary>
/// Renders ONE rectangle of a frame at full source resolution — the sharp patch behind
/// pixel-peeping zoom, ported from the Python GUI's ROI path (main_window.py::_HiresWorker +
/// preview_widget's roi blit).
///
/// The preview the GUI normally shows is box-downsampled 6× on a 60 MP frame, so zooming into
/// it magnifies preview pixels and invents no detail. This runs the same pipeline over just the
/// visible slice of the ORIGINAL pixels, so focus, grain and sharpness are real.
///
/// WHY THIS IS NOT "crop the source and call ProcessFrame":
/// four operators in the chain are frame-global, and handed a bare slice each would silently
/// re-centre on it — vignette and distortion are radial about the frame centre, the straighten
/// rotation pivots about it, and the LCC flat field describes the whole frame. They take a
/// <see cref="FrameRegion"/> for exactly this. The remaining geometry (orientation → rotation →
/// crop) is not applied as three passes either: it is composed into ONE inverse map from output
/// pixel to source coordinate, which is both less code and structurally identical to the chain
/// it replaces — one bilinear sample, same taps, same weights.
///
/// NO INTERMEDIATE DOWNSAMPLE (unlike the Python worker, which shrinks the crop to the viewport
/// first). Doing that means running the geometry in a scaled coordinate system, and the
/// half-pixel bookkeeping of "box-downsample by f, then rotate about a centre divided by f" is
/// precisely where this kind of code drifts by a fraction of a pixel against the fit view. Work
/// is bounded instead by <see cref="MaxSourcePixels"/>: the caller only asks for a patch once
/// the visible area is small enough to be cheap, which at normal viewing sizes is the same
/// moment the patch starts being worth rendering. The cost is that between fit and that
/// threshold we keep showing the ordinary preview.
/// </summary>
public static class RegionRender
{
    /// <summary>Normalised rectangle in DISPLAYED (post-geometry) coordinates.</summary>
    public readonly record struct Roi(double X, double Y, double W, double H);

    /// <summary>
    /// Ceiling on source pixels one patch may touch, and therefore also the thing that decides
    /// WHEN a patch is worth asking for: on a 60 MP frame in a 1240x900 viewport it starts
    /// engaging around 3.5x fit (~274% on screen), i.e. once the user is genuinely pixel-peeping.
    /// Below that the ordinary preview keeps standing in.
    ///
    /// Measured on a 12-core desktop: 3.3 MP of source takes ~215 ms, so this ceiling is roughly
    /// half a second — the worst case, not the common one. A typical engaged patch is 1-3 MP.
    /// </summary>
    public const long MaxSourcePixels = 8_000_000;

    /// <summary>Dimensions <see cref="Pipeline.ProcessFrame"/> would output for this frame —
    /// i.e. the coordinate system <see cref="Roi"/> is expressed in.</summary>
    public static (int W, int H) DisplayedSize(int srcW, int srcH, FrameParams cal)
    {
        int w = srcW, h = srcH;
        if ((((cal.QuarterTurns % 4) + 4) % 4) % 2 == 1) (w, h) = (h, w);
        if (cal.CropRect is { } r)
        {
            int x0 = Math.Max(0, (int)Math.Round(r.X * w));
            int y0 = Math.Max(0, (int)Math.Round(r.Y * h));
            int x1 = Math.Min(w, (int)Math.Round((r.X + r.W) * w));
            int y1 = Math.Min(h, (int)Math.Round((r.Y + r.H) * h));
            w = Math.Max(1, x1 - x0);
            h = Math.Max(1, y1 - y0);
        }
        return (w, h);
    }

    /// <summary>
    /// Source pixels a patch would have to touch — the caller's budget check.
    ///
    /// Takes DIMENSIONS, not the buffer, on purpose: the whole point is to answer "is this worth
    /// doing?" before anyone pays for the full-resolution decode that <see cref="Render"/> needs.
    /// The preview cache already knows the source size, so the question is free.
    /// </summary>
    public static long SourcePixelsFor(int srcW, int srcH, FrameParams cal, Roi roi)
    {
        var b = RequiredSourceBounds(srcW, srcH, cal, roi);
        return (long)(b.X1 - b.X0) * (b.Y1 - b.Y0);
    }

    /// <summary>
    /// The source rectangle a patch needs, so a caller can decode ONLY that instead of the whole
    /// frame. Half-open: [X0,X1) × [Y0,Y1).
    /// </summary>
    public static (int X0, int Y0, int X1, int Y1) RequiredSourceBounds(
        int srcW, int srcH, FrameParams cal, Roi roi)
    {
        var (rect, _) = Realise(srcW, srcH, cal, roi);
        return SourceBounds(srcW, srcH, cal, rect);
    }

    /// <summary>
    /// <see cref="RequiredSourceBounds"/> for the NEGATIVE patch.
    ///
    /// IDENTICAL to the positive one, and deliberately so: the negative view now goes through the
    /// SAME geometry chain (orientation → straighten → crop) as the picture it replaces, so the
    /// two are the same rectangle of the same frame and a patch reserves the same source pixels.
    /// Kept as a named entry point because the call site reads better for it, and because the two
    /// were once genuinely different — a caller that still asks for "the negative bounds" gets
    /// the right answer rather than a stale orientation-only box.
    /// </summary>
    public static (int X0, int Y0, int X1, int Y1) RequiredSourceBoundsNegative(
        int srcW, int srcH, FrameParams cal, Roi roi)
        => RequiredSourceBounds(srcW, srcH, cal, roi);

    /// <summary>
    /// Render the patch. Returns the image plus the REALISED rectangle — the request is rounded
    /// to whole displayed pixels, and the caller must blit against what was actually produced,
    /// not what it asked for, or the patch lands fractionally off and shimmers against the
    /// preview underneath.
    /// </summary>
    public static (ImageBuffer Image, Roi Realised) Render(ImageBuffer full, FrameParams cal, Roi roi,
                                                          bool negative = false,
                                                          double[]? negativeWb = null)
    {
        // No negative special case: both paths share the geometry, so both want the same slice.
        var b = RequiredSourceBounds(full.Width, full.Height, cal, roi);
        int sw = b.X1 - b.X0, sh = b.Y1 - b.Y0;
        var slice = new ImageBuffer(sw, sh);
        for (int y = 0; y < sh; y++)
            Array.Copy(full.Data, ((b.Y0 + y) * full.Width + b.X0) * 3, slice.Data, y * sw * 3, sw * 3);
        return RenderFromSlice(slice, b.X0, b.Y0, full.Width, full.Height, cal, roi, negative, negativeWb);
    }

    /// <summary>
    /// Versioned sharp-patch boundary. LegacyV1 delegates to the frozen ImageBuffer overload
    /// above. ManagedV2 carries the characterized working frame through the same regional Stage 1
    /// and geometry, then uses the versioned step-4/CMM boundary followed by target-encoded Stage 2.
    /// The negative viewer is deliberately version-independent and never invokes the CMM.
    /// </summary>
    public static RenderedRegion Render(
        WorkingFrame full,
        FrameParams cal,
        Roi roi,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine? colorManagement,
        bool negative = false,
        double[]? negativeWb = null)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(cal);
        if (pipelineVersion is not (ColorPipelineVersion.LegacyV1 or ColorPipelineVersion.ManagedV2))
            throw new ArgumentOutOfRangeException(
                nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        // The negative is a viewer transform over un-inverted source pixels, not a print/output
        // render. Keep the exact old route and do not even require a CMM instance.
        if (negative)
        {
            var raw = Render(full.Pixels, cal, roi, negative: true, negativeWb: negativeWb);
            return DescribeRegion(raw, cal, pipelineVersion, negative: true);
        }

        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
        {
            var raw = Render(full.Pixels, cal, roi, negative: false, negativeWb: negativeWb);
            return DescribeRegion(raw, cal, pipelineVersion, negative: false);
        }
        ArgumentNullException.ThrowIfNull(colorManagement);

        var bounds = RequiredSourceBounds(full.Pixels.Width, full.Pixels.Height, cal, roi);
        int sliceWidth = bounds.X1 - bounds.X0;
        int sliceHeight = bounds.Y1 - bounds.Y0;
        var slice = new ImageBuffer(sliceWidth, sliceHeight);
        for (int y = 0; y < sliceHeight; y++)
        {
            Array.Copy(
                full.Pixels.Data,
                ((bounds.Y0 + y) * full.Pixels.Width + bounds.X0) * 3,
                slice.Data,
                y * sliceWidth * 3,
                sliceWidth * 3);
        }

        return RenderFromSlice(
            full.WithPixels(slice),
            bounds.X0,
            bounds.Y0,
            full.Pixels.Width,
            full.Pixels.Height,
            cal,
            roi,
            pipelineVersion,
            colorManagement);
    }

    /// <summary>
    /// <inheritdoc cref="Render"/>
    /// </summary>
    /// <param name="source">A slice of the frame that CONTAINS
    /// <see cref="RequiredSourceBounds"/> — it may be larger (a decode with pan margin) but must
    /// not be smaller, or the patch degrades at the border where the operators clamp.</param>
    /// <param name="sourceX0">Slice origin in frame coordinates.</param>
    /// <param name="sourceY0">Slice origin in frame coordinates.</param>
    /// <param name="frameW">Full frame width — what the frame-global operators measure against.</param>
    /// <param name="frameH">Full frame height.</param>
    /// <param name="negative">
    /// Render the UN-INVERTED negative instead of the finished positive — what the film-base
    /// sampling view shows. Takes the SAME geometry (orientation → straighten → crop) as the
    /// positive, so the two are the same rectangle of the same frame; only the photometry differs,
    /// dropping everything from lens corrections through Stage 2 and keeping the step-4 encode.
    /// </param>
    /// <param name="negativeWb">
    /// Green-normalised display white balance for the negative path (<see cref="RawDecode.CameraWhiteBalance"/>),
    /// or null to show the bare UniWB decode. Ignored unless <paramref name="negative"/> is set —
    /// the positive path white-balances in Stage 2, from the user's own temp/tint.
    /// </param>
    public static (ImageBuffer Image, Roi Realised) RenderFromSlice(
        ImageBuffer source, int sourceX0, int sourceY0, int frameW, int frameH,
        FrameParams cal, Roi roi, bool negative = false, double[]? negativeWb = null)
        => RenderFromSlice(source, sourceX0, sourceY0, frameW, frameH, cal, roi, negative,
                           negativeWb, trackFill: !negative && cal.OutputIntent == OutputIntent.Basic, out _);

    /// <summary>
    /// <see cref="RenderFromSlice(ImageBuffer,int,int,int,int,FrameParams,Roi,bool,double[]?)"/>,
    /// optionally reporting which OUTPUT pixels are fill — the regional twin of the tracking
    /// overload of <c>Pipeline.ProcessFrame</c>. The mask is known on the slice; it goes through
    /// the same composed geometry map the picture does, with the map's own corner fill, rather
    /// than through a second copy of its arithmetic. Null when not tracked or when the frame has
    /// neither a sprocket mask nor a rotation.
    /// </summary>
    private static (ImageBuffer Image, Roi Realised) RenderFromSlice(
        ImageBuffer source, int sourceX0, int sourceY0, int frameW, int frameH,
        FrameParams cal, Roi roi, bool negative, double[]? negativeWb,
        bool trackFill, out bool[]? fill)
    {
        fill = null;
        // Same collapse as Pipeline.ProcessFrame, for the same reason: the patch must predict the
        // frame it sits on top of. A colour roll is handed back untouched.
        cal = Monochrome.Collapse(cal);
        var (rect, realised) = Realise(frameW, frameH, cal, roi);
        var b = SourceBounds(frameW, frameH, cal, rect);

        // Narrow the caller's slice to exactly what is needed. Costs one copy and keeps every
        // operator below working on the tight rectangle regardless of how generous the decode was.
        int sw = b.X1 - b.X0, sh = b.Y1 - b.Y0;
        var slice = new ImageBuffer(sw, sh);
        for (int y = 0; y < sh; y++)
        {
            int sy = b.Y0 + y - sourceY0;
            int sx = b.X0 - sourceX0;
            Array.Copy(source.Data, (sy * source.Width + sx) * 3, slice.Data, y * sw * 3, sw * 3);
        }

        // ── The NEGATIVE view: geometry only, no photometry ──────────────────────
        // Everything from here to Stage 2 is what turns film into a picture — lens corrections,
        // the input transform, decouple, the inversion itself. The film-base view exists to show
        // the frame BEFORE any of that, so it skips straight to the geometry map and the step-4
        // encode. What it does NOT skip any more is the geometry: this patch has to land on a
        // preview that is now framed exactly like the positive, and a shortcut here is a patch
        // that jumps when the user zooms in.
        if (negative)
        {
            ImageBuffer negOut = MapGeometry(slice, b.X0, b.Y0, frameW, frameH, cal, rect);
            // The camera's own white balance, for VIEWING ONLY — same gains, same place in the
            // chain (scene-linear, before the encode) as ShowNegativeView. Without it a UniWB
            // negative reads green and the orange film base this view exists to point at does not
            // look orange. The samplers are unaffected: they read the UniWB preview buffer, never
            // these pixels.
            NegativeView.Prepare(negOut.Data, negativeWb ?? (cal.IsPositiveFilm ? cal.PositiveCameraWhiteBalance : null),
                cal.IsPositiveFilm ? cal.PositiveCameraToWorking : cal.NegativeCameraToWorking);
            // A VIEWER transform — primaries + encoding curve, no display rendering. Not step 4:
            // that carries the Cineon encode and CineonToDisplay, both of which describe a
            // CALIBRATED POSITIVE, and this patch is raw un-inverted film that no calibration has
            // normalised. See NegativeView.ToDisplay.
            //
            // Never the roll's print-film emulation either, for the same reason it never was: a
            // print stock characterises how a finished POSITIVE prints. And it must match
            // ShowNegativeView, which composes the whole-frame version the same way — the patch and
            // the preview underneath are one image at two resolutions, so any difference here is a
            // flash the moment the user zooms.
            NegativeView.ToDisplay(negOut.Data, cal.ResolvedOutputSpace);
            return (negOut, realised);
        }

        if (cal.DustEnabled && cal.AutomaticDustMask is { } automatic)
            automatic.Repair(slice, frameW, frameH, b.X0, b.Y0);
        var region = new FrameRegion(b.X0, b.Y0, frameW, frameH);
        bool embedded = cal.EmbeddedLens is { IsUsable: true };
        bool lensfun = !embedded && LensfunCorrections.IsActive(cal);
        if (embedded) slice = EmbeddedLensCorrections.Apply(slice, cal, region);
        else if (lensfun) slice = LensfunCorrections.Apply(slice, cal, region);
        if (cal.DistortionK1 != 0.0)
        {
            // Distortion RESAMPLES, so its output slice is the sub-rect we actually want while
            // its input is the wider box SourceBounds reserved. Both live at the same offset.
            slice = LensCorrections.ApplyDistortion(slice, cal.DistortionK1, region);
        }
        if (cal.LccFlatField != null && !lensfun && !embedded)
            Lcc.Apply(slice.Data, sw, sh, cal.LccFlatField, region);
        if (cal.VignetteAmount != 0.0)
            LensCorrections.ApplyVignette(slice.Data, sw, sh, cal.VignetteAmount, cal.VignetteFalloff, region);
        if (cal.DustEnabled && cal.DustSpots.Count > 0)
            DustRemoval.Apply(slice, cal.DustSpots, frameW, frameH, b.X0, b.Y0);

        bool[]? mask = null;
        if (!cal.IsPositiveFilm && cal.SprocketEnabled && cal.SprocketThreshold is double thr)
            mask = Sprocket.MakeMask(slice.Data, slice.PixelCount, (float)thr);

        if (cal.IsPositiveFilm) PositiveFilmCalibration.Apply(slice.Data, cal);

        // Mirrors Pipeline.ProcessFrame — the preview must predict the export.
        if (InputTransform.ToWorking(cal.InputPrimaries, cal.InputWhitePoint) is double[,] inputM)
            InputTransform.Apply(slice.Data, inputM);

        if (cal.DecoupleMatrix != null && !cal.IsPositiveFilm)
            Decouple.Apply(slice.Data, cal.DecoupleMatrix, cal.DecoupleMode);

        // Mirrors Pipeline.ProcessFrame again: the patch is the same picture at full resolution,
        // so it has to fold the same way or a zoomed-in black-and-white frame would show a
        // differently balanced rectangle over the preview.
        if (cal.Monochrome) Monochrome.FoldInPlace(slice.Data);

        ImageBuffer inverted = cal.IsPositiveFilm ? slice
            : Inversion.Invert(slice, cal, cal.IsPositiveFilm ? null : cal.DecoupleChromaAmp,
                                                cal.IsPositiveFilm ? null : Pipeline.ResolveChromaMatrix(cal));
        if (mask != null) Sprocket.ApplyMask(inverted.Data, mask);

        // ── Geometry: one composed inverse map, output rect → source coordinate ──
        ImageBuffer outImg = MapGeometry(inverted, b.X0, b.Y0, frameW, frameH, cal, rect);

        if (trackFill && (mask != null || cal.Rotation != 0.0))
        {
            var maskImg = new ImageBuffer(sw, sh);
            if (mask != null) Sprocket.ApplyMask(maskImg.Data, mask);
            // MapGeometry writes 1.0 into the corners the rotation uncovers — the same rule
            // Pipeline.MapFillThroughGeometry gets from Geometry.ApplyRotation(fill: 1.0f).
            ImageBuffer mapped = MapGeometry(maskImg, b.X0, b.Y0, frameW, frameH, cal, rect);
            var outFill = new bool[mapped.PixelCount];
            float[] md = mapped.Data;
            ParallelSweep.Over(outFill.Length, (from, to) =>
            {
                for (int p = from; p < to; p++)
                    outFill[p] = md[p * 3] > 0.0f;
            });
            fill = outFill;
        }

        // ── Step 4 + Stage 2 (pointwise; no region dependence) ───────────────────
        if (cal.OutputIntent == OutputIntent.Basic)
        {
            Stage2.ApplyChain(outImg.Data, cal, cal.ResolvedOutputSpace, encodeExit: true);
            if (fill is not null) Sprocket.ApplyMask(outImg.Data, fill);
        }
        return (outImg, realised);
    }

    /// <summary>
    /// Versioned counterpart of <see cref="RenderFromSlice(ImageBuffer,int,int,int,int,FrameParams,Roi,bool,double[]?)"/>.
    /// The supplied working-frame identity survives a region decode; only its pixel storage is the
    /// source slice. LegacyV1 and the negative viewer delegate exactly to the frozen overload.
    /// </summary>
    public static RenderedRegion RenderFromSlice(
        WorkingFrame source,
        int sourceX0,
        int sourceY0,
        int frameW,
        int frameH,
        FrameParams cal,
        Roi roi,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine? colorManagement,
        bool negative = false,
        double[]? negativeWb = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(cal);
        if (pipelineVersion is not (ColorPipelineVersion.LegacyV1 or ColorPipelineVersion.ManagedV2))
            throw new ArgumentOutOfRangeException(
                nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        if (negative)
        {
            var raw = RenderFromSlice(
                source.Pixels,
                sourceX0,
                sourceY0,
                frameW,
                frameH,
                cal,
                roi,
                negative: true,
                negativeWb: negativeWb);
            return DescribeRegion(raw, cal, pipelineVersion, negative: true);
        }

        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
        {
            var raw = RenderFromSlice(
                source.Pixels,
                sourceX0,
                sourceY0,
                frameW,
                frameH,
                cal,
                roi,
                negative: false,
                negativeWb: negativeWb);
            return DescribeRegion(raw, cal, pipelineVersion, negative: false);
        }
        ArgumentNullException.ThrowIfNull(colorManagement);

        var managed = RenderManagedPositiveFromSlice(
            source.Pixels,
            sourceX0,
            sourceY0,
            frameW,
            frameH,
            cal,
            roi,
            colorManagement);
        return DescribeRegion(managed, cal, pipelineVersion, negative: false);
    }

    private static RenderedRegion DescribeRegion(
        (ImageBuffer Image, Roi Realised) raw,
        FrameParams cal,
        ColorPipelineVersion pipelineVersion,
        bool negative)
    {
        RenderedFrame frame = negative
            ? DescribeNegativeViewerPixels(raw.Image, cal, pipelineVersion)
            : Pipeline.DescribeRenderedPixels(raw.Image, cal, pipelineVersion);
        return new RenderedRegion(frame, raw.Realised);
    }

    /// <summary>
    /// Describes pixels produced by <see cref="NegativeView"/>. The whole-frame GUI viewer and
    /// regional sharp patch share this boundary so their transient recipe/profile identity cannot
    /// drift even though the viewer transform is intentionally outside the positive pipeline.
    /// </summary>
    public static RenderedFrame DescribeNegativeViewerPixels(
        ImageBuffer pixels,
        FrameParams cal,
        ColorPipelineVersion pipelineVersion)
    {
        ColorProfileRef output = BuiltInColorProfiles.For(
            cal.ResolvedOutputSpace,
            ProfileRole.Output);
        var encoding = new CharacterizedPixelEncoding(
            output,
            ColorReference.DisplayReferred,
            TransferState.ProfileEncoded,
            NumericRange.Normalized);
        var recipe = new OutputRecipe(
            pipelineVersion,
            output,
            RenderingIntent.RelativeColorimetric,
            blackPointCompensation: false,
            "negative viewer: linear ACEScg -> exact output profile (print LUT ignored)",
            printLutIdentity: string.Empty,
            pixelProfileMismatch: false);
        return new RenderedFrame(
            pixels,
            encoding,
            recipe,
            new RenderFingerprint.Unavailable(FingerprintUnavailableReason.TransientPreview));
    }

    /// <summary>
    /// The managed sharp patch, built on the frozen regional renderer rather than a second copy
    /// of it.
    ///
    /// <para>
    /// Everything up to step 4 — slice narrowing, lens corrections, the sprocket mask, the input
    /// transform, decouple, the inversion and the geometry map — is identical for both pipeline
    /// versions, and only the exit differs. Running the frozen path through its existing
    /// <see cref="OutputIntent.None"/> gate and then taking the managed exit is exactly what
    /// <c>Pipeline.Render</c> does for the whole frame. Re-implementing the operator sequence here
    /// would leave the patch with a private copy that has to be kept in step by hand: add a
    /// Stage 1 operator and forget this file, and the sharp patch silently stops matching the
    /// preview it is composited onto.
    /// </para>
    /// </summary>
    private static (ImageBuffer Image, Roi Realised) RenderManagedPositiveFromSlice(
        ImageBuffer source,
        int sourceX0,
        int sourceY0,
        int frameW,
        int frameH,
        FrameParams cal,
        Roi roi,
        IColorManagementEngine colorManagement)
    {
        // The geometry helpers never read OutputIntent, so the realised ROI is unaffected by the
        // gate being closed here.
        FrameParams scene = cal.Clone();
        scene.OutputIntent = OutputIntent.None;
        OutputTarget target = cal.ResolvedOutputTarget;
        var (pixels, realised) = RenderFromSlice(
            source, sourceX0, sourceY0, frameW, frameH, scene, roi,
            negative: false, negativeWb: null, trackFill: true, out bool[]? fill);

        if (cal.OutputIntent == OutputIntent.Basic)
        {
            // THE SAME TERMINAL AS THE WHOLE FRAME (D-022). The patch is composited over the
            // preview and described with the roll's target, so it has to be rendered to that
            // target too: an HDR roll's patch that took the SDR exit would be sRGB-encoded pixels
            // labelled as the linear extended carrier — the "relabel without converting" failure
            // D-003 exists to prevent — and the highlights would vanish the moment the user
            // zoomed in. Each branch mirrors Pipeline.Render step for step.
            ColorPipeline.ToOutputTargetFor(
                pixels.Data,
                cal,
                target,
                ColorPipelineVersion.ManagedV2,
                colorManagement);
            if (target.IsExtended)
            {
                Stage2.ApplyManagedToExtendedTarget(pixels.Data, cal, target.HighlightHeadroom);
                HighlightRolloff.BoundAbove(pixels.Data, target.HighlightHeadroom);
            }
            else
            {
                Stage2.ApplyManagedAfterTargetEncoding(pixels.Data, cal, target.Space);
            }
            if (fill is not null) Sprocket.ApplyMask(pixels.Data, fill);
        }

        return (pixels, realised);
    }

    // ── request → whole displayed pixels ─────────────────────────────────────────
    private static ((int X0, int Y0, int X1, int Y1) Rect, Roi Realised) Realise(
        int srcW, int srcH, FrameParams cal, Roi roi)
    {
        var (dw, dh) = DisplayedSize(srcW, srcH, cal);
        int x0 = Math.Clamp((int)Math.Floor(roi.X * dw), 0, dw - 1);
        int y0 = Math.Clamp((int)Math.Floor(roi.Y * dh), 0, dh - 1);
        int x1 = Math.Clamp((int)Math.Ceiling((roi.X + roi.W) * dw), x0 + 1, dw);
        int y1 = Math.Clamp((int)Math.Ceiling((roi.Y + roi.H) * dh), y0 + 1, dh);
        return ((x0, y0, x1, y1), new Roi((double)x0 / dw, (double)y0 / dh,
                                          (double)(x1 - x0) / dw, (double)(y1 - y0) / dh));
    }

    // ── which source pixels that output rect needs ───────────────────────────────
    private static (int X0, int Y0, int X1, int Y1) SourceBounds(
        int srcW, int srcH, FrameParams cal, (int X0, int Y0, int X1, int Y1) rect)
    {
        var (ow, oh) = OrientedSize(srcW, srcH, cal);
        var (cx0, cy0) = CropOrigin(ow, oh, cal);

        // Output rect → oriented space. Rotation is affine, so its four corners bound it.
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (px, py) in new[] { (rect.X0, rect.Y0), (rect.X1, rect.Y0),
                                         (rect.X0, rect.Y1), (rect.X1, rect.Y1) })
        {
            var (ox, oy) = RotatedToOriented(px + cx0, py + cy0, ow, oh, cal.Rotation);
            if (ox < minX) minX = ox; if (ox > maxX) maxX = ox;
            if (oy < minY) minY = oy; if (oy > maxY) maxY = oy;
        }
        // Two pixels of slack: one for the bilinear tap, one for floor/ceil.
        minX -= 2; minY -= 2; maxX += 2; maxY += 2;

        // Oriented → source: orientation is a permutation, so a box maps to a box.
        double sx0 = double.MaxValue, sy0 = double.MaxValue, sx1 = double.MinValue, sy1 = double.MinValue;
        foreach (var (ox, oy) in new[] { (minX, minY), (maxX, minY), (minX, maxY), (maxX, maxY) })
        {
            var (px, py) = OrientedToSource(ox, oy, srcW, srcH, cal);
            if (px < sx0) sx0 = px; if (px > sx1) sx1 = px;
            if (py < sy0) sy0 = py; if (py > sy1) sy1 = py;
        }

        if (cal.DustEnabled && cal.DustSpots.Count > 0)
            DustRemoval.ExpandSourceBounds(cal.DustSpots, srcW, srcH, ref sx0, ref sy0, ref sx1, ref sy1);

        // Distortion pulls its samples in from further out; ask it how far.
        if (cal.DistortionK1 != 0.0)
        {
            var d = LensCorrections.DistortionSourceBounds(sx0, sy0, sx1, sy1,
                                                           cal.DistortionK1, srcW, srcH);
            sx0 = Math.Min(sx0, d.X0); sy0 = Math.Min(sy0, d.Y0);
            sx1 = Math.Max(sx1, d.X1); sy1 = Math.Max(sy1, d.Y1);
            sx0 -= 2; sy0 -= 2; sx1 += 2; sy1 += 2;
        }

        if (cal.EmbeddedLens is { IsUsable: true, HasDistortion: true } native)
        {
            var d = EmbeddedLensCorrections.SourceBounds(sx0,sy0,sx1,sy1,native,srcW,srcH);
            sx0 = Math.Min(sx0,d.X0)-2; sy0 = Math.Min(sy0,d.Y0)-2;
            sx1 = Math.Max(sx1,d.X1)+2; sy1 = Math.Max(sy1,d.Y1)+2;
        }
        if (cal.EmbeddedLens is null && LensfunCorrections.IsActive(cal) && cal.Lensfun!.Distortion is not null)
        {
            var d = LensfunCorrections.SourceBounds(sx0, sy0, sx1, sy1, cal.Lensfun, srcW, srcH);
            sx0 = Math.Min(sx0, d.X0) - 2; sy0 = Math.Min(sy0, d.Y0) - 2;
            sx1 = Math.Max(sx1, d.X1) + 2; sy1 = Math.Max(sy1, d.Y1) + 2;
        }
        if (cal.DustEnabled && cal.AutomaticDustMask is not null)
        {
            int halo = DustMask.RequiredRepairHalo;
            sx0 -= halo; sy0 -= halo;
            sx1 += halo; sy1 += halo;
        }
        int ix0 = Math.Clamp((int)Math.Floor(sx0), 0, srcW - 1);
        int iy0 = Math.Clamp((int)Math.Floor(sy0), 0, srcH - 1);
        int ix1 = Math.Clamp((int)Math.Ceiling(sx1) + 1, ix0 + 1, srcW);
        int iy1 = Math.Clamp((int)Math.Ceiling(sy1) + 1, iy0 + 1, srcH);
        return (ix0, iy0, ix1, iy1);
    }

    /// <summary>Read only the sensor window needed by a band of a straightened crop.
    /// The rotation centre stays fixed across bands. No inversion or display transform.</summary>
    public static WorkingFrame ReadGeometryRows(int width, int height, FrameParams geometry, int y, int rows,
        Func<(double X, double Y, double W, double H), WorkingFrame> read)
    {
        var (w, h) = DisplayedSize(width, height, geometry);
        if (y < 0 || rows <= 0 || y > h - rows) throw new ArgumentOutOfRangeException(nameof(rows));
        var rect = (0, y, w, y + rows);
        var b = SourceBounds(width, height, geometry, rect);
        var slice = read(((double)b.X0 / width, (double)b.Y0 / height,
            (double)(b.X1 - b.X0) / width, (double)(b.Y1 - b.Y0) / height));
        if (slice.Pixels.Width != b.X1 - b.X0 || slice.Pixels.Height != b.Y1 - b.Y0)
            throw new InvalidDataException("The source grid changed while exporting a strip.");
        return slice.WithPixels(MapGeometry(slice.Pixels, b.X0, b.Y0, width, height, geometry, rect));
    }

    // ── the composed geometry map ────────────────────────────────────────────────
    /// <summary>
    /// Produce the output rect by sampling <paramref name="src"/> (a processed source slice at
    /// <paramref name="ofsX"/>,<paramref name="ofsY"/>) through orientation → rotation → crop,
    /// composed. Reproduces <see cref="Geometry.ApplyRotation"/>'s arithmetic exactly, including
    /// its scipy-derived edge rules, so the patch matches the full-frame render tap for tap.
    /// </summary>
    private static ImageBuffer MapGeometry(ImageBuffer src, int ofsX, int ofsY, int srcW, int srcH,
                                           FrameParams cal, (int X0, int Y0, int X1, int Y1) rect)
    {
        var (ow, oh) = OrientedSize(srcW, srcH, cal);
        var (cx0, cy0) = CropOrigin(ow, oh, cal);
        int outW = rect.X1 - rect.X0, outH = rect.Y1 - rect.Y0;
        var dst = new ImageBuffer(outW, outH);
        float[] s = src.Data, d = dst.Data;
        int sw = src.Width, sh = src.Height;
        const float Fill = 1.0f;   // Geometry.ApplyRotation's white corners

        Parallel.For(0, outH, oy =>
        {
            for (int ox = 0; ox < outW; ox++)
            {
                int di = (oy * outW + ox) * 3;
                // displayed → rotated
                double rx = rect.X0 + ox + cx0, ry = rect.Y0 + oy + cy0;
                // rotated → oriented (the rotation's own output→input map)
                var (xi, yi) = RotatedToOriented(rx, ry, ow, oh, cal.Rotation);

                if (cal.Rotation != 0.0 && (xi < 0.0 || xi > ow - 1 || yi < 0.0 || yi > oh - 1))
                {
                    d[di] = Fill; d[di + 1] = Fill; d[di + 2] = Fill;
                    continue;
                }

                // Bilinear in ORIENTED space, matching ApplyRotation's stepback rule.
                int x0 = (int)Math.Floor(xi), y0 = (int)Math.Floor(yi);
                double fx = xi - x0, fy = yi - y0;
                if (cal.Rotation != 0.0)
                {
                    if (x0 >= ow - 1) { x0 = ow - 2; fx = 1.0; }
                    if (y0 >= oh - 1) { y0 = oh - 2; fy = 1.0; }
                }
                else { fx = 0.0; fy = 0.0; }   // integer remap only — no interpolation at all

                for (int c = 0; c < 3; c++)
                {
                    double v00 = SampleOriented(s, sw, sh, ofsX, ofsY, srcW, srcH, cal, x0, y0, c);
                    if (fx == 0.0 && fy == 0.0) { d[di + c] = (float)v00; continue; }
                    double v10 = SampleOriented(s, sw, sh, ofsX, ofsY, srcW, srcH, cal, x0 + 1, y0, c);
                    double v01 = SampleOriented(s, sw, sh, ofsX, ofsY, srcW, srcH, cal, x0, y0 + 1, c);
                    double v11 = SampleOriented(s, sw, sh, ofsX, ofsY, srcW, srcH, cal, x0 + 1, y0 + 1, c);
                    double top = v00 * (1 - fx) + v10 * fx;
                    double bot = v01 * (1 - fx) + v11 * fx;
                    d[di + c] = (float)(top * (1 - fy) + bot * fy);
                }
            }
        });
        return dst;
    }

    /// <summary>One channel of the oriented frame at integer (ox,oy), read out of the source
    /// slice. Clamped to the slice as a guard — a correctly sized slice always contains it.</summary>
    private static double SampleOriented(float[] s, int sw, int sh, int ofsX, int ofsY,
                                         int srcW, int srcH, FrameParams cal, int ox, int oy, int c)
    {
        var (fx, fy) = OrientedToSource(ox, oy, srcW, srcH, cal);
        int px = Math.Clamp((int)Math.Round(fx) - ofsX, 0, sw - 1);
        int py = Math.Clamp((int)Math.Round(fy) - ofsY, 0, sh - 1);
        return s[(py * sw + px) * 3 + c];
    }

    // ── coordinate helpers ───────────────────────────────────────────────────────
    private static (int W, int H) OrientedSize(int srcW, int srcH, FrameParams cal)
        => (((cal.QuarterTurns % 4) + 4) % 4) % 2 == 1 ? (srcH, srcW) : (srcW, srcH);

    private static (int X, int Y) CropOrigin(int ow, int oh, FrameParams cal)
    {
        if (cal.CropRect is not { } r) return (0, 0);
        return (Math.Max(0, (int)Math.Round(r.X * ow)), Math.Max(0, (int)Math.Round(r.Y * oh)));
    }

    /// <summary>The rotation's output→input map — the same expression
    /// <see cref="Geometry.ApplyRotation"/> uses, including the scipy axis-order sign flip.</summary>
    private static (double X, double Y) RotatedToOriented(double xo, double yo, int w, int h, double degrees)
    {
        if (degrees == 0.0) return (xo, yo);
        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        double th = degrees * Math.PI / 180.0;
        double cos = Math.Cos(th), sin = Math.Sin(th);
        double dx = xo - cx, dy = yo - cy;
        return (cx + dx * cos + dy * sin, cy - dx * sin + dy * cos);
    }

    /// <summary>Oriented-frame coordinate → source coordinate: undo flipV, flipH, then the 90°
    /// turns, in reverse of <see cref="Geometry.ApplyOrientation"/>'s order.</summary>
    private static (double X, double Y) OrientedToSource(double x, double y, int srcW, int srcH,
                                                         FrameParams cal)
    {
        int k = ((cal.QuarterTurns % 4) + 4) % 4;
        var (w, h) = OrientedSize(srcW, srcH, cal);   // dims at the oriented end
        if (cal.FlipV) y = h - 1 - y;
        if (cal.FlipH) x = w - 1 - x;
        // Undo each 90° CW turn. Forward was: (x,y) in (w,h) → (h-1-y, x) in (h,w).
        for (int i = 0; i < k; i++)
        {
            double nx = y, ny = w - 1 - x;   // inverse of the above, with (w,h) the CURRENT dims
            x = nx; y = ny;
            (w, h) = (h, w);
        }
        return (x, y);
    }
}

/// <summary>
/// A sharp patch whose pixels cannot be separated from their exact colour meaning, plus the
/// whole-pixel ROI the caller must use when compositing it over the preview.
/// </summary>
public sealed record RenderedRegion
{
    public RenderedFrame Frame { get; }
    public RegionRender.Roi Realised { get; }

    /// <summary>Convenience alias for pixel consumers; colour-aware boundaries should retain
    /// <see cref="Frame"/> alongside it.</summary>
    public ImageBuffer Image => Frame.Pixels;

    public RenderedRegion(RenderedFrame frame, RegionRender.Roi realised)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Frame = frame;
        Realised = realised;
    }
}
