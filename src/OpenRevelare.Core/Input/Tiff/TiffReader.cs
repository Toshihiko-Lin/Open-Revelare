using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;

using IccTransform = OpenRevelare.Core.TiffColorTransform.IccTransform;
using RegionRequest = OpenRevelare.Core.TiffIO.RegionRequest;
using RowStage = OpenRevelare.Core.TiffRegionDecoder.RowStage;
using RowStageFactory = OpenRevelare.Core.TiffRegionDecoder.RowStageFactory;
using RowTransform = OpenRevelare.Core.TiffRegionDecoder.RowTransform;
using SampleWindow = OpenRevelare.Core.TiffRegionDecoder.SampleWindow;

namespace OpenRevelare.Core;

internal static class TiffReader
{
    /// <summary>
    /// M1 typed decode boundary. Pixel math intentionally remains the frozen v1 implementation;
    /// the wrapper preserves the exact embedded profile (or an explicit Uncharacterized reason)
    /// after admission to the working pipeline. M2 replaces the legacy split ICC parser with one
    /// atomic LittleCMS transform.
    /// </summary>
    internal static WorkingFrame LoadWorkingFrame(string path, bool inputIsSrgb)
        => LoadWorkingFrame(path, inputIsSrgb, region: null)[0];

    /// <summary>One frame per window of <paramref name="region"/> (one, the whole frame, when
    /// there is no request); every frame carries the same descriptor and admission.</summary>
    internal static WorkingFrame[] LoadWorkingFrame(string path, bool inputIsSrgb, RegionRequest[]? region)
    {
        string stableId = FrameSourceIds.ForPath(path);
        PixelEncoding original;
        WorkingAdmission admission;
        string decodeRecipe;

        using (Tiff tif = TiffRuntime.OpenInput(path)
            ?? throw new IOException($"could not open TIFF: {path}"))
        {
            int bps = tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt();
            byte[]? embedded = inputIsSrgb ? null : TiffRuntime.ReadIccBytes(tif);
            if (inputIsSrgb)
            {
                var profile = BuiltInColorProfiles.Srgb(ProfileRole.Input);
                original = new CharacterizedPixelEncoding(
                    profile,
                    ColorReference.DisplayReferred,
                    TransferState.ProfileEncoded,
                    bps == 32 ? NumericRange.Extended : NumericRange.Normalized);
                admission = WorkingAdmission.ConvertedFromCharacterized;
                decodeRecipe = "explicit sRGB override -> legacy linear working admission";
            }
            else if (embedded is not null)
            {
                var profile = ColorProfileRef.Create(
                    embedded,
                    $"Embedded TIFF profile ({Path.GetFileName(path)})",
                    ProfileRole.Input,
                    new ProfileSource.Embedded(stableId, "TIFF"));
                original = new CharacterizedPixelEncoding(
                    profile,
                    ColorReference.SceneReferred,
                    TransferState.ProfileEncoded,
                    bps == 32 ? NumericRange.Extended : NumericRange.Normalized);
                admission = WorkingAdmission.LegacyPartialIccTransform;
                decodeRecipe = "v1 split ICC TRC/matrix parser (M2 migration required)";
            }
            else
            {
                FlextightMeta.Settings flextight = FlextightMeta.Read(path);
                bool vendorGamma = flextight.HasEncodingGamma;
                CaptureKind kind = vendorGamma
                    ? CaptureKind.ScannerVendorDeclaredWithoutPrimaries
                    : bps == 8 ? CaptureKind.TiffUntagged8Bit
                    : bps == 16 ? CaptureKind.TiffUntagged16Bit
                    : CaptureKind.Other;
                CompatibilityPolicy policy = vendorGamma || bps == 8
                    ? CompatibilityPolicy.LegacyDecodeSrgbTransferThenTreatAsWorking
                    : CompatibilityPolicy.LegacyTreatNumbersAsWorking;
                original = new UncharacterizedPixelEncoding(
                    kind,
                    stableId,
                    policy,
                    TransferState.Unknown,
                    bps == 32 ? NumericRange.Extended : NumericRange.Normalized);
                admission = WorkingAdmission.LegacyUncharacterizedPassthrough;
                decodeRecipe = vendorGamma
                    ? "vendor gamma decoded; primaries uncharacterized; v1 working passthrough"
                    : bps == 8
                        ? "untagged TIFF8 legacy sRGB-TRC guess; v1 working passthrough"
                        : bps == 16
                            ? "untagged TIFF16 legacy linear guess; v1 working passthrough"
                            : "untagged TIFF32 float legacy linear guess; v1 working passthrough";
            }
        }

        ImageBuffer[] pixels = LoadTiff(path, inputIsSrgb, region);
        var source = new SourceDescriptor(
            stableId,
            Path.GetFileName(path),
            original,
            decodeRecipe);
        return Frames(pixels, WorkingSpaceId.LinearAcesCgV1, admission, source);
    }

