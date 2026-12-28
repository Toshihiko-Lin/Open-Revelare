using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class DarkroomWorkbenchTests
{
    private static async Task<MainViewModel> Open()
    {
        var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        await PhaseBRoll.Settle(vm);
        return vm;
    }

    private static T Field<T>(MainViewModel vm, string name) => (T)typeof(MainViewModel)
        .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
    private static int UndoDepth(MainViewModel vm) => Field<System.Collections.ICollection>(vm, "_undo").Count;
    private static double[] U(MainViewModel vm) => vm.RenderParamsForTest().DarkroomSettings.EnlargerLogExposure;
    private static RenderCacheKey RenderKey(MainViewModel vm) => PreviewParametersKey.Render(vm.RenderParamsForTest(), ColorPipelineVersion.DiV3);

    [Fact]
    public async Task Reflective_print_keeps_the_roll_peak_and_three_independent_finishes()
    {
        using var vm = await PhaseBRoll.Open();
        vm.Frames[1].Params.HdrPeakNits = 1000;
        vm.CurrentFrame = vm.Frames[1];
        await PhaseBRoll.Settle(vm);
        vm.Shadows = .25;
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.Shadows = -.5;
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        Assert.True(vm.IsDarkroomWorkflow && vm.HdrEnabled);
        Assert.False(vm.IsEffectiveHdrEnabled || vm.CanToggleHdr);
        Assert.Equal(1000, vm.HdrPeakNits, 7);
        Assert.Equal(0, vm.ExportHdrLimitStops);
        Assert.Equal(1, vm.DisplayHdrHeadroom);
        Assert.Contains("SDR", vm.OutputTargetSummary);
        vm.DarkroomPaperIndex = 1;
        vm.EnlargerExposureStops = .5;
        vm.DarkroomPaperPreflashPercent = 3;
        vm.Shadows = .6;
        vm.ResetAdjustments();
        Assert.Equal(1, vm.DarkroomPaperIndex);
        Assert.Equal(0, vm.EnlargerExposureStops);
        Assert.Equal(0, vm.DarkroomPaperPreflash);
        Assert.True(vm.RenderParamsForTest().ActiveFinish.IsNeutral);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.Equal(.25, vm.Shadows);
        Assert.True(vm.IsEffectiveHdrEnabled && vm.CanToggleHdr);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.Equal(-.5, vm.Shadows);
        Assert.Equal(1000, vm.HdrPeakNits, 7);
    }

    [Fact]
    public async Task Head_and_easel_are_view_preferences_only()
    {
        using var vm = await Open();
        vm.EnlargerYellowCc = 26;
        vm.StepEnlargerStops(.5);
        var original = U(vm);
        var render = vm.ScheduledRenderTask;
        int edit = Field<int>(vm, "_editVersion");
        var before = RenderKey(vm);
        var frame = vm.CurrentFrame!;
        var state = (frame.HasEdits, vm.CanUndo, vm.CanRedo);
        for (int i = 0; i < 100; i++)
        {
            vm.EnlargerHeadMode = DarkroomHeadMode.AdditiveRgb;
            vm.EnlargerHeadMode = DarkroomHeadMode.SubtractiveYmc;
        }
        vm.ShowEaselBlades = false;
        Assert.Equal(3, vm.DarkroomPaperBaseDisplayRgb.Length);
        Assert.Equal(before, RenderKey(vm));
        Assert.Equal(original.Select(BitConverter.DoubleToInt64Bits), U(vm).Select(BitConverter.DoubleToInt64Bits));
        Assert.Equal(edit, Field<int>(vm, "_editVersion"));
        Assert.Same(render, vm.ScheduledRenderTask);
        Assert.Equal(state, (frame.HasEdits, vm.CanUndo, vm.CanRedo));
        Assert.Equal("14.1 s", vm.EnlargerTimerSecondsText);
    }

    [Fact]
    public async Task Paper_controls_and_sampling_reuse_prepared_film()
    {
        using var vm = await Open();
        var cache = Field<FilmPreviewCache>(vm, "_filmPreviews");
        long start = cache.Preparations;
        foreach (Action change in new Action[]
        {
            () => vm.DarkroomPaperIndex = 1, () => vm.DarkroomPaperMatte = .4,
            () => vm.DarkroomPaperPreflashPercent = 3, () => vm.EnlargerExposureStops = .5,
            () => vm.EnlargerYellowCc = 10, () => vm.EnlargerMagentaCc = 20, () => vm.EnlargerCyanCc = -3,
            () => vm.Shadows = .2, () => vm.SampleDarkroomGrey(.2, .2, .4, .4, true),
            () => vm.DarkroomPaperStock = "ilford-mgfb", () => vm.DarkroomPaperGrade = 3.5,
            () => vm.DarkroomBwToning = "warm",
        })
        {
            var previous = RenderKey(vm);
            change();
            await PhaseBRoll.Settle(vm);
            Assert.Equal(previous.Film, RenderKey(vm).Film);
            Assert.NotEqual(previous, RenderKey(vm));
            Assert.Equal(start, cache.Preparations);
        }
        Assert.True(cache.Hits > 0);
    }

    [AvaloniaFact]
    public async Task Ring_recenters_and_commits_once_or_cancels_without_history()
    {
        using var vm = await Open();
        var cache = Field<FilmPreviewCache>(vm, "_filmPreviews");
        long start = cache.Preparations;
        int depth = UndoDepth(vm);
        var before = U(vm);
        vm.BeginRingAroundSession();
        Assert.Equal(7, vm.RingAroundTiles.Count);
        Assert.All(vm.RingAroundTiles, t => Assert.NotNull(t.Thumbnail));
        foreach (string label in new[] { "+Y", "+M" })
        {
            var tile = vm.RingAroundTiles.Single(t => t.Label == label);
            vm.StepRingAroundCandidate(tile);
            Assert.Equal(tile.EnlargerLogExposure, U(vm));
            Assert.Equal(U(vm), vm.RingAroundTiles[0].EnlargerLogExposure);
            Assert.Equal(depth, UndoDepth(vm));
        }
        var chosen = U(vm);
        vm.StepRingAroundCandidate(0);
        Assert.True(vm.IsRingAroundOpen);
        Assert.Equal("Y +20 · M +20 · C 0", vm.RingOffsets);
        vm.CommitRingAroundSession();
        Assert.False(vm.IsRingAroundOpen);
        Assert.Equal(depth + 1, UndoDepth(vm));
        Assert.Equal(chosen, U(vm));
        vm.Undo();
        Assert.Equal(depth, UndoDepth(vm));
        Assert.Equal(before, U(vm));
        vm.IsRingAroundOpen = true;
        vm.StepRingAroundCandidate(5);
        vm.IsRingAroundOpen = false;
        Assert.Equal(before, U(vm));
        Assert.Equal(depth, UndoDepth(vm));
        Assert.True(vm.CanRedo);
        Assert.Equal(start, cache.Preparations);
    }

    [AvaloniaFact]
    public async Task Test_strips_and_grades_follow_the_active_print()
    {
        using var vm = await Open();
        vm.EnlargerYellowCc = 18;
        double y = vm.EnlargerYellowCc;
        vm.IsTestStripOpen = true;
        Assert.Equal(5, vm.TestStripTiles.Count);
        int width = vm.TestStripTiles[0].Thumbnail.PixelSize.Width;
        vm.TestStripSameRoiMode = true;
        vm.TestStripStepCount = 7;
        vm.TestStripStepStops = .5;
        Assert.Equal(7, vm.TestStripTiles.Count);
        Assert.All(vm.TestStripTiles, t => Assert.True(t.Thumbnail.PixelSize.Width > width));
        vm.ApplyTestStripStep(vm.TestStripSteps[4]);
        Assert.Equal(.5, vm.EnlargerExposureStops, 10);
        Assert.Equal(y, vm.EnlargerYellowCc, 10);
        vm.IsTestStripOpen = false;
        vm.Monochrome = true;
        Assert.True(vm.IsDarkroomMonochromePaper);
        vm.IsGradeStripOpen = true;
        Assert.Equal(7, vm.GradeStripTiles.Count);
        Assert.Equal("00", vm.GradeStripTiles[0].Label);
        vm.SelectGradeStripGrade(4);
        Assert.Equal(4, vm.DarkroomPaperGrade);
        Assert.Equal(4, Assert.Single(vm.GradeStripTiles, t => t.IsActive).Grade);
        vm.Undo();
        Assert.Equal(2, vm.DarkroomPaperGrade);
    }

    private static (ImageBuffer, ImageBuffer) Correction() =>
        (new ImageBuffer(2, 1, [.4f, .4f, .4f, .99f, .99f, .99f]),
         new ImageBuffer(2, 1, [.5f, .4f, .4f, .1f, .8f, .9f]));

    [Fact]
    public async Task Smart_filter_preserves_luminance_and_ignores_paper_white()
    {
        using var vm = await Open();
        int depth = UndoDepth(vm);
        int calls = 0;
        vm.DeepWbRunnerOverride = image => ++calls == 1 ? Correction() : (image, image);
        await vm.AutoDarkroomFilterAiAsync();
        Assert.Equal(2, calls);
        var u = U(vm);
        Assert.True(u[0] < 0 && u[1] > 0 && u[2] > 0);
        Assert.Equal(0, .2126 * u[0] + .7152 * u[1] + .0722 * u[2], 10);
        Assert.Equal(depth + 1, UndoDepth(vm));
        vm.Undo();
        Assert.Equal(depth, UndoDepth(vm));
        Assert.All(U(vm), v => Assert.Equal(0, v));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Smart_filter_discards_stale_work(bool switchFrame)
    {
        using var vm = await Open();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        vm.DeepWbRunnerOverride = _ =>
        {
            started.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return Correction();
        };
        var pending = vm.AutoDarkroomFilterAiAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (switchFrame) vm.CurrentFrame = vm.Frames[1];
        else vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        release.Set();
        await pending;
        await PhaseBRoll.Settle(vm);
        Assert.All(vm.Frames, f => Assert.All(f.Params.DarkroomSettings.EnlargerLogExposure, v => Assert.Equal(0, v)));
        Assert.All(U(vm), v => Assert.Equal(0, v));
    }

    [Fact]
    public async Task Paper_batch_sync_clipboard_and_project_preserve_independent_groups()
    {
        using var vm = await Open();
        vm.DarkroomPaperIndex = 1;
        vm.DarkroomPaperMatte = .25;
        vm.DarkroomBorderPercent = 6;
        vm.StepEnlargerStops(.5);
        var other = vm.Frames[1];
        vm.ApplyDarkroomPaperToRoll();
        Assert.Equal(6, other.Params.DarkroomSettings.PaperBorderPercent);
        Assert.Equal(.25, other.Params.DarkroomSettings.PaperSurfaceMatte);
        Assert.All(other.Params.DarkroomSettings.EnlargerLogExposure, v => Assert.Equal(0, v));
        vm.Undo();
        Assert.Equal(0, other.Params.DarkroomSettings.PaperSurfaceMatte);
        vm.Sync.DarkroomPaper = false;
        vm.ApplySceneToTargets();
        Assert.Equal(U(vm), other.Params.DarkroomSettings.EnlargerLogExposure);
        Assert.Equal(0, other.Params.DarkroomSettings.PaperSurfaceMatte);
        vm.Sync.DarkroomPaper = true;
        vm.Sync.DarkroomEnlarger = false;
        vm.CopyScene();
        vm.DarkroomPaperMatte = 0;
        vm.StepEnlargerStops(.25);
        vm.PasteSceneToCurrent();
        Assert.Equal(.25, vm.DarkroomPaperMatte);
        Assert.Equal(.75, vm.EnlargerExposureStops, 8);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        vm.Shadows = .4;
        vm.PasteSceneToCurrent();
        Assert.Equal(.4, vm.Shadows);
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        vm.Shadows = -.15;
        string path = Path.ChangeExtension(vm.CurrentFrame!.Path, "ncproj");
        Assert.True(await vm.SaveProjectAsync(path), vm.StatusText);
        using var reopened = new MainViewModel();
        await reopened.OpenProjectAsync(path);
        await PhaseBRoll.Settle(reopened);
        Assert.True(reopened.IsDarkroomWorkflow);
        Assert.Equal(vm.DarkroomPaperStock, reopened.DarkroomPaperStock);
        Assert.Equal(.25, reopened.DarkroomPaperMatte);
        Assert.Equal(6, reopened.DarkroomBorderPercent);
        Assert.Equal(U(vm), U(reopened));
        Assert.Equal(-.15, reopened.Shadows);
    }

    [AvaloniaFact]
    public async Task Missing_border_defaults_to_three_and_explicit_zero_survives_project_reload()
    {
        Assert.Equal(3, System.Text.Json.JsonSerializer.Deserialize<DarkroomModeSettings>("{}")!.PaperBorderPercent);
        using var vm = await Open();
        var frame = vm.CurrentFrame!;
        Assert.Equal(3, vm.DarkroomBorderPercent);
        Assert.False(frame.HasEdits);
        vm.DarkroomBorderPercent = 0;
        string path = Path.ChangeExtension(frame.Path, "ncproj");
        Assert.True(await vm.SaveProjectAsync(path), vm.StatusText);
        Assert.Equal(0, frame.Params.Clone().DarkroomSettings.PaperBorderPercent);
        Assert.True(frame.HasEdits);
        using var reopened = new MainViewModel();
        await reopened.OpenProjectAsync(path);
        await PhaseBRoll.Settle(reopened);
        Assert.Equal(0, reopened.DarkroomBorderPercent);
    }

    [AvaloniaFact]
    public async Task Pending_ring_edits_never_reach_the_outgoing_frame_or_project()
    {
        using var vm = await Open();
        var frame = vm.CurrentFrame!;
        vm.StepEnlargerStops(.5);
        var original = U(vm);
        vm.SetDarkroomViewport((.2, .2, .2, .2));
        vm.BeginRingAroundSession();
        Assert.True(vm.RingAroundTiles[0].Thumbnail!.PixelSize.Width < 40);
        vm.StepRingAroundCandidate(6);
        string path = Path.ChangeExtension(frame.Path, "ncproj");
        Assert.True(await vm.SaveProjectAsync(path), vm.StatusText);
        Assert.Equal(original, frame.Params.DarkroomSettings.EnlargerLogExposure);
        vm.CurrentFrame = vm.Frames[1];
        await PhaseBRoll.Settle(vm);
        Assert.False(vm.IsRingAroundOpen);
        Assert.Equal(original, frame.Params.DarkroomSettings.EnlargerLogExposure);
        using var reopened = new MainViewModel();
        await reopened.OpenProjectAsync(path);
        await PhaseBRoll.Settle(reopened);
        Assert.Equal(original, reopened.Frames[0].Params.DarkroomSettings.EnlargerLogExposure);
    }

}

[Collection("Workbench controls")]
public sealed class DarkroomWorkbenchControlTests
{
    [AvaloniaFact]
    public void Ring_candidates_fit_the_padded_window_and_shrink_with_it()
    {
        var panel = new RingAroundPanel();
        for (int i = 0; i < 7; i++) panel.Children.Add(new Button());
        foreach (double width in new[] { 368d, 366d, 288d })
        {
            panel.Measure(new Avalonia.Size(width, double.PositiveInfinity));
            Assert.Equal(width, panel.DesiredSize.Width);
            panel.Arrange(new Avalonia.Rect(panel.DesiredSize));
            Assert.All(panel.Children, child =>
            {
                Assert.InRange(child.Bounds.Left, 0, width);
                Assert.InRange(child.Bounds.Right, child.Bounds.Left, width);
                Assert.InRange(child.Bounds.Bottom, child.Bounds.Top, panel.Bounds.Height);
            });
        }
    }

    [AvaloniaFact]
    public async Task Real_window_uses_carrier_manages_tools_and_routes_keys()
    {
        // Give the synchronous headless window an already decoded negative. The async VM
        // tests above cover real TIFF admission, frame changes and project persistence.
        using var vm = new MainViewModel(() => 2L << 30) { HasImage = true };
        var frame = new RollFrame(PhaseBRoll.Source());
        vm.Frames.Add(frame);
        var encoding = new UncharacterizedPixelEncoding(CaptureKind.Synthetic, "test",
            CompatibilityPolicy.LegacyTreatNumbersAsWorking, TransferState.Unknown, NumericRange.Extended);
        var source = new WorkingFrame(new ImageBuffer(32, 24), WorkingSpaceId.LinearAcesCgV1,
            WorkingAdmission.LegacyUncharacterizedPassthrough, new SourceDescriptor("test", "test", encoding, "test"));
        void Set(string name, object value) => typeof(MainViewModel)
            .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, value);
        Set("_currentFrame", frame);
        Set("_previewWorking", source);
        Set("_paramsLoaded", true);
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm };
        T Get<T>(string name) where T : Control => window.FindControl<T>(name)!;
        var option = Get<Button>("DarkroomWorkflowOption");
        Assert.True(option.IsEnabled);
        option.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(vm.IsDarkroomWorkflow);
        Assert.False(Get<Border>("FilmRail").IsVisible || Get<Border>("DiTimelineContainer").IsVisible);
        Assert.True(Get<Border>("DarkroomCarrierBar").IsVisible && Get<StackPanel>("DarkroomInspectorPanel").IsVisible);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        window.UpdateLayout();
        var dock = Get<Border>("ProofingDock");
        var preview = Get<Border>("PreviewViewport");
        Assert.Same(preview.Parent, dock.Parent);
        Assert.True(Grid.GetRow(dock) > Grid.GetRow(preview));
        Assert.Null(window.FindControl<Control>("DarkroomToolRail"));
        var sheet = Get<Grid>("ContactSheetLayer");
        var carrier = Get<ToggleButton>("DarkroomCarrierButton");
        var summary = Get<StackPanel>("DarkroomOutputSummary");
        var render = Get<Button>("RenderSummaryButton");
        Assert.True(dock.IsVisible);
        Assert.Contains("tonal", Get<Button>("SyncControllerButton").Classes);
        Assert.Contains("primary", Get<Button>("DustApplyBtn").Classes);
        Assert.DoesNotContain("primary", Get<Button>("ExportButton").Classes);
        Assert.True(Get<Button>("SmartFilterButton").IsEnabled);
        Assert.Equal(0, Get<Grid>("WorkspaceGrid").ColumnDefinitions[0].ActualWidth);
        Assert.False(Get<Expander>("WorkflowCurves").IsVisible);
        Assert.Equal(30, dock.Bounds.Height);
        double beforeDock = preview.Bounds.Height;
        vm.IsTestStripOpen = true;
        window.UpdateLayout();
        Assert.True(preview.Bounds.Height < beforeDock && preview.Bounds.Bottom <= dock.Bounds.Top);
        Assert.True(window.EaselPaper.IsVisible && window.RequiresManagedOverlay);
        vm.DarkroomBorderPercent = 0;
        vm.ShowEaselBlades = false;
        Assert.False(window.RequiresManagedOverlay);
        Click(Get<Button>("DetachProof"));
        window.UpdateLayout();
        Assert.False(dock.IsVisible);
        Assert.True(preview.Bounds.Height >= beforeDock);
        vm.IsHdCurveOpen = true;
        Assert.False(vm.IsTestStripOpen);
        Assert.Single(window.OwnedWindows, w => w.Content == Get<Grid>("ProofingContent")).Close();
        vm.IsHdCurveOpen = false;
        window.UpdateLayout();
        Assert.Equal(beforeDock, preview.Bounds.Height);
        Assert.Equal(26, Get<Button>("DarkroomPrevBtn").Bounds.Width);
        Assert.Equal(32, Get<Border>("PreviewToolbar").Bounds.Height);
        Assert.True(summary.IsVisible);
        Assert.False(render.IsVisible);
        Assert.Contains("SDR", Get<TextBlock>("DarkroomOutputSummaryText").Text);
        var dust = Get<ToggleButton>("DustToolBtn");
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(52, Get<Border>("TimerWellBorder").Bounds.Height);
        var plus = Get<Button>("EnlargerStepPlus");
        Click(plus);
        Assert.Equal(.25, vm.EnlargerExposureStops, 6);
        vm.EnlargerExposureStops = 4;
        Assert.False(plus.IsEnabled);
        vm.EnlargerExposureStops = -4;
        Assert.False(Get<Button>("EnlargerStepMinus").IsEnabled);
        vm.EnlargerExposureStops = 0;
        dust.IsChecked = true;
        Click(dust);
        Assert.True(Get<TextBlock>("DustReviewStatus").IsVisible);
        Assert.True(dock.IsVisible);
        Assert.False(window.ProofingContent.IsEnabled);
        Assert.True(Get<ScrollViewer>("DustInspectorPanel").IsEffectivelyVisible);
        Assert.False(window.InspectorWorkspace.IsEffectivelyVisible);
        var mask = Get<ToggleButton>("DustMaskViewBtn");
        mask.IsChecked = true;
        Click(mask);
        Assert.True(vm.ShowDustMask);
        Press(Key.K);
        Assert.False(vm.ShowDustMask);
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.K });
        Assert.True(vm.ShowDustMask && mask.IsChecked == true);
        Assert.True(Get<Button>("DustCancelBtn").IsVisible && Get<Button>("DustApplyBtn").IsVisible);
        Assert.False(Get<TextBlock>("ContextStatus").IsVisible || Get<Button>("TaskCenterButton").IsVisible);
        Assert.False(summary.IsVisible || render.IsVisible);
        dust.IsChecked = false;
        Click(dust);
        Assert.True(summary.IsVisible);
        for (int i = 1; i < 37; i++) vm.Frames.Add(new RollFrame(PhaseBRoll.Source()));
        Click(carrier);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(sheet.IsVisible && window.RequiresManagedOverlay);
        Assert.False(dock.IsVisible);
        Assert.True(window.DarkroomCarrierBar.IsVisible && window.PreviewToolbar.IsVisible);
        Assert.Equal(new Avalonia.Size(780, 479), window.ContactLightTable.Bounds.Size);
        Assert.Single(sheet.GetVisualDescendants().OfType<Button>(), b => b.Content as string == Loc.T("← 返回放印"));
        var grid = Get<ItemsControl>("ContactSheetGrid");
        var viewport = window.ContactLightTable.Bounds;
        var metrics = ContactSheetLayout.Compute(viewport.Width, viewport.Height, vm.Frames.Count);
        Assert.Equal(metrics.PageSize, grid.ItemCount);
        var tiles = grid.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("contactTile")).ToArray();
        Assert.Equal(metrics.PageSize, tiles.Length);
        Assert.All(tiles, tile =>
        {
            Assert.Equal(metrics.CellWidth, tile.Bounds.Width);
            Assert.Equal(metrics.CellHeight, tile.Bounds.Height);
        });
        Assert.True(tiles[0].IsFocused);
        Press(Key.Space);
        Press(Key.PageDown);
        Press(Key.Space);
        Assert.True(frame.IsSelected && vm.Frames[metrics.PageSize].IsSelected);
        Press(Key.Left);
        Assert.Equal($"1 / {ContactSheetLayout.Compute(viewport.Width, viewport.Height, 37).PageCount}", Get<TextBlock>("ContactSheetPageText").Text);
        Press(Key.Right);
        Assert.Equal($"2 / {ContactSheetLayout.Compute(viewport.Width, viewport.Height, 37).PageCount}", Get<TextBlock>("ContactSheetPageText").Text);
        vm.Frames.RemoveAt(36);
        Assert.Equal($"2 / {ContactSheetLayout.Compute(viewport.Width, viewport.Height, 36).PageCount}", Get<TextBlock>("ContactSheetPageText").Text);
        Press(Key.Escape);
        Assert.Same(frame, vm.CurrentFrame);
        Assert.Equal(2, vm.SelectedFrameCount);
        if (window.IsContactsTransitioning) await Task.Delay(200);
        Assert.False(sheet.IsVisible || window.RequiresManagedOverlay);
        Assert.True(dock.IsVisible);
        Assert.Equal(0, grid.ItemCount);
        vm.IsHdCurveOpen = true;
        var dialog = new ExportDialog(false, vm.CurrentOutputSpace, 2.3, pipelineVersion: ColorPipelineVersion.DiV3,
            renderWorkflow: RenderWorkflowMode.Darkroom, paperBorderPercent: 6);
        Assert.Equal(0, dialog.Collect().HdrLimitStops);
        var border = dialog.FindControl<CheckBox>("IncludeDarkroomPaperBorder")!;
        Assert.True(border.IsVisible && border.IsEnabled && dialog.Collect().IncludeDarkroomPaperBorder);
        Assert.Contains("6%", border.Content?.ToString());
        border.IsChecked = false;
        Assert.False(dialog.Collect().IncludeDarkroomPaperBorder);
        var curve = Get<DarkroomHdCurveView>("HdCurvePlot");
        Assert.NotNull(curve.Data);
        Assert.Same(vm.HdPlotData, curve.Data);
        var initial = curve.Data;
        vm.DarkroomPaperMatte = .5;
        Assert.NotSame(initial, curve.Data);
        vm.DarkroomBorderPercent = 6;
        Assert.True(Get<Border>("EaselPaper").IsVisible);
        vm.BeginRingAroundSession();
        vm.StepRingAroundCandidate(1);
        Assert.True(Get<Grid>("RingAroundView").IsVisible);
        Click(carrier);
        Press(Key.Escape);
        if (window.IsContactsTransitioning) await Task.Delay(200);
        Assert.False(sheet.IsVisible);
        Assert.True(vm.IsRingAroundOpen && !vm.IsHdCurveOpen && window.RequiresManagedOverlay);
        Assert.True(Get<Border>("EaselPaper").IsVisible);
        void Press(Key key) => window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
        Press(Key.Escape);
        Assert.False(vm.IsRingAroundOpen);
        Assert.False(vm.IsHdCurveOpen);
        Assert.All(vm.RenderParamsForTest().DarkroomSettings.EnlargerLogExposure, v => Assert.Equal(0, v));
        vm.BeginRingAroundSession();
        vm.StepRingAroundCandidate(3);
        var chosen = vm.RenderParamsForTest().DarkroomSettings.EnlargerLogExposure;
        Press(Key.Enter);
        Assert.False(vm.IsRingAroundOpen);
        Assert.Equal(chosen, vm.RenderParamsForTest().DarkroomSettings.EnlargerLogExposure);
        Click(carrier);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.False(sheet.IsVisible || dock.IsVisible || summary.IsVisible || window.RequiresManagedOverlay);
        Assert.True(render.IsVisible);
        Assert.False(vm.HasAnyDarkroomFloatingWindow);
        Assert.False(Get<Border>("EaselPaper").IsVisible);
        window.Close();
    }
}
