using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;
using Xunit.Abstractions;
using Studio = OpenRevelare.Tests.R27FloatingDustTests.Studio;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class WorkbenchSuspensionTests(ITestOutputHelper output)
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static Delegate[] Listeners(MainViewModel vm) =>
        ((Delegate)typeof(ObservableObject).GetField("PropertyChanged", Private)!.GetValue(vm)!).GetInvocationList();

    private static void Click(Button button)
    {
        if (button is ToggleButton toggle) toggle.IsChecked = !toggle.IsChecked;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    // Avalonia 11.2 multiplexes compiled and reflection bindings through one weak-event
    // handler. Count its individual subscriptions as well as the direct handlers.
    private static (int Direct, int Bindings) Subscribers(MainViewModel vm)
    {
        var listeners = Listeners(vm);
        var handler = listeners.Single(d => d.Method.Module.Assembly == typeof(AvaloniaObject).Assembly);
        var closure = handler.Target!;
        var forward = closure.GetType().GetFields(Private | BindingFlags.Public)
            .Select(f => f.GetValue(closure)).OfType<EventHandler<System.ComponentModel.PropertyChangedEventArgs>>().Single();
        var subscription = forward.Target!;
        var list = subscription.GetType().GetField("_list", Private)!.GetValue(subscription)!;
        var bindings = (IDictionary)list.GetType().GetField("_dic", Private)!.GetValue(list)!;
        return (listeners.Length, bindings.Count);
    }

    [AvaloniaFact]
    public void Inactive_roots_release_their_binding_subscriptions()
    {
        using var studio = new Studio();
        var (w, vm) = (studio.Window, studio.Vm);
        Control[] inactive = [w.DarkroomBench, w.GradingConsole, w.SerialGraph, w.DiTimelineContainer,
            w.DustPaletteContent, w.CropPaletteContent, w.ContactSheetLayer, w.FilmCalibrationPanel, w.ProofingDock];
        Assert.All(inactive, root => Assert.Null(root.DataContext));
        Assert.Null(w.Library.DataContext);
        Assert.Same(vm, w.WorkflowInspectorBody.DataContext);
        var standard = Subscribers(vm);

        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        studio.Layout();
        Assert.Same(vm, w.DarkroomBench.DataContext);
        Assert.Null(w.WorkflowInspectorBody.DataContext);
        var darkroom = Subscribers(vm);

        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        studio.Layout();
        Assert.Null(w.DarkroomBench.DataContext);
        Assert.Same(vm, w.GradingConsole.DataContext);
        Assert.Same(vm, w.SerialGraph.DataContext);
        Assert.Same(vm, w.DiTimelineContainer.DataContext);
        var cinema = Subscribers(vm);

        vm.ShowLibrary = true;
        studio.Layout();
        Assert.Same(vm.Library, w.Library.DataContext);
        Assert.Null(w.WorkflowInspectorBody.DataContext);
        Assert.All(inactive, root => Assert.Null(root.DataContext));
        var library = Subscribers(vm);

        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        vm.EnterDevelop();
        studio.Layout();
        foreach (var root in inactive) root.ClearValue(StyledElement.DataContextProperty);
        Assert.All(inactive, root => Assert.Same(vm, root.DataContext));
        var all = Subscribers(vm);
        output.WriteLine($"(direct, bindings) Standard {standard}, Darkroom {darkroom}, Cinema {cinema}, Library {library}, all {all}");
        foreach (var mode in new[] { standard, darkroom, cinema, library })
            Assert.True(mode.Bindings < all.Bindings * .65, $"{mode} vs {all}");
    }

    [AvaloniaFact]
    public async Task Twenty_full_cycles_leave_no_additional_listeners_or_edits()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var (w, vm) = (studio.Window, studio.Vm);
        var frame = vm.CurrentFrame;
        Assert.NotNull(frame);
        vm.ExposureEv = .75;
        vm.Contrast = -.35;
        vm.Vibrance = .45;
        vm.Notes.FilmStock = "Portra";
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        var originalPaper = vm.DarkroomPaperStock;
        vm.DarkroomPaperIndex = 1;
        Assert.NotEqual(originalPaper, vm.DarkroomPaperStock);
        vm.DarkroomPaperGrade = 3.5;
        vm.EnlargerExposureStops = .75;
        vm.DarkroomBorderPercent = 6;
        var paper = (vm.DarkroomPaperStock, vm.DarkroomPaperGrade, vm.EnlargerExposureStops, vm.DarkroomBorderPercent);
        Assert.Equal((3.5, .75, 6), (paper.DarkroomPaperGrade, paper.EnlargerExposureStops, paper.DarkroomBorderPercent));
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintLutIndex = 1;
        vm.SetPrinterLightsAtomic(2, -3, 1.5);
        vm.PrintExposureEv = -.65;
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        await PhaseBRoll.Settle(vm);
        studio.Layout();
        var session = (ProjectSession)typeof(MainViewModel).GetField("_projectSession", Private)!.GetValue(vm)!;
        int Version() => (int)typeof(MainViewModel).GetField("_editVersion", Private)!.GetValue(vm)!;
        Assert.True(await vm.FlushRollAsync());
        Assert.False(session.IsProjectDirty);
        var expected = (Version: Version(), session.Revision, vm.CanUndo);
        vm.EnterFilmCalibration();
        Click(w.DustToolBtn);
        Click(w.DustPaletteCloseBtn);
        Click(w.CalibrationCropBtn);
        Click(w.CropPaletteCloseBtn);
        vm.ShowLibrary = true;
        vm.EnterDevelop();
        studio.Layout();
        Assert.False(session.IsProjectDirty);
        Assert.Equal(expected, (Version(), session.Revision, vm.CanUndo));
        var baseline = Subscribers(vm);
        output.WriteLine($"Initial {baseline}");
        for (int i = 0; i < 20; ++i)
        {
            vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
            studio.Layout();
            Assert.Equal(paper, (vm.DarkroomPaperStock, vm.DarkroomPaperGrade, vm.EnlargerExposureStops, vm.DarkroomBorderPercent));
            vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
            studio.Layout();
            Assert.Equal((1, 2d, -3d, 1.5, -.65), (vm.PrintLutIndex, vm.PrinterLightR, vm.PrinterLightG, vm.PrinterLightB, vm.PrintExposureEv));
            vm.EnterFilmCalibration();
            studio.Layout();
            Assert.Same(vm, w.FilmCalibrationPanel.DataContext);
            Assert.Same(vm, w.LensCorrectionExpander.DataContext);
            Assert.Same(vm, w.ManualDensityEndpoints.DataContext);
            Click(w.DustToolBtn);
            studio.Layout();
            Assert.Same(vm, w.DustPaletteContent.DataContext);
            Click(w.DustPaletteCloseBtn);
            Click(w.CalibrationCropBtn);
            studio.Layout();
            Assert.Same(vm, w.CropPaletteContent.DataContext);
            Click(w.CropPaletteCloseBtn);
            vm.ShowLibrary = true;
            studio.Layout();
            Assert.Same(vm.Library, w.Library.DataContext);
            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            vm.EnterDevelop();
            studio.Layout();
            Assert.Equal((.75, -.35, .45), (vm.ExposureEv, vm.Contrast, vm.Vibrance));
            Assert.Equal("Portra", vm.Notes.FilmStock);
            Assert.Same(frame, vm.CurrentFrame);
            // RenderWorkflow is a structural edit. Only the three deliberate changes count.
            expected = (expected.Version + 3, expected.Revision + 3, expected.CanUndo);
            Assert.Equal(expected, (Version(), session.Revision, vm.CanUndo));
            var current = Subscribers(vm);
            output.WriteLine($"Cycle {i + 1} {current}");
            Assert.Equal(baseline, current);
        }
    }

    [AvaloniaFact]
    public async Task Shared_controls_and_detached_palettes_follow_their_active_host()
    {
        using var studio = new Studio(await PhaseBRoll.Open());
        var (w, vm) = (studio.Window, studio.Vm);
        studio.Open();
        Click(w.DustPaletteCollapseBtn);
        Assert.Null(w.DustPaletteBody.DataContext);
        var dust = studio.Detach();
        Assert.Same(vm, w.DustPaletteContent.DataContext);
        var previous = vm.DustBrushSize;
        try
        {
            vm.DustBrushSize = .013;
            Assert.Equal(.013, w.DustRadiusSlider.Value);
        }
        finally { vm.DustBrushSize = previous; }
        Click(w.DockDustBtn);
        Assert.Null(dust.Content);
        Click(w.DustPaletteCollapseBtn);
        Assert.Same(vm, w.DustRadiusSlider.DataContext);
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        Assert.Same(w.DustPaletteContent, w.CinemaToolHost.Child);
        Assert.Same(vm, w.DustPaletteContent.DataContext);
        Click(w.DustCancelBtn);
        Assert.Null(w.DustPaletteContent.DataContext);
        Click(w.QuickCropBtn);
        Assert.Same(w.CropPaletteContent, w.CinemaToolHost.Child);
        Click(w.CinemaToolDetachBtn);
        studio.Layout();
        var crop = Assert.Single(w.OwnedWindows);
        Assert.Same(w.CropPaletteContent, crop.Content);
        Assert.Same(vm, w.CropPaletteContent.DataContext);
        Click(w.DockCropBtn);
        Assert.Null(crop.Content);
        Assert.Same(vm, w.CropPaletteContent.DataContext);
        vm.RenderWorkflow = RenderWorkflowMode.Modern;
        Assert.Same(w.CropPaletteContent, w.CropFloatingPalette.Child);
        Click(w.DetachCropBtn);
        Assert.Same(w.CropPaletteContent, Assert.Single(w.OwnedWindows).Content);
        Assert.Same(vm, w.CropPaletteContent.DataContext);
        Click(w.DockCropBtn);
        Assert.Same(vm, w.CropPaletteContent.DataContext);
        Click(w.CropPaletteCloseBtn);
        Assert.Null(w.CropPaletteContent.DataContext);
        foreach (var mode in new[] { RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Darkroom, RenderWorkflowMode.Modern })
        {
            vm.RenderWorkflow = mode;
            studio.Layout();
            Assert.Same(vm, w.PreviewViewport.DataContext);
            Assert.Same(vm, w.WorkflowCurves.DataContext);
            Assert.Same(vm, w.Curves.DataContext);
            Assert.Same(vm, w.ScopeHeader.DataContext);
            Assert.Same(vm, w.ScopeBezel.DataContext);
            Assert.Same(vm.IsCinemaDiWorkflow ? w.DiCurvesHost : w.StandardCurvesHost, w.WorkflowCurves.Parent);
            Assert.Same(vm.IsDarkroomWorkflow ? w.DarkroomStageHost : w.PreviewWorkspace, w.PreviewViewport.Parent);
        }
    }

    [AvaloniaFact]
    public void Reattaching_the_window_model_does_not_duplicate_window_or_station_listeners()
    {
        using var studio = new Studio();
        var (w, vm) = (studio.Window, studio.Vm);
        var standard = Subscribers(vm);
        for (int i = 0; i < 3; ++i)
        {
            vm.EnterFilmCalibration();
            Assert.Equal(standard.Direct + 1, Listeners(vm).Length);
            w.DataContext = null;
            Assert.Null(w.FilmCalibrationPanel.DataContext);
            Assert.DoesNotContain(Listeners(vm), d => d.Method.Module.Assembly == typeof(AvaloniaObject).Assembly);
            int updates = w.WorkbenchUpdates;
            vm.EnterDevelop();
            Assert.Equal(updates, w.WorkbenchUpdates);
            w.DataContext = vm;
            studio.Layout();
            Assert.Equal(standard, Subscribers(vm));
        }
    }

    [AvaloniaFact]
    public void Proof_launchers_stay_live_and_leaving_the_bench_stops_animations_immediately()
    {
        using var studio = new Studio(mode: RenderWorkflowMode.Darkroom);
        var (w, vm) = (studio.Window, studio.Vm);
        Assert.Null(w.ProofingDock.DataContext);
        var launcher = (ToggleButton)w.ProofLaunchers.Children[0];
        launcher.IsChecked = true;
        Assert.True(vm.IsTestStripOpen);
        Assert.Same(vm, w.ProofingDock.DataContext);
        Click(w.DetachProof);
        Assert.Same(vm, w.ProofingContent.DataContext);
        Assert.Single(w.OwnedWindows).Close();
        Assert.Same(vm, w.ProofingContent.DataContext);
        vm.IsTestStripOpen = false;
        Assert.Null(w.ProofingDock.DataContext);
        Click(w.DarkroomCarrierButton);
        Assert.Same(vm, w.ContactSheetLayer.DataContext);
        w.CarrierStack.Fan(true);
        w.DarkroomEnlargerRig.TriggerCarrierSlide();
        vm.EnterFilmCalibration();
        Assert.False(w.CarrierStack.Animating || w.DarkroomEnlargerRig.Animating);
        Assert.Null(w.ContactSheetLayer.DataContext);
        Assert.Null(w.DarkroomBench.DataContext);
    }
}