    /// <summary>One <see cref="WorkingFrame"/> per window, sharing everything but the pixels.</summary>
    internal static WorkingFrame[] Frames(
        ImageBuffer[] windows,
        WorkingSpaceId space,
        WorkingAdmission admission,
        SourceDescriptor source)
    {
        var frames = new WorkingFrame[windows.Length];
        for (int k = 0; k < windows.Length; k++)
            frames[k] = new WorkingFrame(windows[k], space, admission, source);
        return frames;
    }

    /// <summary>
    /// Compatibility overload for callers that predate the typed TIFF assumption. In ManagedV2,
    /// <c>false</c> means "no explicit override", which resolves through <see cref="TiffInputDetector"/>
    /// rather than guessing from bit depth; a usable embedded ICC still wins outright. LegacyV1
    /// retains the frozen boolean behaviour byte-for-byte.
    /// </summary>
    internal static WorkingFrame LoadWorkingFrame(
        string path,
        bool inputIsSrgb,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
    {
        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
            return LoadWorkingFrame(path, inputIsSrgb);

        return LoadWorkingFrame(
            path,
            inputIsSrgb ? TiffInputAssumption.Srgb : TiffInputAssumption.Unspecified,
            pipelineVersion,
            colorManagement);
    }

    /// <summary>
    /// Versioned TIFF decode boundary. A usable embedded ICC always has priority. ManagedV2 and DiV3 use
    /// <paramref name="inputAssumption"/> only when that profile is absent or unusable, and records
    /// the exact admission in <see cref="SourceDescriptor.DecodeRecipe"/>. The bit-depth policy is
    /// reachable only through <see cref="TiffInputAssumption.LegacyByBitDepthCompatibility"/> for
    /// old/missing-field projects.
    /// </summary>
    internal static WorkingFrame LoadWorkingFrame(
        string path,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement)
    {
        if (!Enum.IsDefined(inputAssumption))
            throw new ArgumentOutOfRangeException(nameof(inputAssumption), inputAssumption, null);
        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
        {
            // Old projects used the bool as a transfer override. Unspecified/compatibility both
            // select the historical per-bit-depth route, preserving their established look.
            return LoadWorkingFrame(path, inputIsSrgb: inputAssumption == TiffInputAssumption.Srgb);
        }
        if (pipelineVersion is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        ArgumentNullException.ThrowIfNull(colorManagement);
        return TiffManagedReader.LoadManagedWorkingFrame(path, inputAssumption, colorManagement, region: null, TransformPrecision.Exact)[0];
    }

    /// <summary>
    /// One window of a TIFF as a typed working frame: what <see cref="LoadWorkingFrame(string, TiffInputAssumption, ColorPipelineVersion, IColorManagementEngine)"/>
    /// followed by <see cref="Geometry.ApplyCrop"/> and <see cref="Resample.Box"/> would return —
    /// the same pixels bit for bit, the same admission, descriptor and decode recipe, the same
    /// source lattice — decoded without the whole frame.
    ///
    /// Every route the whole-frame decode can take (exact embedded ICC, detected tags, explicit
    /// linear/sRGB, vendor gamma, legacy compatibility) is resolved by the SAME code and only the
    /// sample reader differs, so a split scan never takes a partial ICC path here either; see
    /// <see cref="TiffRegionDecoder.ReadWindows"/> for the identity and the memory it buys.
    /// </summary>
    internal static WorkingFrame LoadWorkingRegion(
        string path,
        (double X, double Y, double W, double H) rect,
        int maxEdge,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TransformPrecision precision = TransformPrecision.Exact)
        => LoadWorkingRegions(path, rect, new[] { maxEdge }, inputAssumption, pipelineVersion, colorManagement, precision)[0];

    /// <summary>
    /// <see cref="LoadWorkingRegion"/> at several sizes off ONE pass over the file: element
    /// <c>k</c> is the window boxed to <c>maxEdges[k]</c>. What a caller that wants both an
    /// editor preview and a strip thumbnail of the same frame uses, so the file and its colour
    /// transform are paid for once.
    ///
    /// <paramref name="precision"/> applies to the routes that run a CMM transform (an embedded
    /// or detected profile, the explicit sRGB fallback); the others carry no transform to speed
    /// up. <see cref="TransformPrecision.Preview"/> is for pixels that are looked at and measured,
    /// never for pixels that are written out — see <see cref="TransformPrecision"/>.
    /// </summary>
    internal static WorkingFrame[] LoadWorkingRegions(
        string path,
        (double X, double Y, double W, double H) rect,
        int[] maxEdges,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TransformPrecision precision = TransformPrecision.Exact)
    {
        ArgumentNullException.ThrowIfNull(maxEdges);
        return LoadWorkingRegionBatch(path, new[] { new RegionRequest(rect, maxEdges) },
            inputAssumption, pipelineVersion, colorManagement, precision);
    }

    /// <summary>Decode several independent crops in one streamed pass. Results are flattened
    /// in request order, then edge order. Crops may overlap and use different box factors;
    /// their pixels and colour descriptors match independent region decodes exactly.</summary>
    internal static WorkingFrame[] LoadWorkingRegionBatch(
        string path,
        IReadOnlyList<RegionRequest> requests,
        TiffInputAssumption inputAssumption,
        ColorPipelineVersion pipelineVersion,
        IColorManagementEngine colorManagement,
        TransformPrecision precision = TransformPrecision.Exact)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0) throw new ArgumentException("At least one region is required.", nameof(requests));
        if (!Enum.IsDefined(inputAssumption))
            throw new ArgumentOutOfRangeException(nameof(inputAssumption), inputAssumption, null);
        if (!Enum.IsDefined(precision))
            throw new ArgumentOutOfRangeException(nameof(precision), precision, null);
        var region = new RegionRequest[requests.Count];
        for (int i = 0; i < requests.Count; i++)
        {
            RegionRequest request = requests[i];
            if (request.MaxEdges is not { Length: > 0 })
                throw new ArgumentException("Each region needs at least one preview edge.", nameof(requests));
            region[i] = new RegionRequest(request.Rect, (int[])request.MaxEdges.Clone());
        }
        if (pipelineVersion == ColorPipelineVersion.LegacyV1)
            return LoadWorkingFrame(path, inputIsSrgb: inputAssumption == TiffInputAssumption.Srgb, region);
        if (pipelineVersion is not (ColorPipelineVersion.ManagedV2 or ColorPipelineVersion.DiV3))
            throw new ArgumentOutOfRangeException(nameof(pipelineVersion), pipelineVersion, "Unknown colour pipeline version.");

        ArgumentNullException.ThrowIfNull(colorManagement);
        return TiffManagedReader.LoadManagedWorkingFrame(path, inputAssumption, colorManagement, region, precision);
    }

