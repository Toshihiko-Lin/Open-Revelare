using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

public class V4Wave2CinemaDiTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [AvaloniaFact]
    public void Pane_grip_coalesces_moves_per_frame_and_flushes_release_and_capture_loss()
    {
        var grip = new Border { Width = 20, Height = 100, Focusable = true };
        var window = new Window { Width = 400, Height = 300, Content = grip };
        using var pointer = new Avalonia.Input.Pointer(501, PointerType.Mouse, true);
        int updates = 0;
        double size = 100;
        PaneGrip.Attach(grip, Dock.Left, () => size, value => { updates++; size = value ?? 100; });
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        void Press() => grip.RaiseEvent(new PointerPressedEventArgs(grip, pointer, window, new(10, 10), 0, pressed, KeyModifiers.None, 1));
        void Move(int x) => grip.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grip, pointer,
            window, new(x, 10), 0, pressed, KeyModifiers.None));
        window.Show();
        try
        {
            Press();
            Assert.Contains("dragging", grip.Classes);
            for (int x = 11; x <= 110; x++) Move(x);
            Assert.Equal(0, updates);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, updates);
            Assert.Equal(200, size);
            Move(130);
            grip.RaiseEvent(new PointerReleasedEventArgs(grip, pointer, window, new(130, 10), 0,
                new PointerPointProperties(), KeyModifiers.None, MouseButton.Left));
            Assert.Equal(2, updates);
            Assert.Equal(220, size);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, updates);
            Press();
            Move(25);
            pointer.Capture(null);
            Assert.Equal(3, updates);
            Assert.Equal(235, size);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, updates);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Gallery_cancels_hidden_work_and_resumes_only_after_release()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.SetCinemaStockGalleryVisible(false);
        vm.PrintExposureEv = .75;
        await vm.EnsureCinemaLutPreviewsForTestAsync();
        Assert.Empty(vm.CinemaLutPreviews);
        vm.BeginInteractive();
        vm.SetCinemaStockGalleryVisible(true);
        vm.PrintExposureEv = .5;
        await vm.EnsureCinemaLutPreviewsForTestAsync();
        Assert.Empty(vm.CinemaLutPreviews);
        vm.EndInteractive();
        await (Task)typeof(MainViewModel).GetField("_galleryTask", Private)!.GetValue(vm)!;
        Assert.NotEmpty(vm.CinemaLutPreviews);
        var original = vm.CinemaLutPreviews;
        vm.SetCinemaStockGalleryVisible(false);
        vm.PrintExposureEv = .25;
        await vm.EnsureCinemaLutPreviewsForTestAsync();
        Assert.Same(original, vm.CinemaLutPreviews);
        vm.SetCinemaStockGalleryVisible(true);
        await vm.EnsureCinemaLutPreviewsForTestAsync();
        Assert.NotSame(original, vm.CinemaLutPreviews);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public async Task Shared_preparation_matches_each_stock_SDR_rendition(int peak)
    {
        using var vm = await PhaseBRoll.Open();
        var source = (WorkingFrame)typeof(MainViewModel).GetField("_previewWorking", Private)!.GetValue(vm)!;
        using var cmm = new LittleCmsEngine();
        const ColorPipelineVersion version = ColorPipelineVersion.DiV3;
        var grade = vm.RenderParamsForTest();
        grade.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        grade.HdrPeakNits = peak;
        grade.PrintExposureEv = .75;
        grade.PrinterLights = [1, -3, 2];
        grade = EffectiveFrameParameters.Resolve(grade, version);
        var film = Pipeline.PrepareFilm(source, grade, version);
        foreach (string path in PrintLuts.Builtins.Select(stock => stock.Id).Prepend(""))
        {
            grade.PrintLut = path;
            grade.PrintLutOutput = path.Length == 0 ? "" : "Rec709";
            var old = Pipeline.RenderSdrRendition(source, grade, version, cmm);
            var shared = MainViewModel.RenderStock(film, grade, version, cmm);
            Assert.Equal(old.Encoding, shared.Encoding);
            Assert.True(old.Pixels.Data.AsSpan().SequenceEqual(shared.Pixels.Data));
        }
    }

    [AvaloniaFact]
    public async Task Gallery_compares_live_stocks_and_routes_selection_import_and_roll_sync()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintLutIndex = 0;
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        var folder = Directory.CreateTempSubdirectory("cinema-gallery-");
        string path = Path.Combine(folder.FullName, "gallery.cube");
        try
        {
            window.Show();
            vm.SelectedDiNode = 2;
            window.UpdateLayout();
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            var deck = window.FindControl<Grid>("StockDeck")!;
            var cst = Assert.Single(deck.GetVisualDescendants().OfType<ComboBox>());
            Assert.False(cst.IsEffectivelyVisible);
            var cards = window.FindControl<WrapPanel>("StockCards")!;
            var scroll = cards.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(scroll);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Equal(Enumerable.Range(0, vm.PrintLutNames.Count - 1), cards.Children.Cast<Button>().Select(b => (int)b.Tag!));
            int Index(string stock) => vm.PrintLutNames.IndexOf(vm.PrintLutNames.Single(n => n.Contains(stock, StringComparison.Ordinal)));
            byte[] Pixels(int i)
            {
                var bitmap = Assert.IsType<Avalonia.Media.Imaging.WriteableBitmap>(vm.CinemaLutPreviews[i]);
                Assert.Same(bitmap, cards.Children[i].GetVisualDescendants().OfType<Image>().Single().Source);
                using var buffer = bitmap.Lock();
                var bytes = new byte[buffer.RowBytes * buffer.Size.Height];
                System.Runtime.InteropServices.Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
                return bytes;
            }
            int kodak = Index("Kodak 2383 D65"), fuji = Index("Fujifilm 3513DI D65");
            var original = Pixels(kodak);
            Assert.NotEqual(Pixels(0), original);
            Assert.NotEqual(Pixels(fuji), original);
            vm.BeginInteractive();
            vm.PrintExposureEv = .4;
            vm.PrintExposureEv = .9;
            vm.EndInteractive();
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            Assert.NotEqual(original, Pixels(kodak));
            vm.DiBypassNode01 = true;
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            Assert.Equal(original, Pixels(kodak));
            int Depth() => ((System.Collections.ICollection)typeof(MainViewModel).GetField("_undo", Private)!.GetValue(vm)!).Count;
            int before = Depth();
            void Click(Control button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(cards.Children[kodak]);
            Assert.Equal(kodak, vm.PrintLutIndex);
            Assert.Equal(before + 1, Depth());
            Assert.Contains("chosen", cards.Children[kodak].Classes);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(scroll.Offset.Y > 0);
            vm.Undo();
            Assert.Equal(0, vm.PrintLutIndex);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(cards.Children[0].TranslatePoint(default, scroll)!.Value.Y >= 0);
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            var cached = vm.CinemaLutPreviews;
            vm.Saturation = .35;
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            Assert.Same(cached, vm.CinemaLutPreviews);
            File.WriteAllLines(path, new[] { "LUT_3D_SIZE 2" }.Concat(Enumerable.Repeat("0 0 0", 8)));
            vm.PickFileAsync = () => Task.FromResult<string?>(path);
            Click(window.FindControl<Button>("CinemaImportLutBtn")!);
            window.UpdateLayout();
            Assert.Equal(path, vm.RenderParamsForTest().PrintLut);
            Assert.True(cst.IsEffectivelyVisible);
            Assert.Equal(vm.PrintLutNames.Count - 1, cards.Children.Count);
            Click(window.FindControl<Button>("CinemaApplyLutRollBtn")!);
            Assert.Equal(path, vm.Frames[1].Params.PrintLut);
            vm.RenderWorkflow = RenderWorkflowMode.Modern;
            await vm.EnsureCinemaLutPreviewsForTestAsync();
            Assert.Empty(vm.CinemaLutPreviews);
        }
        finally
        {
            window.Close();
            PrintLuts.Forget(path);
            folder.Delete(true);
        }
    }

    [AvaloniaFact]
    public void Shared_hosts_and_splitters_survive_context_and_breakpoint_changes()
    {
        using var vm = new MainViewModel { HasImage = true };
        vm.Frames.Add(new RollFrame("scan.tif"));
        vm.EnterDevelop();
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        Control Get(string name) => window.FindControl<Control>(name)!;
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        void Click(string name)
        {
            Layout();
            var target = Get(name);
            var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Layout();
        }
        var settings = Settings.Current;
        var saved = (settings.DiGraphWidth, settings.DiConsoleHeight, settings.DiConsoleLeftWidth, settings.DiConsoleRightWidth,
            settings.DiTimelineHeight, settings.DiTimelineResized, settings.DiGraphCollapsed, settings.DiTimelineCollapsed);
        try
        {
            settings.DiGraphCollapsed = settings.DiTimelineCollapsed = settings.DiTimelineResized = false;
            settings.DiGraphWidth = 320;
            settings.DiConsoleHeight = 256;
            settings.DiConsoleLeftWidth = 380;
            settings.DiConsoleRightWidth = 368;
            settings.DiTimelineHeight = 108;
            window.Show();
            var viewport = Get("PreviewViewport");
            var curves = Get("WorkflowCurves");
            var scope = Get("ScopeBezel");
            var timeline = Get("DiTimelineContainer");
            void Hosts(bool cinema)
            {
                Layout();
                Assert.Same(viewport, Get("PreviewViewport"));
                Assert.Same(Get(vm.IsDarkroomWorkflow ? "DarkroomStageHost" : "PreviewWorkspace"), viewport.Parent);
                Assert.Same(Get(cinema ? "CinemaWorkspace" : "PreviewWorkspace"), timeline.Parent);
                Assert.Same(Get(cinema ? "CinemaScopes" : "ScopeStack"), scope.Parent);
                Assert.Same(Get(cinema ? "DiCurvesHost" : "StandardCurvesHost"), curves.Parent);
                Assert.Equal(cinema, Get("GradingConsole").IsEffectivelyVisible);
                Assert.Equal(!cinema && !vm.IsDarkroomWorkflow, Get("InspectorWorkspace").IsEffectivelyVisible);
            }
            foreach (var mode in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Darkroom, RenderWorkflowMode.CinemaDi })
            {
                vm.RenderWorkflow = mode;
                Hosts(vm.IsCinemaDiWorkflow);
            }
            vm.SelectedDiNode = 3;
            foreach (var size in new[] { (1280, 800), (1440, 900) })
            {
                (window.Width, window.Height) = size;
                Layout();
                var editor = (CurveEditor)Get("Curves");
                var canvas = editor.FindControl<CurveCanvas>("Canvas")!;
                Assert.InRange(canvas.Bounds.Width / canvas.Bounds.Height, .75, 1.45);
                var preserve = editor.FindControl<CheckBox>("PreserveChk")!;
                Assert.True(preserve.IsEffectivelyVisible);
                foreach (string name in new[] { "BtnW", "BtnR", "BtnG", "BtnB", "BtnReset" })
                {
                    var tab = editor.FindControl<Control>(name)!;
                    Assert.True(tab.TranslatePoint(new Point(0, tab.Bounds.Height), preserve)!.Value.Y <= 0);
                }
                Assert.False(Get("CinemaImportLutBtn").IsEffectivelyVisible);
            }
            vm.SelectedDiNode = 2;
            vm.EnterFilmCalibration(); Hosts(false);
            vm.ExitFilmCalibration(); Hosts(true);
            Click("QuickCropBtn"); Hosts(true);
            Click("CropCancelBtn"); Hosts(true);
            Click("DustToolBtn"); Hosts(true);
            Click("DustApplyBtn"); Hosts(true);
            foreach (var (name, read, vertical) in new (string, Func<double>, bool)[]
            {
                ("DiGraphSplitter", () => settings.DiGraphWidth, true),
                ("DiLeftSplitter", () => settings.DiConsoleLeftWidth, true),
                ("DiRightSplitter", () => settings.DiConsoleRightWidth, true),
                ("DiConsoleSplitter", () => settings.DiConsoleHeight, false),
                ("DiTimelineSplitter", () => settings.DiTimelineHeight, false)
            })
            {
                var grip = Get(name);
                double initial = read();
                var point = grip.TranslatePoint(new Point(grip.Bounds.Width/2, grip.Bounds.Height/2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                var end = point + (vertical ? new Vector(14, 0) : new Vector(0, 14));
                window.MouseMove(end);
                window.MouseUp(end, MouseButton.Left);
                Layout();
                Assert.NotEqual(initial, read());
                Click(name); Click(name);
                Assert.Equal(initial, read());
            }
            var graphGrip = Get("DiGraphSplitter");
            Assert.True(graphGrip.Focus());
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "");
            Assert.Equal(328, settings.DiGraphWidth);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
            Assert.Equal(320, settings.DiGraphWidth);
            vm.PrintContrast = .25;
            vm.SelectedDiNode = 1;
            window.KeyPress(Key.B, RawInputModifiers.None, PhysicalKey.B, "b");
            Assert.True(vm.DiBypassNode01);
            Click("DiPower01");
            Assert.False(vm.DiBypassNode01);
            Click("FoldGraph");
            Assert.True(settings.DiGraphCollapsed);
            Click("FoldGraph");
            Assert.False(settings.DiGraphCollapsed);
            window.Width = 1000; window.Height = 640; Layout();
            Assert.Equal(28, timeline.Bounds.Height);
            Assert.True(viewport.Bounds.Height >= 240);
            Assert.False(Get("DiGraphSplitter").IsVisible);
            Assert.True(Get("SerialGraph").Bounds.Bottom <= Get("PreviewWorkspace").Bounds.Top);
            window.Width = 800; window.Height = 520; Layout();
            Assert.True(viewport.Bounds.Height >= 240);
            Assert.True(Get("SkipAll").IsEffectivelyVisible);
            Assert.True(Get("LightWheel").Bounds.Height > 0);
            window.Width = 900; window.Height = 700; Layout();
            Click("ScopesTab");
            Assert.True(scope.IsEffectivelyVisible);
            Click("DiStage03");
            Assert.True(curves.IsEffectivelyVisible);
            Assert.False(scope.IsEffectivelyVisible);
            vm.Monochrome = true; Layout();
            Assert.False(Get("LightWheel").IsEffectivelyVisible);
            Assert.False(Get("DiLightR").IsEffectivelyVisible);
            Assert.True(Get("PrinterLightDeck").IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            (settings.DiGraphWidth, settings.DiConsoleHeight, settings.DiConsoleLeftWidth, settings.DiConsoleRightWidth,
                settings.DiTimelineHeight, settings.DiTimelineResized, settings.DiGraphCollapsed, settings.DiTimelineCollapsed) = saved;
            Settings.Save();
        }
    }

    [Fact]
    public void Output_bypass_resets_all_curves_without_sharing_lists()
    {
        var source = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi };
        var finish = source.CinemaDiSettings.Finish;
        finish.CurvePreserveHue = false;
        finish.CurveHasEndpoints = true;
        finish.CurvePointsM = [(0, .1), (1, 1)];
        finish.CurvePointsR = [(0, 0), (1, .8)];
        finish.CurvePointsG = [(0, 0), (1, .9)];
        finish.CurvePointsB = [(0, .2), (1, 1)];
        var stages = CinemaDiBypassState.From(source);
        Assert.True(stages.IsStageBypassEligible(DiNodeId.OutputTrim, PreviewObservationMode.Normal));
        Assert.False(stages.IsAnyBypassEligible(PreviewObservationMode.Negative));
        var preview = stages.ApplyPreviewBypass(source).CinemaDiSettings.Finish;
        Assert.True(preview.IsNeutral && preview.CurvePreserveHue && !preview.CurveHasEndpoints);
        Assert.False(finish.IsNeutral || finish.CurvePreserveHue);
    }

    [AvaloniaFact]
    public async Task Repeated_bypass_renders_distinct_pixels_then_restores_the_original_cached_grade()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintExposureEv = .8;
        async Task<float[]> Pixels()
        {
            await PhaseBRoll.Settle(vm);
            var rendered = typeof(MainViewModel).GetField("_previewRenderedFrame", Private)!.GetValue(vm);
            return ((RenderedFrame)rendered!).Pixels.Data.ToArray();
        }
        var graded = await Pixels();
        vm.DiBypassNode01 = true;
        var raw = await Pixels();
        Assert.NotEqual(graded, raw);
        vm.DiBypassNode01 = false;
        Assert.Equal(graded, await Pixels());
        vm.DiBypassAll = true;
        Assert.Equal(raw, await Pixels());
    }

    [Fact]
    public void Wheel_preserves_luma_and_direction_including_rails_and_fine_drag()
    {
        var random = new Random(709);
        for (int i = 0; i < 5000; i++)
        {
            double Sample() => 2 * random.NextDouble() - 1;
            double r = 24 * Sample(), g = 24 * Sample(), b = 24 * Sample(), x = 3 * Sample(), y = 3 * Sample();
            var p = PrinterLightWheelMath.Drag(r, g, b, x, y, false);
            var v = PrinterLightWheelMath.Drag(0, 0, 0, x, y, false);
            var fine = PrinterLightWheelMath.Drag(0, 0, 0, x, y, true);
            Assert.Equal(v, (fine.R * 4, fine.G * 4, fine.B * 4));
            Assert.All(new[] { p.R, p.G, p.B }, channel => Assert.InRange(channel, -24, 24));
            double dr = p.R - r, dg = p.G - g, db = p.B - b;
            Assert.True(Math.Abs(.2126 * dr + .7152 * dg + .0722 * db) < 1e-9);
            Assert.Equal(dr * v.G, dg * v.R, 9);
            Assert.Equal(db * v.G, dg * v.B, 9);
            Assert.True(dr * v.R + dg * v.G + db * v.B >= 0);
        }
        Assert.Equal((24d, 0d, 0d), PrinterLightWheelMath.Drag(24, 0, 0, 1, 0, false));
        Assert.Equal(24, PrinterLightWheelMath.Drag(23, 0, 0, 2, 0, false).R);
        Assert.Equal(-24, PrinterLightWheelMath.Drag(-23, 0, 0, -1, 0, false).R);
        Assert.Equal(14.1732, PrinterLightWheelMath.Drag(0, 0, 0, 2, 0, false).R, 6);
    }

    [AvaloniaFact]
    public async Task Twenty_pointer_moves_commit_one_rgb_transaction()
    {
        using var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        try
        {
            window.Show();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var wheel = window.FindControl<PrinterLightWheel>("LightWheel")!;
            var start = wheel.TranslatePoint(new Point(wheel.Bounds.Width / 2, wheel.Bounds.Height / 2), window)!.Value;
            double[] before = vm.RenderParamsForTest().PrinterLights;
            int Depth() => ((System.Collections.ICollection)typeof(MainViewModel).GetField("_undo", Private)!.GetValue(vm)!).Count;
            int depth = Depth();
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            for (int i = 1; i <= 20; i++) window.MouseMove(start + new Vector(i, -i));
            window.MouseUp(start + new Vector(20, -20), MouseButton.Left);
            Assert.NotEqual(before, vm.RenderParamsForTest().PrinterLights);
            Assert.Equal(depth + 1, Depth());
            vm.Undo();
            Assert.Equal(before, vm.RenderParamsForTest().PrinterLights);
            Assert.Equal(depth, Depth());
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task Log_taps_lights_and_never_allows_downstream_or_source_bypass()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.ResetDiPrintGrade();
        vm.PrintLutIndex = 0;
        Assert.False(vm.CanBypassAll);
        foreach (var id in Enum.GetValues<DiNodeId>()) Assert.False(vm.CanBypassDiNode(id));
        vm.ShowCineonLogView();
        float[] Log() => ((ImageBuffer)typeof(MainViewModel).GetField("_previewLogRaw", Private)!.GetValue(vm)!).Data;
        await vm.ScheduledRenderTask;
        var baseline = Log();
        vm.PrintExposureEv = 1;
        vm.PrintLutIndex = 1;
        vm.Black = .25;
        await vm.ScheduledRenderTask;
        Assert.NotEqual(baseline, Log());
        Assert.True(vm.CanBypassDiNode(DiNodeId.PrinterLights));
        Assert.False(vm.CanBypassDiNode(DiNodeId.PrintFilm));
        Assert.False(vm.CanBypassDiNode(DiNodeId.OutputTrim));
        vm.DiBypassNode01 = true;
        await vm.ScheduledRenderTask;
        Assert.Equal(baseline, Log());
        vm.DiBypassNode01 = false;
        vm.DiBypassAll = true;
        await vm.ScheduledRenderTask;
        Assert.Equal(baseline, Log());
        vm.PrintExposureEv = 0;
        Assert.False(vm.DiBypassAll);
        vm.HideCineonLogView();
        Assert.True(vm.CanBypassDiNode(DiNodeId.PrintFilm));
        Assert.True(vm.CanBypassDiNode(DiNodeId.OutputTrim));
        vm.DiBypassNode02 = true;
        vm.PrintLutIndex = 0;
        Assert.False(vm.DiBypassNode02);
        vm.DiBypassNode03 = true;
        vm.Black = 0;
        Assert.False(vm.DiBypassNode03);
    }

    [Fact]
    public async Task Preview_only_bypass_preserves_storage_export_undo_sync_and_project()
    {
        using var vm = await PhaseBRoll.Open();
        vm.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        vm.PrintExposureEv = .75;
        vm.PrintContrast = .2;
        vm.SetPrinterLightsAtomic(2, -3, 4);
        vm.PrintLutIndex = 1;
        vm.Saturation = .4;
        vm.Black = .25;
        vm.BeginInteractive();
        vm.EndInteractive();
        var original = vm.RenderParamsForTest();
        Assert.True(vm.HasPrintLut);
        static RenderCacheKey Key(FrameParams p) => PreviewParametersKey.Render(p, ColorPipelineVersion.DiV3);
        var expected = Key(original);
        var version = typeof(MainViewModel).GetField("_editVersion", Private)!;
        var prior = version.GetValue(vm);
        foreach (int id in new[] { 1, 2, 3, 4 })
        {
            if (id == 4) vm.DiBypassAll = true;
            else vm.ToggleDiBypass(id);
            var preview = vm.PreviewBypass.ApplyPreviewBypass(original);
            Assert.NotEqual(expected, Key(preview));
            Assert.Equal(id is 1 or 4, preview.PrintExposureEv == 0 && preview.PrintContrast == 0 && preview.PrinterLights.All(x => x == 0));
            Assert.Equal(id is 2 or 4, preview.PrintLut.Length == 0);
            Assert.Equal(id is 3 or 4, preview.ActiveFinish.IsNeutral);
            Assert.Equal(expected, Key(original));
            Assert.Equal(expected, Key((FrameParams)typeof(MainViewModel).GetMethod("CurrentParamsForStorage", Private)!.Invoke(vm, null)!));
            var export = typeof(MainViewModel).GetMethod("ForExport", BindingFlags.Static | BindingFlags.NonPublic)!;
            Assert.Equal(expected, Key((FrameParams)export.Invoke(null, [vm.RenderParamsForTest(), new ExportOptions()])!));
            if (id != 4) vm.ToggleDiBypass(id);
        }
        Assert.Equal(prior, version.GetValue(vm));
        vm.Sync.DiPrintGrade = vm.Sync.DiPrintLut = vm.Sync.SceneTone = true;
        vm.ApplySceneToRoll();
        var target = vm.Frames.Single(frame => frame != vm.CurrentFrame).Params;
        Assert.Equal(original.PrinterLights, target.PrinterLights);
        Assert.Equal(original.PrintLut, target.PrintLut);
        Assert.Equal(original.Saturation, target.Saturation);
        string path = Path.ChangeExtension(vm.CurrentFrame!.Path, "ncproj");
        Assert.True(await vm.SaveProjectAsync(path), vm.StatusText);
        using var other = new MainViewModel();
        await other.OpenProjectAsync(path);
        await PhaseBRoll.Settle(other);
        Assert.Equal(expected, Key(other.RenderParamsForTest()));
        Assert.False(other.DiBypassAll);
        vm.CurrentFrame = vm.Frames.Single(frame => frame != vm.CurrentFrame);
        Assert.False(vm.DiBypassAll);
    }
}
