using System.Reflection;
using Avalonia.Headless.XUnit;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class AccuratePreviewParityTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly GpuAccelerationMode _previous = GpuAcceleration.Mode;
    public AccuratePreviewParityTests() => GpuAcceleration.Mode = GpuAccelerationMode.Off;
    public void Dispose() => GpuAcceleration.Mode = _previous;

    private static T Field<T>(MainViewModel vm, string name) =>
        (T)typeof(MainViewModel).GetField(name, Private)!.GetValue(vm)!;

    private static string FileName(string extension) => Path.Combine(TestDataIsolation.Root, $"{Guid.NewGuid():N}.{extension}");

    private static string Scan(int width = 3200, int height = 64)
    {
        var image = new ImageBuffer(width, height);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        for (int c = 0; c < 3; c++)
            image.Data[3 * (y * width + x) + c] = .015f + ((x * 37 + y * 13 + c * 17) % 91) * .01f;
        string path = FileName("tif");
        TiffIO.ExportTiff16(image, path);
        return path;
    }

    private static async Task Open(MainViewModel vm, string source, FrameParams p,
        ColorPipelineVersion version = ColorPipelineVersion.DiV3, bool secondFrame = false)
    {
        string project = FileName("ncproj");
        var data = new Project.Data
        {
            ColorPipelineVersion = version,
            Meta = new() { InputType = RawDecode.IsRawExtension(source) ? "raw" : "tiff", TiffIsLinear = true },
            Frames = [new() { SourcePath = source, Params = p }]
        };
        if (secondFrame) data.Frames.Add(new() { SourcePath = Scan(3001, 63), Params = p.Clone() });
        Project.Save(project, data);
        await vm.OpenProjectAsync(project);
        await PhaseBRoll.Settle(vm);
        Assert.Equal(version, vm.CurrentPipelineVersion);
    }

    private static async Task<RenderedFrame> Settled(MainViewModel vm)
    {
        await PhaseBRoll.Settle(vm);
        await vm.AccurateSettleTask.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PreviewAccuracyState.Accurate, vm.PreviewAccuracy);
        Assert.True(vm.HasPreviewAccuracyStatus);
        return Field<RenderedFrame>(vm, "_previewRenderedFrame");
    }

    private static void CompareExport(MainViewModel vm, RenderedFrame settled, bool split = false, bool verifyDisk = false)
    {
        var box = typeof(MainViewModel).GetMethod("SplitCropOf", Private)!.Invoke(vm, [vm.CurrentFrame]);
        Assert.Equal(split, box is not null);
        var (working, p) = ((WorkingFrame, FrameParams))typeof(MainViewModel).GetMethod("LoadForExport", Private)!
            .Invoke(vm, [vm.CurrentFrame!.Path, box, vm.RenderParamsForTest(), vm.CurrentPipelineVersion,
                Field<TiffInputAssumption>(vm, "_tiffInputAssumption")])!;
        using var engine = new LittleCmsEngine();
        string path = FileName("tif");
        var expected = PhotoExportService.Export(new PhotoExportRequest
        {
            Working = working, Parameters = p, PipelineVersion = vm.CurrentPipelineVersion,
            Downsample = true, MaxLongEdge = 1600, ApplySharpen = false, IncludeDarkroomPaperBorder = false,
            Container = PhotoExportContainer.Tiff, OutputPath = path
        }, engine).Master;
        Assert.Equal(expected.Encoding, settled.Encoding);
        Assert.Equal(expected.Recipe, settled.Recipe);
        var pixels = settled.Pixels;
        Assert.Equal((expected.Pixels.Width, expected.Pixels.Height), (pixels.Width, pixels.Height));
        Assert.True(expected.Pixels.Data.AsSpan().SequenceEqual(pixels.Data),
            $"Maximum difference {expected.Pixels.Data.Zip(pixels.Data, (a, b) => Math.Abs(a - b)).Max():R}");
        if (!verifyDisk) return;
        using var tiff = Tiff.Open(path, "r")!;
        Assert.Equal(16, tiff.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
        Assert.Equal(settled.OutputProfile.IccBytes.ToArray(), TiffIO.ReadIccBytes(tiff));
        var row = new byte[tiff.ScanlineSize()];
        float max = 0;
        for (int y = 0; y < pixels.Height; y++)
        {
            Assert.True(tiff.ReadScanline(row, y));
            for (int i = 0; i < pixels.Width * 3; i++)
                max = Math.Max(max, Math.Abs(BitConverter.ToUInt16(row, i * 2) / 65535f - pixels.Data[y * pixels.Width * 3 + i]));
        }
        Assert.InRange(max, 0, 1f / 65535);
    }

    [AvaloniaTheory]
    [InlineData(ColorPipelineVersion.ManagedV2, RenderWorkflowMode.Modern, "sRGB", 0)]
    [InlineData(ColorPipelineVersion.ManagedV2, RenderWorkflowMode.Modern, "DisplayP3", 0)]
    [InlineData(ColorPipelineVersion.ManagedV2, RenderWorkflowMode.Modern, "AdobeRGB", 0)]
    [InlineData(ColorPipelineVersion.ManagedV2, RenderWorkflowMode.Modern, "sRGB", 812)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Modern, "sRGB", 0)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Native, "sRGB", 812)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.CinemaDi, "DisplayP3", 0)]
    [InlineData(ColorPipelineVersion.DiV3, RenderWorkflowMode.Darkroom, "AdobeRGB", 0)]
    [InlineData(ColorPipelineVersion.LegacyV1, RenderWorkflowMode.Modern, "sRGB", 0)]
    public async Task Issue19_preview_matches_export(ColorPipelineVersion version, RenderWorkflowMode workflow,
        string space, int peak)
    {
        using var vm = new MainViewModel(() => 8L << 30) { AccurateSettleDelayMs = 0 };
        var p = new FrameParams { RenderWorkflow = workflow, ExposureEv = .21, OutputSpace = space, HdrPeakNits = peak };
        if (workflow == RenderWorkflowMode.CinemaDi) p.PrintLut = "or.vision2383.d65";
        if (workflow == RenderWorkflowMode.Darkroom) p.DarkroomSettings.PaperBorderPercent = 6;
        await Open(vm, Scan(), p, version);
        var settled = await Settled(vm);
        Assert.Equal(workflow, vm.RenderParamsForTest().RenderWorkflow);
        Assert.Equal(space, vm.RenderParamsForTest().ResolvedOutputSpace.Name);
        Assert.Equal(peak, vm.RenderParamsForTest().HdrPeakNits);
        Assert.Equal((1600, 32), (settled.Pixels.Width, settled.Pixels.Height));
        CompareExport(vm, settled, verifyDisk: peak == 0 && version != ColorPipelineVersion.LegacyV1);
    }

    [AvaloniaFact]
    public async Task Non_divisible_grid_preserves_proxy_during_drag_then_rebuilds_overlays()
    {
        using var vm = new MainViewModel(() => 8L << 30) { AccurateSettleDelayMs = 60000 };
        await Open(vm, Scan(3001, 63), new FrameParams { DustSpots = [new(.5, .5, .02)] });
        Assert.Equal((1500, 31), (vm.PreviewScene!.Size.Width, vm.PreviewScene.Size.Height));
        var pending = vm.AccurateSettleTask;
        Assert.False(pending.IsCompleted);
        vm.BeginInteractive();
        vm.ExposureEv = .33;
        await vm.InteractiveRenderTask;
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.InRange(vm.PreviewScene.Size.Width, 1, 800);
        Assert.Equal(PreviewAccuracyState.Proxy, vm.PreviewAccuracy);
        vm.ShowClipping = vm.ShowSprocketMask = vm.ShowDustMask = true;
        vm.AccurateSettleDelayMs = 0;
        vm.EndInteractive();
        var settled = await Settled(vm);
        Assert.Equal((1600, 34), (settled.Pixels.Width, settled.Pixels.Height));
        Assert.Equal(vm.PreviewScene.Size, vm.ClippingScene!.Size);
        Assert.Equal(vm.PreviewScene.Size, vm.SprocketMaskScene!.Size);
        Assert.Equal(vm.PreviewScene.Size, vm.DustMaskScene!.Size);
        CompareExport(vm, settled);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Spatial_edits_and_snapped_split_coordinates_match_export(bool split)
    {
        using var vm = new MainViewModel(() => 8L << 30) { AccurateSettleDelayMs = 0 };
        var p = new FrameParams
        {
            Rotation = 2.3, QuarterTurns = 1, CropRect = (.06, .17, .86, .69), IsSplitFrame = split,
            DistortionK1 = -.12, VignetteAmount = .5, DustEnabled = true, DustSpots = [new(.51, .37, .019)],
            SprocketEnabled = true, SprocketThreshold = .54
        };
        await Open(vm, Scan(3001, 319), p);
        CompareExport(vm, await Settled(vm), split);
    }

    [AvaloniaFact]
    public async Task Full_demosaic_matches_export_and_retained_source_is_accounted_and_trimmed()
    {
        string path = FileName("dng");
        CfaDngFixture.WriteBayerDng(path, 640, 384, textured: true);
        using var vm = new MainViewModel(() => 8L << 30) { AccurateSettleDelayMs = 0 };
        await Open(vm, path, new FrameParams { ExposureEv = .21 });
        var settled = await Settled(vm);
        Assert.True(settled.Pixels.Width > Field<WorkingFrame>(vm, "_previewWorking").Pixels.Width);
        var memory = (IRuntimeMemoryParticipant)vm;
        Assert.Equal(12L * settled.Pixels.PixelCount, memory.Snapshot().FullAndRegion);
        CompareExport(vm, settled);
        memory.TrimForPressure();
        Assert.Equal(0, memory.Snapshot().FullAndRegion);
    }

    [AvaloniaFact]
    public async Task Low_memory_preserves_the_visible_proxy()
    {
        long available = 8L << 30;
        using var vm = new MainViewModel(() => available) { AccurateSettleDelayMs = 60000 };
        await Open(vm, Scan(), new FrameParams());
        vm.AccurateSettleDelayMs = 0;
        available = 128L << 20;
        vm.ExposureEv = .71;
        await vm.ScheduledRenderTask;
        var proxy = vm.PreviewScene;
        await vm.AccurateSettleTask;
        Assert.Equal(PreviewAccuracyState.ProxyMemoryLimited, vm.PreviewAccuracy);
        Assert.NotNull(proxy);
        Assert.Same(proxy, vm.PreviewScene);
    }

    [AvaloniaFact]
    public async Task Superseded_settle_cannot_block_drag_or_overwrite_the_new_grade_and_cache_hit()
    {
        using var vm = new MainViewModel(() => 8L << 30) { AccurateSettleDelayMs = 0 };
        ((IRuntimeMemoryParticipant)vm).ApplyLimits(RuntimeMemoryPolicy.Resolve(MemoryProfile.Auto, 16L << 30));
        var lane = Field<SemaphoreSlim>(vm, "_accurateSettleLane");
        await lane.WaitAsync();
        try
        {
            await Open(vm, Scan(3001, 63), new FrameParams(), secondFrame: true);
            Assert.Equal(PreviewAccuracyState.Settling, vm.PreviewAccuracy);
            var old = vm.AccurateSettleTask;
            vm.ExposureEv = -.45;
            await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(5));
            await old.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.NotSame(old, vm.AccurateSettleTask);
        }
        finally { lane.Release(); }
        var settled = await Settled(vm);
        var completed = vm.AccurateSettleTask;
        typeof(MainViewModel).GetMethod("RenderNow", Private)!.Invoke(vm, null);
        await vm.ScheduledRenderTask;
        Assert.Same(completed, vm.AccurateSettleTask);
        Assert.Same(settled, Field<RenderedFrame>(vm, "_previewRenderedFrame"));
        Assert.Equal(PreviewAccuracyState.Accurate, vm.PreviewAccuracy);
        CompareExport(vm, settled);
    }

    [AvaloniaFact]
    public async Task Pressure_trim_keeps_healthy_settle_running_and_critical_trim_transitions_deterministically()
    {
        long available = 8L << 30;
        using var vm = new MainViewModel(() => available) { AccurateSettleDelayMs = 0 };
        var memory = (IRuntimeMemoryParticipant)vm;
        var lane = Field<SemaphoreSlim>(vm, "_accurateSettleLane");
        await lane.WaitAsync();
        try
        {
            await Open(vm, Scan(3001, 63), new FrameParams());
            Assert.Equal(PreviewAccuracyState.Settling, vm.PreviewAccuracy);
            // Non-critical trim (e.g. PreLargeDecodeTrim on 8 GB macOS) must not abort a healthy settle.
            await Task.Run(() => memory.TrimForPressure());
            Assert.False(vm.AccurateSettleTask.IsCompleted);
            Assert.Equal(PreviewAccuracyState.Settling, vm.PreviewAccuracy);
        }
        finally { lane.Release(); }
        CompareExport(vm, await Settled(vm));

        // Under genuine critical memory, background trim must cancel and settle state before task exit.
        await lane.WaitAsync();
        try
        {
            vm.ExposureEv = .42;
            await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(PreviewAccuracyState.Settling, vm.PreviewAccuracy);
            available = 512L << 20;
            await Task.Run(() => memory.TrimForPressure());
        }
        finally { lane.Release(); }
        await vm.AccurateSettleTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PreviewAccuracyState.ProxyMemoryLimited, vm.PreviewAccuracy);
    }
}