    /// <summary>Load a TIFF into a linear-light f32 image.</summary>
    internal static ImageBuffer LoadTiff(string path, bool inputIsSrgb) => LoadTiff(path, inputIsSrgb, null)[0];

    /// <summary>Explicit scanner-measurement path. Copies device codes without CMM/TRC or inferred primaries.</summary>
    internal static ImageBuffer LoadScannerMeasurementTiff(string path)
    {
        using Tiff tif = TiffRuntime.OpenInput(path) ?? throw new IOException("Cannot open scanner measurement TIFF.");
        int w = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt(), h = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int bps = tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt();
        int spp = tif.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToInt();
        if (tif.IsTiled() || spp != 3 || bps is not (16 or 32)
            || (Photometric)tif.GetField(TiffTag.PHOTOMETRIC)[0].ToInt() != Photometric.RGB
            || (PlanarConfig)(tif.GetField(TiffTag.PLANARCONFIG)?[0].ToInt() ?? 1) != PlanarConfig.CONTIG
            || (tif.GetField(TiffTag.ORIENTATION)?[0].ToInt() ?? 1) != 1
            || tif.GetField(TiffTag.ICCPROFILE) is not null || tif.GetField(TiffTag.TRANSFERFUNCTION) is not null)
            throw new NotSupportedException("Measurement requires untiled, top-left, 16-bit or float RGB device TIFF without ICC/TRC. Export device data; do not just strip a processed image's profile.");
        bool floating = TiffRuntime.ValidateSampleStorage(tif, bps);
        long pixels = (long)w * h;
        if (w <= 0 || h <= 0 || pixels > Array.MaxLength / 3)
            throw new InvalidOperationException("Scanner measurement image exceeds available memory.");
        long bytes = pixels * 3 * sizeof(float);
        // Available memory can dip briefly on macOS. Reserve headroom for large scans
        // without rejecting small measurement targets that allocate at most 1 MiB.
        const long memoryProbeThreshold = 1L << 20;
        const long decodeHeadroom = 128L << 20;
        if (bytes > memoryProbeThreshold && PhysicalMemory.TryGetAvailableBytes(out long free)
            && bytes + decodeHeadroom > free)
            throw new InvalidOperationException("Scanner measurement image exceeds available memory.");
        float step = floating ? 1f : 1f / 65535f;
        SampleWindow[] windows = SampleWindow.Resolve(w, h, null);
        return TiffRegionDecoder.Buffers(windows, TiffRegionDecoder.ReadWindows(tif, path, spp, bps, step, windows, null), floating ? 0 : step)[0];
    }

