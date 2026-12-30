using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.Application;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class DiWorkflowTests
{
    private readonly string _dir = Directory.CreateDirectory(
        Path.Combine(TestDataIsolation.Root, "di-" + Guid.NewGuid().ToString("N"))).FullName;

    [Theory]
    [InlineData(CaptureValueDomain.DecoupledPathA, 2.6)]
    [InlineData(CaptureValueDomain.BroadSpectrum, 2.9)]
    public void Frame_highlight_matches_roll_diagnostic_with_isolated_red_extrema(CaptureValueDomain domain, double expected)
    {
        var values = new ImageBuffer(200, 200);
        Array.Fill(values.Data, (float)Math.Pow(10, -1.2));
        // Keep both patches below the plateau rejection threshold after the border crop.
        for (int x = 40; x < 100; x++)
        {
            int index = (100 * values.Width + x) * 3;
            values.Data[index] = (float)Math.Pow(10, x < 80 ? -2.6 : -2.9);
            values.Data[index + 1] = (float)Math.Pow(10, x < 80 ? -2.6 : -2.3);
            values.Data[index + 2] = (float)Math.Pow(10, x < 80 ? -2.6 : -2.2);
        }
        var (span, _) = MainViewModel.EstimateFrameHighlight(values, values, [0, 0, 0], null, domain, false);
        var roll = FilmBase.DetectDMaxPerChannelResolvingBorderInset([values], [1, 1, 1], masks: [values],
            protectIndependentChannelExtrema: HighlightEndpointPolicy.Resolve(domain, false));
        Assert.Equal(expected, span![0], 6);
        Assert.Equal(roll!.Density, span);
    }

    private string Source(string name)
    {
        var image = new ImageBuffer(64, 48);
        for (int i = 0; i < image.Data.Length; i++) image.Data[i] = .02f + i % 73 / 100f;
        string path = Path.Combine(_dir, name);
        TiffIO.ExportTiff16(image, path);
        return path;
    }

    private static async Task Settle(MainViewModel vm)
    {
        for (int i = 0; i < 400 && vm.IsBusy; i++) await Task.Delay(25);
        Assert.True(vm.HasImage && !vm.IsBusy, vm.StatusText);
        await vm.ScheduledRenderTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(ColorPipelineVersion.LegacyV1, false)]
    [InlineData(ColorPipelineVersion.LegacyV1, true)]
    [InlineData(ColorPipelineVersion.ManagedV2, false)]
    [InlineData(ColorPipelineVersion.ManagedV2, true)]
    public async Task Opening_and_saving_preserve_the_old_pipeline_until_explicit_migration(ColorPipelineVersion version, bool lut)
    {
        string path = Path.Combine(_dir, "old.ncproj");
        string copy = Path.Combine(_dir, "copy.ncproj");
        Project.Save(path, new Project.Data
        {
            ColorPipelineVersion = version,
            Meta = new() { InputType = "tiff", TiffIsLinear = version == ColorPipelineVersion.LegacyV1 ? null : true },
            Frames = [new() { SourcePath = Source("old.tif"), Params = new() { ExposureEv = .75,
                PrintLut = lut ? "or.vision2383.d65" : "", DisplayReferredStage2 = false, WbGains = [1.2, 1, .9] } }],
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(path);
        await Settle(vm);
        Assert.Equal(version, vm.CurrentPipelineVersion);
        Assert.Equal(version == ColorPipelineVersion.LegacyV1, vm.UsesLegacyColorPipeline);
        Assert.True(vm.CanMigrateToDiV3);
        Assert.True(vm.ShowLegacyColorPipelineNotice);
        Assert.False(vm.HasDiPreLutControls);
        Assert.True(vm.ShowPrintLutPicker);
        Assert.False(vm.CanChooseRenderWorkflow);
        Assert.Contains($"v{(int)version}", vm.LegacyColorPipelineNotice);
        Assert.Contains($"v{(int)version}", vm.MigrationDialogText);
        Assert.Contains("DI v3", vm.MigrationDialogText);
        vm.DismissLegacyColorPipelineNotice();
        Assert.False(vm.ShowLegacyColorPipelineNotice);
        Assert.True(await vm.SaveProjectAsync(copy));
        var saved = Project.Load(copy);
        Assert.Equal(version, saved.ColorPipelineVersion);
        Assert.False(saved.Frames[0].Params.DisplayReferredStage2);
        Assert.Equal(new[] { 1.2, 1, .9 }, saved.Frames[0].Params.WbGains);
        await vm.OpenProjectAsync(copy);
        await Settle(vm);
        Assert.True(vm.ShowLegacyColorPipelineNotice);
        await vm.MigrateColorPipelineToV3Async();
        await Settle(vm);
        Assert.False(vm.CanMigrateToDiV3);
        Assert.False(vm.ShowLegacyColorPipelineNotice);
        Assert.Equal(lut, vm.HasDiPrinterLights);
        Assert.Equal(lut, vm.ShowPrintLutPicker);
        Assert.Equal(lut ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Native, vm.RenderWorkflow);
        Assert.Equal(.75, vm.ExposureEv);
        Assert.Contains(version == ColorPipelineVersion.LegacyV1 ? "auto" : "Linear", vm.ColorPipelineDiagnostic);
        string migrated = Path.Combine(_dir, "migrated.ncproj");
        Assert.True(await vm.SaveProjectAsync(migrated));
        Assert.Equal(ColorPipelineVersion.DiV3, Project.Load(migrated).ColorPipelineVersion);
        Assert.Equal(version, Project.Load(path).ColorPipelineVersion);
        await vm.OpenProjectAsync(path);
        await Settle(vm);
        await vm.LoadRollAsync([Source("new.tif")]);
        await Settle(vm);
        Assert.Equal(ColorPipelineVersion.DiV3, vm.CurrentPipelineVersion);
        Assert.False(vm.ShowLegacyColorPipelineNotice);
        Assert.Equal(RenderWorkflowMode.Native, vm.RenderWorkflow);
    }

    [Fact]
    public async Task Workflow_switch_is_lossless_undoable_and_reuses_the_prepared_negative()
    {
        using var vm = new MainViewModel(() => 2L << 30);
        ((IRuntimeMemoryParticipant)vm).ApplyLimits(RuntimeMemoryPolicy.Resolve(MemoryProfile.Auto, 16L << 30));
        await vm.LoadRollAsync([Source("first.tif"), Source("second.tif")]);
        await Settle(vm);
        Assert.True(vm.CanChooseRenderWorkflow);
        Assert.Equal(RenderWorkflowMode.Native, vm.RenderWorkflow);
        Assert.Contains("标准 · ", vm.RenderSettingsSummary);
        Assert.Contains("native optical", vm.ColorPipelineDiagnostic);
        Assert.False(vm.ShowPrintLutPicker);
        Assert.False(vm.HasDiPreLutControls);
        Assert.False(vm.HasDiPrinterLights);
        var cache = (FilmPreviewCache)typeof(MainViewModel).GetField("_filmPreviews",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(vm)!;
        long preparations = cache.Preparations, hits = cache.Hits;
        vm.RenderWorkflowIndex = 1;
        await Settle(vm);
        Assert.True(vm.ShowPrintLutPicker && vm.HasDiPreLutControls && vm.HasDiPrinterLights);
        Assert.Contains("电影 DI", vm.RenderSettingsSummary);
        Assert.Contains("现代数字电影", vm.RenderSettingsSummary);
        Assert.Contains("cinema DI", vm.ColorPipelineDiagnostic);
        Assert.Equal(0, vm.PrintLutIndex);
        Assert.True(cache.Hits > hits);
        Assert.Equal(preparations, cache.Preparations);
        vm.PrintLutIndex = 1;
        vm.ExposureEv = .3;
        vm.PrintExposureEv = .75;
        vm.PrinterLightR = -3;
        await Settle(vm);
        var look = vm.RenderParamsForTest();
        Assert.NotEmpty(look.PrintLut);
        vm.RenderWorkflowIndex = 0;
        await Settle(vm);
        Assert.False(vm.ShowPrintLutPicker || vm.CanEditPrintLutContract || vm.HasDiPreLutControls || vm.HasDiPrinterLights);
        Assert.Empty(vm.PrintLutTargetNote);
        Assert.All(vm.Frames, f => Assert.Equal(RenderWorkflowMode.Native, f.Params.RenderWorkflow));
        Assert.Equal(preparations, cache.Preparations);
        vm.Undo();
        Assert.All(vm.Frames, f => Assert.Equal(RenderWorkflowMode.CinemaDi, f.Params.RenderWorkflow));
        vm.Redo();
        Assert.Equal(RenderWorkflowMode.Native, vm.RenderWorkflow);
        string path = Path.Combine(_dir, "native.ncproj");
        Assert.True(await vm.SaveProjectAsync(path));
        await vm.OpenProjectAsync(path);
        await Settle(vm);
        Assert.Equal(RenderWorkflowMode.Native, vm.RenderWorkflow);
        vm.RenderWorkflowIndex = 1;
        await Settle(vm);
        var restored = vm.RenderParamsForTest();
        Assert.Equal(look.PrintLut, restored.PrintLut);
        Assert.Equal(look.PrintLutOutput, restored.PrintLutOutput);
        Assert.Equal(look.PrintExposureEv, restored.PrintExposureEv);
        Assert.Equal(look.PrinterLights, restored.PrinterLights);
        Assert.Equal(look.ExposureEv, restored.ExposureEv);

        vm.RenderWorkflowIndex = 0;
        vm.ResetAdjustments();
        Assert.Equal(0, vm.ExposureEv);
        vm.RenderWorkflowIndex = 1;
        Assert.Equal(look.PrintExposureEv, vm.PrintExposureEv);
        Assert.Equal(look.PrinterLights, vm.RenderParamsForTest().PrinterLights);
    }

    [Fact]
    public async Task Offline_dormant_LUT_does_not_block_native_preview_or_export()
    {
        string path = Path.Combine(_dir, "offline.ncproj");
        var p = new FrameParams { PrintLut = Path.Combine(_dir, "missing.cube"), PrintLutOutput = "Srgb" };
        Project.Save(path, new Project.Data { Frames = [new() { SourcePath = Source("a.tif"), Params = p }] });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(path);
        await Settle(vm);
        Assert.False(vm.HasProjectDependencyWarning);
        Assert.Equal(p.PrintLut, vm.RenderParamsForTest().PrintLut);
        Assert.Equal(p.PrintLutOutput, vm.RenderParamsForTest().PrintLutOutput);
        string output = Path.Combine(_dir, "native.tif");
        await vm.ExportAsync(output, new ExportOptions { KeepSourceExif = false });
        Assert.True(File.Exists(output), vm.StatusText);
    }

    [Fact]
    public async Task Live_grade_survives_history_switch_clipboard_sync_virtual_copy_and_reopen()
    {
        using var vm = new MainViewModel();
        Assert.Equal(ColorPipelineVersion.DiV3, vm.CurrentPipelineVersion);
        await vm.LoadRollAsync([Source("a.tif"), Source("b.tif")]);
        await Settle(vm);
        Assert.Equal(ColorPipelineVersion.DiV3, vm.CurrentPipelineVersion);
        Assert.False(vm.ShowLegacyColorPipelineNotice);
        vm.RenderWorkflowIndex = 1;
        Assert.True(vm.HasDiPrinterLights);
        Assert.True(vm.Sync.DiPrintGrade);
        vm.BeginInteractive();
        vm.PrintExposureEv = .25;
        vm.PrintExposureEv = .75;
        vm.PrinterLightR = -1;
        vm.PrinterLightG = 2;
        vm.PrinterLightB = 3.5;
        vm.EndInteractive();
        void AssertGrade()
        {
            Assert.True(vm.HasNonNeutralDiPrintGrade);
            Assert.Equal((.75, -1d, 2d, 3.5), (vm.PrintExposureEv, vm.PrinterLightR, vm.PrinterLightG, vm.PrinterLightB));
            Assert.Equal(new double[] { -1, 2, 3.5 }, vm.RenderParamsForTest().PrinterLights);
        }
        AssertGrade();
        vm.Undo();
        Assert.False(vm.HasNonNeutralDiPrintGrade);
        vm.Redo();
        AssertGrade();
        vm.ResetDiPrintGrade();
        Assert.False(vm.HasNonNeutralDiPrintGrade);
        vm.Undo();
        AssertGrade();
        vm.CopyScene();
        vm.PrinterLightR = 7;
        vm.CurrentFrame = vm.Frames[1];
        await Settle(vm);
        Assert.False(vm.HasNonNeutralDiPrintGrade);
        Assert.Equal(7, vm.Frames[0].Params.PrinterLights[0]);
        vm.PasteSceneToCurrent();
        AssertGrade();
        vm.Sync.DiPrintGrade = false;
        vm.ApplySceneToTargets();
        Assert.Equal(7, vm.Frames[0].Params.PrinterLights[0]);
        vm.Sync.DiPrintGrade = true;
        vm.ApplySceneToTargets();
        Assert.Equal(-1, vm.Frames[0].Params.PrinterLights[0]);
        vm.Undo();
        Assert.Equal(7, vm.Frames[0].Params.PrinterLights[0]);
        vm.Redo();
        vm.CurrentFrame = vm.Frames[0];
        await Settle(vm);
        AssertGrade();
        vm.CreateVirtualCopies();
        await Settle(vm);
        Assert.True(vm.CurrentFrame!.IsVirtual);
        AssertGrade();
        vm.PrinterLightB = -6;
        string copy = Path.Combine(_dir, "edited.ncproj");
        Assert.True(await vm.SaveProjectAsync(copy));
        await vm.OpenProjectAsync(copy);
        await Settle(vm);
        AssertGrade();
        Assert.Equal(3, vm.Frames.Count);
        Assert.Equal(-6, vm.Frames[1].Params.PrinterLights[2]);
        Assert.Equal(3.5, vm.Frames[2].Params.PrinterLights[2]);
        vm.ResetAdjustments();
        Assert.False(vm.HasNonNeutralDiPrintGrade);
    }

    [Fact]
    public async Task Separate_passes_in_one_drag_reuse_the_same_stage_one_and_undo_together()
    {
        using var vm = new MainViewModel(() => 2L << 30);
        await vm.LoadRollAsync([Source("drag.tif")]);
        await Settle(vm);
        vm.RenderWorkflowIndex = 1;
        await Settle(vm);
        var cache = (FilmPreviewCache)typeof(MainViewModel).GetField("_filmPreviews",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(vm)!;
        vm.BeginInteractive();
        vm.PrintExposureEv = .5;
        await vm.InteractiveRenderTask;
        long preparations = cache.Preparations, hits = cache.Hits;
        await Task.Delay(550); // Longer than the ordinary edit debounce.
        vm.PrintExposureEv = 1;
        await vm.InteractiveRenderTask;
        Assert.Equal(preparations, cache.Preparations);
        Assert.Equal(hits + 1, cache.Hits);
        vm.EndInteractive();
        vm.Undo();
        Assert.Equal(0, vm.PrintExposureEv);
    }

    [Fact]
    public void Di_control_visibility_tracks_film_type()
    {
        using var vm = new MainViewModel();
        vm.RenderWorkflowIndex = 1;
        vm.FilmTypeIndex = 2;
        Assert.True(vm.HasDiPreLutControls);
        Assert.False(vm.HasDiPrinterLights);
        vm.FilmTypeIndex = 1;
        Assert.False(vm.HasDiPreLutControls);
        Assert.False(vm.HasDiPrinterLights);
        vm.FilmTypeIndex = 0;
        Assert.True(vm.HasDiPrinterLights);
    }

    [Theory]
    [InlineData(RenderWorkflowMode.Native)]
    [InlineData(RenderWorkflowMode.CinemaDi)]
    public async Task Single_and_batch_handoffs_write_the_selected_Cineon_pixels_without_ICC(RenderWorkflowMode mode)
    {
        string source = Source("scan.tif");
        using var vm = new MainViewModel();
        await vm.LoadRollAsync([source]);
        await Settle(vm);
        await vm.SetTiffInputAssumptionAsync(TiffInputAssumption.Linear);
        vm.RenderWorkflow = mode;
        vm.PrintExposureEv = .5;
        vm.PrinterLightB = 4;
        vm.ExposureEv = 1;
        await Settle(vm);
        var options = new ExportOptions { ExportLinear = true, EmbedIcc = false, KeepSourceExif = false };
        string single = Path.Combine(_dir, "handoff.tif");
        await vm.ExportAsync(single, options);
        Assert.True(File.Exists(single), vm.StatusText);
        Assert.Contains("Cineon", vm.StatusText);
        await vm.ExportRollAsync(Path.Combine(_dir, "batch"), options);
        Assert.NotNull(vm.LastBatchExportJob);
        Assert.Contains("Cineon", vm.LastBatchExportJob.OptionsSummary);
        Assert.DoesNotContain("ACEScg", vm.LastBatchExportJob.OptionsSummary);
        var item = Assert.Single(vm.LastBatchExportJob.Items);
        Assert.Equal(BatchExportState.Completed, item.State);
        using var cmm = new LittleCmsEngine();
        var working = RasterInput.LoadWorkingFrame(source, TiffInputAssumption.Linear, ColorPipelineVersion.DiV3, cmm);
        var p = vm.RenderParamsForTest();
        p.OutputIntent = OutputIntent.None;
        p.ExposureEv = 0; // Post-LUT trim must have no effect on either intermediate.
        var expected = Pipeline.Render(working, p, ColorPipelineVersion.DiV3, cmm).Pixels;
        foreach (string path in new[] { single, item.OutputPath! })
        {
            using Tiff tif = Tiff.Open(path, "r")!;
            Assert.Null(TiffIO.ReadIccBytes(tif));
            Assert.Equal(32, tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
            Assert.Equal(SampleFormat.IEEEFP, (SampleFormat)tif.GetField(TiffTag.SAMPLEFORMAT)[0].ToInt());
            string description = tif.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString();
            Assert.Contains("Cineon Printing Density Log", description);
            Assert.Contains("95..1023, 0.002 D/code", description);
            Assert.DoesNotContain("ACEScg", description);
            var row = new byte[tif.ScanlineSize()];
            Assert.True(tif.ReadScanline(row, 0));
            Assert.Equal(expected.Data[..(row.Length / 4)], MemoryMarshal.Cast<byte, float>(row).ToArray());
        }
    }
}
