using System.Buffers.Binary;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class PhotoExportServiceTests : IDisposable
{
    private const string Description = "Photo export service test";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("photo-export-");
    private readonly LittleCmsEngine _colorManagement = new();

    [Theory]
    [InlineData(6, true, 2)]
    [InlineData(6, false, 0)]
    [InlineData(0, true, 0)]
    public void Finished_darkroom_tiff_contains_only_the_requested_paper_margin(int percent, bool include, int pad)
    {
        var request = Request(PhotoExportContainer.Tiff, "print.tif") with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, DeliveryIntent = ExportDeliveryIntent.Finished,
            IncludeDarkroomPaperBorder = include, ApplySharpen = true,
        };
        request.Parameters.RenderWorkflow = RenderWorkflowMode.Darkroom;
        request.Parameters.DarkroomSettings.PaperBorderPercent = percent;
        var result = PhotoExportService.Export(request, _colorManagement);
        using var tiff = Tiff.Open(request.OutputPath, "r")!;
        Assert.Equal(48 + 2 * pad, tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt());
        Assert.Equal(40 + 2 * pad, tiff.GetField(TiffTag.IMAGELENGTH)[0].ToInt());
        if (pad == 0) return;
        var rgb = DarkroomPreviewHelpers.PaperBaseDisplayRgb(request.Parameters.DarkroomSettings, false, ColorSpaces.Srgb);
        Assert.Equal(rgb, result.Master.Pixels.Data[..3]);
        var row = new byte[tiff.ScanlineSize()];
        Assert.True(tiff.ReadScanline(row, 0));
        for (int c = 0; c < 3; c++)
            Assert.InRange(Math.Abs(BitConverter.ToUInt16(row, 2 * c) - rgb[c] * 65535), 0, 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Di_handoff_is_untagged_and_preserves_the_callers_description(bool exportLinear)
    {
        var request = Request(PhotoExportContainer.Tiff, "di.tif") with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, ExportLinear = exportLinear, Description = Description,
        };
        if (!exportLinear) request.Parameters.OutputIntent = OutputIntent.None;
        request.Parameters.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        request.Parameters.PrintExposureEv = 1;
        if (exportLinear)
            request = request with { PreRenderedMaster = Pipeline.Render(
                request.Working, request.Parameters, request.PipelineVersion, _colorManagement) };
        var result = PhotoExportService.Export(request, _colorManagement);
        Assert.Equal(RenderSignalKind.CineonPrintingDensityLog, result.Master.Recipe.SignalKind);
        Assert.Null(result.SdrBase);
        using Tiff tiff = Tiff.Open(request.OutputPath, "r")!;
        Assert.Null(TiffIO.ReadIccBytes(tiff));
        Assert.Equal(32, tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
        string description = tiff.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString();
        Assert.Contains(Description, description);
        Assert.Contains("Cineon Printing Density Log", description);
    }

    [Fact]
    public void Di_gain_map_uses_v3_for_both_renditions()
    {
        var request = Request(PhotoExportContainer.Jpeg, "di.jpg", peak: 812) with
        {
            PipelineVersion = ColorPipelineVersion.DiV3,
        };
        request.Parameters.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        request.Parameters.PrintExposureEv = 0.5;
        request.Parameters.PrintLut = "or.vision2383.d65";
        var result = PhotoExportService.Export(request, _colorManagement);
        Assert.NotNull(result.SdrBase);
        Assert.Equal(ColorPipelineVersion.DiV3, result.Master.Recipe.PipelineVersion);
        Assert.Equal(ColorPipelineVersion.DiV3, result.SdrBase.Recipe.PipelineVersion);
        Assert.Equal(RenderSignalKind.ExtendedLinearCarrier, result.Master.Recipe.SignalKind);
        Assert.Equal(RenderSignalKind.DisplayReferred, result.SdrBase.Recipe.SignalKind);
        Assert.Equal(Pipeline.Render(request.Working, request.Parameters, request.PipelineVersion, _colorManagement)
            .Pixels.Data, result.Master.Pixels.Data);
    }

    [Fact]
    public void Di_handoff_cannot_be_encoded_as_heic()
    {
        var request = Request(PhotoExportContainer.Heic, "di.heic") with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, ExportLinear = true,
        };
        var error = Assert.Throws<ArgumentException>(() => PhotoExportService.Export(request, _colorManagement));
        Assert.Contains("Cineon", error.Message);
        Assert.False(File.Exists(request.OutputPath));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Tiff_preserves_sample_format_description_and_exact_profile(bool exportLinear, bool intentNone)
    {
        var request = Request(PhotoExportContainer.Tiff, "output.tiff") with
        {
            ExportLinear = exportLinear,
            Description = Description,
            TiffCompression = TiffIO.CompressionMode.Deflate,
        };
        if (intentNone) request.Parameters.OutputIntent = OutputIntent.None;

        var result = PhotoExportService.Export(request, _colorManagement);

        bool linear = exportLinear || intentNone;
        using Tiff tiff = Tiff.Open(request.OutputPath, "r")!;
        Assert.Equal(linear ? 32 : 16, tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
        Assert.Equal(linear ? SampleFormat.IEEEFP : SampleFormat.UINT,
            (SampleFormat)tiff.GetFieldDefaulted(TiffTag.SAMPLEFORMAT)[0].ToInt());
        Assert.Equal(Compression.DEFLATE, (Compression)tiff.GetField(TiffTag.COMPRESSION)[0].ToInt());
        Assert.Equal(Description, tiff.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString());
        Assert.Equal(linear ? ColorReference.SceneReferred : ColorReference.DisplayReferred, result.Master.Encoding.Reference);
        if (linear) Assert.Equal(BuiltInColorProfiles.LinearAcesCg(ProfileRole.Output), result.Master.OutputProfile);
        Assert.Equal(result.Master.OutputProfile.IccBytes.ToArray(), TiffIO.ReadIccBytes(tiff));
        Assert.Null(result.SdrBase);
        Assert.Null(result.Fit);
    }

    [Theory]
    [InlineData(ExportProfilePolicy.EmbedExact, null)]
    [InlineData(ExportProfilePolicy.OmitExactSrgb, null)]
    [InlineData(ExportProfilePolicy.EmbedExact, 10000L)]
    public void Sdr_jpeg_honors_icc_policy_description_and_size_limit(ExportProfilePolicy policy, long? ceiling)
    {
        var request = Request(PhotoExportContainer.Jpeg, "output.jpg") with
        {
            ProfilePolicy = policy, Description = Description, MaxFileBytes = ceiling,
        };
        var result = PhotoExportService.Export(request, _colorManagement);

        var metadata = Image.Identify(request.OutputPath).Metadata;
        if (policy == ExportProfilePolicy.EmbedExact)
            Assert.Equal(result.Master.OutputProfile.IccBytes.ToArray(), metadata.IccProfile?.ToByteArray());
        else
            Assert.Null(metadata.IccProfile);
        Assert.True(metadata.ExifProfile!.TryGetValue(ExifTag.ImageDescription, out var description));
        Assert.Equal(Description, description.Value);
        Assert.Null(result.SdrBase);
        AssertFit(request, result);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Hdr_jpeg_encodes_matched_gain_map_at_requested_peak(bool bench, bool downsample)
    {
        var request = Request(PhotoExportContainer.Jpeg, "output.jpg", peak: 812) with
        {
            GainMapBaseSpace = ColorSpaces.DisplayP3,
            Downsample = downsample,
            MaxLongEdge = 32,
            MaxFileBytes = downsample ? 20000 : null,
            Description = Description,
        };
        var expected = Pipeline.RenderHdrWithSdrBase(request.Working, request.Parameters, _colorManagement, ColorSpaces.DisplayP3);
        if (bench)
            request = request with { PreRenderedMaster = Pipeline.Render(
                request.Working, request.Parameters, request.PipelineVersion, _colorManagement) };

        var result = PhotoExportService.Export(request, _colorManagement);

        Assert.NotNull(result.SdrBase);
        AssertRendition(expected.Master, result.Master, downsample);
        AssertRendition(expected.SdrBase, result.SdrBase, downsample);
        byte[] file = File.ReadAllBytes(request.OutputPath);
        Assert.True(file.AsSpan().IndexOf("MPF\0"u8) >= 0);
        var gainMap = HdrGainMap.Compute(result.SdrBase, result.Master, ColorSpaces.DisplayP3, OutputTarget.Hdr(812),
            GainMapChannels.PerChannel, useCommonChannelRange: true);
        Assert.True(file.AsSpan().IndexOf(GainMapJpegContainer.IsoMetadataPayload(gainMap.Metadata)) >= 0);
        Assert.Equal(result.SdrBase.OutputProfile.IccBytes.ToArray(),
            Image.Identify(request.OutputPath).Metadata.IccProfile?.ToByteArray());
        AssertFit(request, result);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(812, false)]
    [InlineData(812, true)]
    public void Heic_chooses_sdr_direct_pq_or_adaptive_hdr(int peak, bool adaptive)
    {
        var request = Request(PhotoExportContainer.Heic, "output.heic", peak) with { HeicAdaptiveHdr = adaptive };
        var result = PhotoExportService.Export(request, _colorManagement);

        byte[] file = File.ReadAllBytes(request.OutputPath);
        Assert.Equal("ftyp"u8.ToArray(), file[4..8]);
        Assert.Equal(peak > 0 && !adaptive, file.AsSpan().IndexOf("nclx\0\u0009\0\u0010\0\u0009"u8) >= 0);
        Assert.Equal(peak > 0 && adaptive, file.AsSpan().IndexOf("tmap"u8) >= 0);
        if (peak > 0 && adaptive)
        {
            Assert.NotNull(result.SdrBase);
            var expected = Pipeline.RenderHdrWithSdrBase(request.Working, request.Parameters, _colorManagement, ColorSpaces.Srgb);
            AssertRendition(expected.Master, result.Master);
            AssertRendition(expected.SdrBase, result.SdrBase);
        }
        else
        {
            Assert.Null(result.SdrBase);
            Assert.Equal(peak > 0 ? NumericRange.Extended : NumericRange.Normalized, result.Master.Encoding.Range);
        }
        if (peak == 0)
            Assert.True(file.AsSpan().IndexOf(result.Master.OutputProfile.IccBytes.AsSpan()) >= 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Heic_rejects_scene_linear_intent_before_writing(bool adaptive)
    {
        var request = Request(PhotoExportContainer.Heic, "output.heic", peak: 812) with { HeicAdaptiveHdr = adaptive };
        request.Parameters.OutputIntent = OutputIntent.None;

        var exception = Assert.Throws<ArgumentException>(() => PhotoExportService.Export(request, _colorManagement));

        Assert.Equal("--intent none produces scene-linear ACEScg, which cannot be exported as HEIC.", exception.Message);
        Assert.False(File.Exists(request.OutputPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dng_writes_bounded_linear_raw_with_optional_photolab_tags(bool photoLabCompatible)
    {
        var request = Request(PhotoExportContainer.Dng, "output.dng", peak: 812) with
        {
            PhotoLabCompatibleDng = photoLabCompatible,
            DngCameraModel = photoLabCompatible ? "Export test camera" : null,
            Downsample = true,
            MaxLongEdge = 32,
        };
        request.Parameters.OutputSpace = ColorSpaces.DisplayP3.Name;

        var result = PhotoExportService.Export(request, _colorManagement);

        AssertRendition(Pipeline.RenderSdrRendition(request.Working, request.Parameters, request.PipelineVersion,
            _colorManagement, ColorSpaces.DisplayP3), result.Master);
        Assert.Equal(NumericRange.Normalized, result.Master.Encoding.Range);
        Assert.Null(result.SdrBase);
        Assert.Null(result.Fit);
        byte[] file = File.ReadAllBytes(request.OutputPath);
        int root = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        var entries = Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(root)))
            .Select(i => root + 2 + i * 12)
            .ToDictionary(offset => BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(offset)));
        Assert.Equal(!photoLabCompatible, entries.ContainsKey(50879)); // ColorimetricReference
        Assert.True(file.AsSpan().IndexOf(photoLabCompatible ? "Export test camera\0"u8 : "OpenRevelare DisplayP3\0"u8) >= 0);
        ImageBuffer decoded = RawDecode.DecodeRaw(request.OutputPath);
        Assert.Equal(32, Math.Max(decoded.Width, decoded.Height));
    }

    [Fact]
    public void Sharpening_runs_at_the_exact_delivery_size()
    {
        var request = Request(PhotoExportContainer.Tiff, "output.tiff") with
        {
            Downsample = true, MaxLongEdge = 32, ApplySharpen = true, Sharpen = OutputSharpen.Level.High,
        };
        var master = Pipeline.Render(request.Working, request.Parameters, request.PipelineVersion, _colorManagement);
        var expected = Resample.ResizeRendered(master, 32, allowUpscale: false).Pixels;
        OutputSharpen.Apply(expected, OutputSharpen.Level.High);

        var result = PhotoExportService.Export(request, _colorManagement);

        Assert.Equal(expected.Data, result.Master.Pixels.Data);
        var (width, height) = TiffIO.ReadTiffSize(request.OutputPath);
        Assert.Equal(32, Math.Max(width, height));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sharpening_preserves_a_caller_owned_master(bool requestNoOpResize)
    {
        var request = Request(PhotoExportContainer.Tiff, "output.tiff");
        var master = Pipeline.Render(request.Working, request.Parameters, request.PipelineVersion, _colorManagement);
        var original = (float[])master.Pixels.Data.Clone();
        var expected = new ImageBuffer(master.Pixels.Width, master.Pixels.Height, (float[])original.Clone());
        OutputSharpen.Apply(expected, OutputSharpen.Level.High);

        var result = PhotoExportService.Export(request with
        {
            PreRenderedMaster = master, ApplySharpen = true, Sharpen = OutputSharpen.Level.High,
            Downsample = requestNoOpResize, MaxLongEdge = Math.Max(master.Pixels.Width, master.Pixels.Height),
        }, _colorManagement);

        Assert.Equal(original, master.Pixels.Data);
        Assert.Equal(expected.Data, result.Master.Pixels.Data);
    }

    [Fact]
    public void Precancelled_export_does_not_check_sources_or_write()
    {
        var request = Request(PhotoExportContainer.Tiff, "output.tiff") with
        {
            VerifySourcesCurrent = () => Assert.Fail("Cancellation must precede source checks."),
        };
        Assert.Throws<OperationCanceledException>(() =>
            PhotoExportService.Export(request, _colorManagement, new CancellationToken(canceled: true)));
        Assert.False(File.Exists(request.OutputPath));
    }

    [Theory]
    [InlineData(PhotoExportContainer.Tiff, 0)]
    [InlineData(PhotoExportContainer.Dng, 812)]
    [InlineData(PhotoExportContainer.Jpeg, 812)]
    public void Failed_source_check_before_write_preserves_destination(PhotoExportContainer container, int peak)
    {
        int checks = 0;
        var changed = new IOException("Source changed.");
        var request = Request(container, "existing", peak) with
        {
            VerifySourcesCurrent = () => { if (++checks == 2) throw changed; },
        };
        File.WriteAllText(request.OutputPath, "original");

        Assert.Same(changed, Assert.Throws<IOException>(() => PhotoExportService.Export(request, _colorManagement)));
        Assert.Equal(2, checks);
        Assert.Equal("original", File.ReadAllText(request.OutputPath));
    }

    [Fact]
    public void Pre_rendered_hdr_master_checks_sources_before_rendering_the_sdr_base()
    {
        var request = Request(PhotoExportContainer.Jpeg, "output.jpg", peak: 812);
        request.Parameters.PrintLut = "or.vision2383.d65";
        var master = Pipeline.Render(request.Working, request.Parameters, request.PipelineVersion, _colorManagement);
        long renderCalls = _colorManagement.GetDiagnostics().TransformCalls;
        Assert.True(renderCalls > 0);
        int checks = 0;
        var changed = new IOException("Source changed before SDR rendering.");
        request = request with
        {
            PreRenderedMaster = master,
            VerifySourcesCurrent = () =>
            {
                Assert.Equal(renderCalls, _colorManagement.GetDiagnostics().TransformCalls);
                if (++checks == 2) throw changed;
            },
        };

        Assert.Same(changed, Assert.Throws<IOException>(() => PhotoExportService.Export(request, _colorManagement)));
        Assert.Equal(2, checks);
        Assert.False(File.Exists(request.OutputPath));
    }

    [Fact]
    public void Cancellation_at_the_final_checkpoint_prevents_writing()
    {
        using var cancellation = new CancellationTokenSource();
        int checks = 0;
        var request = Request(PhotoExportContainer.Tiff, "output.tiff") with
        {
            VerifySourcesCurrent = () => { if (++checks == 2) cancellation.Cancel(); },
        };

        Assert.Throws<OperationCanceledException>(() => PhotoExportService.Export(request, _colorManagement, cancellation.Token));
        Assert.Equal(2, checks);
        Assert.False(File.Exists(request.OutputPath));
    }

    [Fact]
    public void Handoff_intent_controls_grading_LUT_dependencies_and_master_reuse()
    {
        var request = Request(PhotoExportContainer.Tiff, "handoff.tif") with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, ExportLinear = true,
            ApplySharpen = true, Sharpen = OutputSharpen.Level.High,
        };
        var p = request.Parameters;
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        p.PrintLut = "missing-print.cube";
        p.PrintExposureEv = .3;
        p.PrintContrast = 1;
        p.PrinterLights = [2, -3, 1];
        p.Saturation = .5;
        foreach (var intent in Enum.GetValues<ExportDeliveryIntent>())
            Assert.Equal(intent == ExportDeliveryIntent.Finished,
                ExportDependencyCheck.RequiresPrintLut(p, request.PipelineVersion, intent));
        var graded = PhotoExportService.Export(request, _colorManagement).Master;
        Assert.Equal(ExportDeliveryIntent.CineonGraded, graded.Recipe.DeliveryIntent);
        Assert.Equal(Pipeline.RenderForDelivery(request.Working, p, request.PipelineVersion, _colorManagement,
            ExportDeliveryIntent.CineonGraded).Pixels.Data, graded.Pixels.Data);
        request = request with { PreRenderedMaster = graded, IncludeDiPrintGradeInHandoff = false };
        var raw = PhotoExportService.Export(request, _colorManagement).Master;
        Assert.Equal(ExportDeliveryIntent.CineonBase, raw.Recipe.DeliveryIntent);
        Assert.NotEqual(graded.Fingerprint, raw.Fingerprint);
        Assert.Equal(Pipeline.RenderForDelivery(request.Working, p, request.PipelineVersion, _colorManagement,
            ExportDeliveryIntent.CineonBase).Pixels.Data, raw.Pixels.Data);
        Assert.Same(raw, PhotoExportService.Export(request with { PreRenderedMaster = raw }, _colorManagement).Master);
        using var file = Tiff.Open(request.OutputPath, "r")!;
        string text = file.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString();
        Assert.Contains("ungraded base", text);
        Assert.Contains("q/1023 signed float32", text);
        Assert.Contains("uncharacterized capture primaries", text);
    }

    [Fact]
    public void Scene_linear_export_ignores_all_creative_settings_and_has_a_neutral_preview()
    {
        var request = Request(PhotoExportContainer.Dng, "scene.dng", 1000) with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, DeliveryIntent = ExportDeliveryIntent.SceneLinearDng,
            ApplySharpen = true, Sharpen = OutputSharpen.Level.High,
        };
        var p = request.Parameters;
        p.SprocketEnabled = true;
        p.SprocketThreshold = .2;
        var first = PhotoExportService.Export(request, _colorManagement).Master;
        byte[] expected = File.ReadAllBytes(request.OutputPath);
        var physical = Pipeline.PrepareFilm(request.Working, p, request.PipelineVersion);
        ColorPipeline.DecodeSceneLinearFromPrepared(physical.Pixels.Data);
        Assert.Contains(16f, first.Pixels.Data);
        for (int i = 0; i < first.Pixels.Data.Length; i++)
            Assert.Equal(physical.Fill![i / 3] ? 16f : physical.Pixels.Data[i], first.Pixels.Data[i]);
        p.WbGains = [.4, 2, 1];
        p.ExposureEv = -3;
        p.Vibrance = .5;
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        p.PrintLut = "missing.cube";
        p.PrintContrast = .9;
        p.Saturation = -.7;
        var second = PhotoExportService.Export(request, _colorManagement).Master;
        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.Equal(RenderSignalKind.ReconstructedSceneLinear, second.Recipe.SignalKind);
        Assert.False(second.Recipe.OmitIccOnExport);
        Assert.Equal(expected, File.ReadAllBytes(request.OutputPath));
        Assert.True(LinearDng.IsOpenRevelareLinearPositiveDng(request.OutputPath));
    }

    [Fact]
    public void Invalid_scientific_deliveries_do_not_create_files()
    {
        var request = Request(PhotoExportContainer.Tiff, "invalid") with { PipelineVersion = ColorPipelineVersion.DiV3 };
        void Reject(PhotoExportRequest invalid) =>
            Assert.Throws<ArgumentException>(() => PhotoExportService.Export(invalid, _colorManagement));
        foreach (var container in new[] { PhotoExportContainer.Dng, PhotoExportContainer.Heic, PhotoExportContainer.Jpeg })
            Reject(request with { Container = container, DeliveryIntent = ExportDeliveryIntent.CineonBase });
        Reject(request with { DeliveryIntent = ExportDeliveryIntent.SceneLinearDng });
        Reject(request with { DeliveryIntent = ExportDeliveryIntent.CineonGraded });
        Reject(request with { PipelineVersion = ColorPipelineVersion.ManagedV2, DeliveryIntent = ExportDeliveryIntent.CineonBase });
        request.Parameters.IsPositiveFilm = true;
        Reject(request with { Container = PhotoExportContainer.Dng, DeliveryIntent = ExportDeliveryIntent.SceneLinearDng });
        request.Parameters.IsPositiveFilm = false;
        request.Parameters.RenderWorkflow = RenderWorkflowMode.Darkroom;
        Reject(request with { DeliveryIntent = ExportDeliveryIntent.CineonGraded });
        Assert.False(File.Exists(request.OutputPath));
    }

    [Theory]
    [InlineData(PhotoExportContainer.Tiff, "print.tif")]
    [InlineData(PhotoExportContainer.Jpeg, "print.jpg")]
    [InlineData(PhotoExportContainer.Dng, "print.dng")]
    [InlineData(PhotoExportContainer.Heic, "print.heic")]
    public void Darkroom_finished_exports_are_SDR_even_with_a_dormant_HDR_peak(PhotoExportContainer container, string name)
    {
        var request = Request(container, name, 1000) with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, DeliveryIntent = ExportDeliveryIntent.Finished,
            HeicAdaptiveHdr = true
        };
        var p = request.Parameters;
        var stale = Pipeline.Render(request.Working, p, request.PipelineVersion, _colorManagement);
        p.RenderWorkflow = RenderWorkflowMode.Darkroom;
        p.PrintLut = "missing.cube";
        p.DarkroomSettings.PaperStock = "kodak-supra-endura";
        var result = PhotoExportService.Export(request with { PreRenderedMaster = stale }, _colorManagement);
        Assert.Null(result.SdrBase);
        Assert.Equal(NumericRange.Normalized, result.Master.Encoding.Range);
        Assert.Equal(RenderSignalKind.DisplayReferred, result.Master.Recipe.SignalKind);
        Assert.Contains("kodak-supra-endura", result.Master.Recipe.GamutPolicy);
        Assert.Equal(1000, p.HdrPeakNits);
        var file = File.ReadAllBytes(request.OutputPath);
        Assert.NotEmpty(file);
        switch (container)
        {
            case PhotoExportContainer.Heic:
                Assert.True(file.AsSpan().IndexOf("tmap"u8) < 0);
                Assert.True(file.AsSpan().IndexOf(result.Master.OutputProfile.IccBytes.AsSpan()) >= 0);
                break;
            case PhotoExportContainer.Jpeg:
                Assert.True(file.AsSpan().IndexOf("MPF"u8) < 0);
                Assert.NotNull(Image.Identify(request.OutputPath).Metadata.IccProfile);
                break;
            case PhotoExportContainer.Tiff:
            case PhotoExportContainer.Dng:
                using (var tiff = Tiff.Open(request.OutputPath, "r")!)
                {
                    // DNG IFD0 holds the preview. Its SubIFD holds the full-resolution LinearRaw.
                    if (container == PhotoExportContainer.Dng)
                        Assert.True(tiff.SetSubDirectory(Assert.Single(tiff.GetField(TiffTag.SUBIFD)[1].TolongArray())));
                    Assert.Equal(16, tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
                }
                break;
        }
    }

    [Theory]
    [InlineData(ExportDeliveryIntent.SceneLinearDng, PhotoExportContainer.Dng, "scene.dng")]
    [InlineData(ExportDeliveryIntent.CineonBase, PhotoExportContainer.Tiff, "base.tif")]
    public void Darkroom_scientific_exports_bypass_paper(ExportDeliveryIntent intent, PhotoExportContainer container, string name)
    {
        var request = Request(container, name, 1000) with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, DeliveryIntent = intent
        };
        var expected = Pipeline.RenderForDelivery(request.Working, request.Parameters, request.PipelineVersion, _colorManagement, intent);
        request.Parameters.RenderWorkflow = RenderWorkflowMode.Darkroom;
        request.Parameters.DarkroomSettings.EnlargerLogExposure = [1, -1, .5];
        var result = PhotoExportService.Export(request, _colorManagement);
        Assert.Equal(expected.Fingerprint, result.Master.Fingerprint);
        Assert.Equal(intent, result.Master.Recipe.DeliveryIntent);
        Assert.Null(result.SdrBase);
        if (intent == ExportDeliveryIntent.SceneLinearDng)
            Assert.True(LinearDng.IsOpenRevelareLinearPositiveDng(request.OutputPath));
        else
        {
            using var file = Tiff.Open(request.OutputPath, "r")!;
            Assert.Equal(32, file.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
            Assert.Null(TiffIO.ReadIccBytes(file));
        }
    }

    [Fact]
    public void Finished_delivery_rejects_a_scientific_master_and_checks_only_active_print_dependencies()
    {
        var request = Request(PhotoExportContainer.Tiff, "finished.tif") with
        {
            PipelineVersion = ColorPipelineVersion.DiV3, DeliveryIntent = ExportDeliveryIntent.Finished,
        };
        var p = request.Parameters;
        p.PrintLut = "missing.cube";
        p.OutputIntent = OutputIntent.None;
        var raw = Pipeline.Render(request.Working, p, request.PipelineVersion, _colorManagement);
        request = request with { PreRenderedMaster = raw };
        var finished = PhotoExportService.Export(request, _colorManagement).Master;
        Assert.Equal(RenderSignalKind.DisplayReferred, finished.Recipe.SignalKind);
        Assert.Equal(ExportDeliveryIntent.Finished, finished.Recipe.DeliveryIntent);
        Assert.False(ExportDependencyCheck.RequiresPrintLut(p, request.PipelineVersion, ExportDeliveryIntent.Finished));
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.Throws<NotSupportedException>(() => PhotoExportService.Export(request, _colorManagement));
        p.PrintLut = Path.Combine(_directory.FullName, "pq.cube");
        File.WriteAllText(p.PrintLut, """
            # Input: Cineon Log
            # Display: Rec.2100 PQ
            LUT_3D_SIZE 2
            0 0 0
            1 0 0
            0 1 0
            1 1 0
            0 0 1
            1 0 1
            0 1 1
            1 1 1
            """);
        p.PrintLutOutput = nameof(LutOutputEncoding.Rec2020Pq);
        Assert.False(ExportDependencyCheck.RequiresPrintLut(p, request.PipelineVersion, ExportDeliveryIntent.Finished));
        p.HdrPeakNits = 1000;
        Assert.True(ExportDependencyCheck.RequiresPrintLut(p, request.PipelineVersion, ExportDeliveryIntent.Finished));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Adaptive_cinema_reuses_only_an_intact_master_of_this_source_and_grade(bool print)
    {
        var request = Request(PhotoExportContainer.Jpeg, "paired.jpg", 400) with
        {
            PipelineVersion = ColorPipelineVersion.DiV3,
        };
        var p = request.Parameters;
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        p.CinemaDiSettings = new();
        if (print) p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        var candidate = Pipeline.Render(request.Working,p,request.PipelineVersion,_colorManagement);
        request = request with { PreRenderedMaster = candidate };
        PhotoExportResult Export() => PhotoExportService.Export(request,_colorManagement);
        var accepted = Export();
        Assert.Same(candidate,accepted.Master);
        var sdr = Pipeline.RenderSdrRendition(request.Working,p,request.PipelineVersion,_colorManagement);
        Assert.Equal(sdr.Pixels.Data,accepted.SdrBase!.Pixels.Data);
        Assert.Equal("Matched Base v2",accepted.SdrBase.Recipe.GamutPolicy);

        p.PrintExposureEv = .25;
        Assert.NotSame(candidate,Export().Master);
        p.PrintExposureEv = 0;
        p.FlipH = true;
        Assert.NotSame(candidate,Export().Master);
        p.FlipH = false;
        request.Working.Pixels.Data[1] += .01f;
        Assert.NotSame(candidate,Export().Master);
        candidate.Pixels.Data[0] = 10;
        Assert.NotSame(candidate,Export().Master);
    }

    private PhotoExportRequest Request(PhotoExportContainer container, string name, double peak = 0)
    {
        var pixels = new ImageBuffer(48, 40);
        for (int i = 0; i < pixels.Data.Length; i++)
            pixels.Data[i] = 0.005f + (i % 97) / 300f;
        var encoding = new CharacterizedPixelEncoding(BuiltInColorProfiles.LinearAcesCg(),
            ColorReference.SceneReferred, TransferState.LinearInProfilePrimaries, NumericRange.Extended);
        var source = new SourceDescriptor("test:photo-export", "Synthetic negative", encoding, "Test RGB float32");
        return new PhotoExportRequest
        {
            Working = new WorkingFrame(pixels, WorkingSpaceId.LinearAcesCgV1, WorkingAdmission.AlreadyLinearAcesCg, source),
            Parameters = new FrameParams { OutputSpace = ColorSpaces.Srgb.Name, HdrPeakNits = peak },
            OutputPath = Path.Combine(_directory.FullName, name),
            Container = container,
        };
    }

    private static void AssertRendition(RenderedFrame expected, RenderedFrame actual, bool downsample = false)
    {
        ImageBuffer pixels = downsample ? Resample.ResizeRendered(expected, 32, allowUpscale: false).Pixels : expected.Pixels;
        Assert.Equal(expected.Encoding, actual.Encoding);
        Assert.Equal((pixels.Width, pixels.Height), (actual.Pixels.Width, actual.Pixels.Height));
        Assert.Equal(pixels.Data, actual.Pixels.Data);
    }

    private static void AssertFit(PhotoExportRequest request, PhotoExportResult result)
    {
        if (request.MaxFileBytes is not long ceiling)
        {
            Assert.Null(result.Fit);
            return;
        }
        Assert.NotNull(result.Fit);
        Assert.Equal(new FileInfo(request.OutputPath).Length, result.Fit.Bytes);
        Assert.InRange(result.Fit.Bytes, 1, ceiling);
    }

    public void Dispose()
    {
        _colorManagement.Dispose();
        _directory.Delete(recursive: true);
    }
}