    /// <summary>
    /// The frozen v1 decode of one PIXEL rectangle at full resolution — the same pixels the whole
    /// decode holds there, and only those.
    /// </summary>
    internal static ImageBuffer LoadTiffRegionExact(string path, bool inputIsSrgb, (int X, int Y, int W, int H) px)
    {
        var (w, h) = ReadTiffSize(path);
        if (px.W <= 0 || px.H <= 0 || px.X < 0 || px.Y < 0 || px.X + px.W > w || px.Y + px.H > h)
            throw new ArgumentOutOfRangeException(nameof(px), px, $"outside the {w}×{h} image");
        // SampleWindow rounds rect × size back to the nearest integer; x/W × W lands within an ulp
        // or two of x, so the window is exactly the pixels asked for.
        var rect = ((double)px.X / w, (double)px.Y / h, (double)px.W / w, (double)px.H / h);
        return LoadTiff(path, inputIsSrgb, new[] { new RegionRequest(rect, 0) })[0];
    }

    /// <summary>
    /// The frozen v1 decode boxed to each of <paramref name="maxEdges"/> off one pass —
    /// <see cref="Resample.Box"/> of <see cref="LoadTiff(string, bool)"/> pixel for pixel, with
    /// the full frame never allocated.
    /// </summary>
    internal static ImageBuffer[] LoadTiffPreviews(string path, bool inputIsSrgb, int[] maxEdges)
    {
        ArgumentNullException.ThrowIfNull(maxEdges);
        if (maxEdges.Length == 0)
            throw new ArgumentException("At least one preview edge is required.", nameof(maxEdges));
        return LoadTiff(path, inputIsSrgb, new[] { new RegionRequest((0, 0, 1, 1), (int[])maxEdges.Clone()) });
    }

    /// <summary>
    /// The frozen v1 decode, over the whole frame or one <see cref="RegionRequest"/>. The window
    /// form is what <see cref="Geometry.ApplyCrop"/> then <see cref="Resample.Box"/> of the whole
    /// decode would give, pixel for pixel — see <see cref="TiffRegionDecoder.ReadWindows"/> — without the whole
    /// decode.
    /// </summary>
    private static ImageBuffer[] LoadTiff(string path, bool inputIsSrgb, RegionRequest[]? region)
    {
        using Tiff tif = TiffRuntime.OpenInput(path)
            ?? throw new IOException($"could not open TIFF: {path}");

        int w = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int h = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int bps = tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt();
        int spp = tif.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToInt();

        var planarField = tif.GetField(TiffTag.PLANARCONFIG);
        var planar = planarField != null ? (PlanarConfig)planarField[0].ToInt() : PlanarConfig.CONTIG;
        if (planar != PlanarConfig.CONTIG)
            throw new NotSupportedException("only chunky (CONTIG) TIFF is supported in phase 1");
        bool isFloat = TiffRuntime.ValidateSampleStorage(tif, bps);
        if (spp < 1)
            throw new NotSupportedException($"unexpected SamplesPerPixel {spp}");

        IccTransform icc = TiffColorTransform.ResolveIcc(tif, inputIsSrgb, path, bps);

        float inv = isFloat ? 1.0f : bps == 16 ? 1.0f / 65535.0f : 1.0f / 255.0f;
        float codeStep = isFloat ? TiffRuntime.CaptureSourceStep(tif) : inv;

        RowTransform? transform = null;
        if (inputIsSrgb)
        {
            transform = (rgb, count) =>
            {
                for (int i = 0; i < count * 3; i++) rgb[i] = Srgb.SrgbToLinear(rgb[i]);
            };
        }
        else if (!icc.IsIdentity)
        {
            transform = (rgb, count) =>
            {
                for (int i = 0; i < count * 3; i += 3)
                    TiffColorTransform.ApplyIcc(icc, ref rgb[i], ref rgb[i + 1], ref rgb[i + 2], preserveExtendedRange: isFloat);
            };
        }

        SampleWindow[] windows = SampleWindow.Resolve(w, h, region);
        // The v1 transforms are stateless — read-only LUTs and a matrix — so every band shares
        // the one delegate and there is nothing to release.
        RowStageFactory? stage = transform is null ? null : () => new RowStage(transform, null);
        float[][] data = TiffRegionDecoder.ReadWindows(tif, path, spp, bps, inv, windows, stage);

        // Stamp the source lattice while the bit depth is still in scope; see
        // ImageBuffer.SourceQuantisationStep for why this cannot be recovered downstream. A
        // boxed window inherits it unchanged, exactly as Resample.Box would have.
        return TiffRegionDecoder.Buffers(windows, data, TiffColorTransform.ShadowStep(codeStep, icc, inputIsSrgb));
    }

    /// <summary>Pixel dimensions from the header alone — no image data is decoded.</summary>
    internal static (int Width, int Height) ReadTiffSize(string path)
    {
        using Tiff tif = TiffRuntime.OpenInput(path)
            ?? throw new IOException($"could not open TIFF: {path}");
        return (tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt(),
                tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt());
    }

    /// <summary>
    /// Load ONE normalised sub-rectangle of a TIFF, box-averaged down to
    /// <paramref name="maxEdge"/> — the path a scan holding several negatives needs.
    ///
    /// A strip cut into six frames would otherwise be previewed by decoding the whole file to a
    /// 1600 px preview and cropping a sixth out of it, leaving each frame about 260 px and
    /// visibly soft on screen. Cropping FIRST and downsampling after gives each frame the full
    /// preview budget from the source pixels it actually covers.
    ///
    /// Only the rows the rectangle covers are read, and each is folded into the accumulator as it
    /// arrives, so peak memory is the OUTPUT plus one scanline rather than the whole image.
    /// Compressed input starts at the containing strip's first row; skipped rows are decoded
    /// without being converted or retained. Uncompressed input starts directly at the crop.
    /// </summary>
    /// <param name="path">Path to the source TIFF.</param>
    /// <param name="rect">(x, y, w, h) in [0,1] of the full image, origin top-left.</param>
    /// <param name="inputIsSrgb">Force the sRGB inverse transfer and bypass the embedded profile.</param>
    /// <param name="maxEdge">Long edge of the result. 0 or less means no downsampling.</param>
    internal static ImageBuffer LoadTiffRegion(string path, (double X, double Y, double W, double H) rect,
                                             bool inputIsSrgb, int maxEdge)
    {
        using Tiff tif = TiffRuntime.OpenInput(path)
            ?? throw new IOException($"could not open TIFF: {path}");

        int w = tif.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        int h = tif.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        int bps = tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt();
        int spp = tif.GetField(TiffTag.SAMPLESPERPIXEL)[0].ToInt();

        var planarField = tif.GetField(TiffTag.PLANARCONFIG);
        var planar = planarField != null ? (PlanarConfig)planarField[0].ToInt() : PlanarConfig.CONTIG;
        if (planar != PlanarConfig.CONTIG)
            throw new NotSupportedException("only chunky (CONTIG) TIFF is supported");
        bool isFloat = TiffRuntime.ValidateSampleStorage(tif, bps);

        int x0 = Math.Clamp((int)Math.Round(rect.X * w), 0, Math.Max(0, w - 1));
        int y0 = Math.Clamp((int)Math.Round(rect.Y * h), 0, Math.Max(0, h - 1));
        int x1 = Math.Clamp((int)Math.Round((rect.X + rect.W) * w), x0 + 1, w);
        int y1 = Math.Clamp((int)Math.Round((rect.Y + rect.H) * h), y0 + 1, h);
        int cw = x1 - x0, ch = y1 - y0;

        // One integer box factor, matching Resample.Box, so a region preview and a whole-frame
        // preview of the same pixels land on the same grid.
        int factor = 1;
        if (maxEdge > 0)
            while (Math.Max(cw, ch) / (factor + 1) >= maxEdge) factor++;
        int outW = Math.Max(1, cw / factor), outH = Math.Max(1, ch / factor);

        IccTransform icc = TiffColorTransform.ResolveIcc(tif, inputIsSrgb, path, bps);

        var acc = new float[outW * outH * 3];
        var counts = new int[outW * outH];
        int scanlineSize = tif.ScanlineSize();
        byte[] buf = new byte[scanlineSize];
        float inv = isFloat ? 1.0f : bps == 16 ? 1.0f / 65535.0f : 1.0f / 255.0f;
        float codeStep = isFloat ? TiffRuntime.CaptureSourceStep(tif) : inv;

        int readFrom = TiffRuntime.CompressionOf(tif) == Compression.NONE
            ? y0 : y0 / TiffRuntime.RowsPerStrip(tif) * TiffRuntime.RowsPerStrip(tif);
        for (int y = readFrom; y < y1; y++)
        {
            if (!tif.ReadScanline(buf, y))
                throw new IOException($"failed reading TIFF scanline {y}");

            if (y < y0) continue;

            int oy = (y - y0) / factor;
            if (oy >= outH) continue;          // trailing rows outside the integer box
            for (int x = x0; x < x1; x++)
            {
                int ox = (x - x0) / factor;
                if (ox >= outW) continue;

                float r, g, b;
                if (spp >= 3)
                {
                    r = TiffRuntime.Sample(buf, x * spp + 0, bps) * inv;
                    g = TiffRuntime.Sample(buf, x * spp + 1, bps) * inv;
                    b = TiffRuntime.Sample(buf, x * spp + 2, bps) * inv;
                }
                else
                {
                    float grey = TiffRuntime.Sample(buf, x * spp, bps) * inv;
                    r = g = b = grey;
                }
                if (inputIsSrgb)
                {
                    r = Srgb.SrgbToLinear(r);
                    g = Srgb.SrgbToLinear(g);
                    b = Srgb.SrgbToLinear(b);
                }
                else if (!icc.IsIdentity)
                {
                    TiffColorTransform.ApplyIcc(icc, ref r, ref g, ref b, preserveExtendedRange: isFloat);
                }

                int p = oy * outW + ox, j = p * 3;
                acc[j] += r; acc[j + 1] += g; acc[j + 2] += b;
                counts[p]++;
            }
        }

        for (int p = 0; p < counts.Length; p++)
        {
            int n = counts[p];
            if (n <= 1) continue;
            int j = p * 3;
            acc[j] /= n; acc[j + 1] /= n; acc[j + 2] /= n;
        }
        // The SOURCE step, not the averaged one — the region loader box-averages internally, and
        // averaging changes the lattice without recovering information. See
        // ImageBuffer.SourceQuantisationStep.
        return new ImageBuffer(outW, outH, acc)
        {
            SourceQuantisationStep = TiffColorTransform.ShadowStep(codeStep, icc, inputIsSrgb),
        };
    }
}
