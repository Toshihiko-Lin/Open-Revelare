using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;
using static OpenRevelare.Gui.Controls.DarkroomEnlargerRigMath;

namespace OpenRevelare.Tests;

[Collection("Workbench controls")]
public sealed class V4Wave3DarkroomBenchTests
{
    [Fact]
    public void Paper_sizes_fit_both_frame_orientations_and_recover_lift()
    {
        foreach (double frame in new[] { 1.5, 2d / 3 })
        foreach (bool portrait in new[] { false, true })
        foreach (var aspect in Enum.GetValues<DarkroomPaperAspect>())
        foreach (double m in new[] { 1d, 2.25, 3 })
        {
            var rect = DarkroomOpticalCropMath.ToCropRect(m, -2, 2, frame, aspect, portrait);
            if (aspect == DarkroomPaperAspect.Original && m == 1) { Assert.Null(rect); continue; }
            var r = rect!.Value;
            double ratio = new[] { frame, 1.5, 4d / 3, 1.25, 1.4, 1 }[(int)aspect];
            if (portrait && aspect != DarkroomPaperAspect.Original) ratio = 1 / ratio;
            Assert.Equal(ratio, r.W * frame / r.H, 9);
            Assert.Equal(0, r.X);
            Assert.Equal(1, r.Y + r.H, 9);
            Assert.Equal(m, DarkroomOpticalCropMath.FromCropRect(rect, frame, aspect, portrait).Magnification, 9);
            if (aspect != DarkroomPaperAspect.Original && Math.Min(r.W, r.H) < .999)
                Assert.Equal((aspect, portrait && aspect != DarkroomPaperAspect.Ratio1x1), DarkroomOpticalCropMath.DetectAspect(rect, frame));
        }
        Assert.Equal(default, DarkroomOpticalCropMath.DetectAspect((0, 0, 1, 1), 1.5));
        Assert.Equal(DarkroomPaperAspect.Ratio5x4, DarkroomOpticalCropMath.DetectAspect((0, 0, .84, 1), 1.5).Aspect);
    }

    [Fact]
    public void Easel_hit_zones_and_clockwise_shortest_arc_are_stable()
    {
        var box = new Rect(0, 0, 600, 400);
        EaselHitZone Zone(double x, double y) => DarkroomOpticalCropMath.HitTestEasel(new(x, y), box, 60);
        Assert.Equal(EaselHitZone.InnerPan, Zone(300, 200));
        Assert.Equal(EaselHitZone.EdgeRotate, Zone(22, 22));
        Assert.Equal(EaselHitZone.EdgeRotate, Zone(300, 12));
        Assert.Equal(EaselHitZone.EdgeRotate, Zone(-55, 200));
        Assert.Equal(EaselHitZone.None, Zone(300, 461));
        Point At(double a) => new(Math.Cos(a * Math.PI / 180), Math.Sin(a * Math.PI / 180));
        double Drag(double a, double b, bool snap = false) => DarkroomOpticalCropMath.ComputeEdgeRotation(0, default, At(a), At(b), snap);
        Assert.Equal(2, Drag(179, -179), 8);
        Assert.Equal(-2, Drag(-179, 179), 8);
        Assert.Equal(3, Drag(0, 2.7, true));
        Assert.Equal(0, Drag(0, -.2));
        Assert.Equal(15, Drag(0, 80));
        Assert.Equal(-15, Drag(0, -80));
    }

    [AvaloniaFact]
    public async Task Paper_orientation_lift_and_straightening_have_independent_history()
    {
        using var vm = await Open();
        vm.ResetDarkroomOpticalCrop();
        vm.DarkroomPaperAspect = DarkroomPaperAspect.Ratio5x4;
        var landscape = vm.OpticalRect;
        Assert.True(vm.HasDarkroomOpticalCrop);
        Assert.Equal(1, vm.DarkroomOpticalMagnification);
        vm.ToggleDarkroomPaperOrientation();
        Assert.True(vm.DarkroomPaperPortrait);
        vm.Undo();
        Assert.Equal(landscape, vm.OpticalRect);
        vm.Undo();
        Assert.Null(vm.OpticalRect);
        vm.Redo();
        Assert.Equal(DarkroomPaperAspect.Ratio5x4, vm.DarkroomPaperAspect);
        vm.SetDarkroomOpticalCropLive(2, .2, -.1);
        vm.CommitDarkroomOpticalCropEdit();
        var r = vm.OpticalRect!.Value;
        Assert.Equal(1.25, r.W * vm.OrientedFrameAspect / r.H, 8);
        vm.DarkroomPaperAspect = DarkroomPaperAspect.Ratio7x5;
        var next = vm.OpticalRect!.Value;
        Assert.Equal(r.X + r.W / 2, next.X + next.W / 2, 8);
        Assert.Equal(2, vm.DarkroomOpticalMagnification, 8);
        vm.RotateCw();
        Assert.True(vm.DarkroomPaperPortrait);
        Assert.Equal(1, vm.RenderParamsForTest().QuarterTurns);
        vm.RotateCcw();
        Assert.False(vm.DarkroomPaperPortrait);
        vm.BeginDarkroomRotationEdit();
        for (int i = 1; i <= 25; i++) vm.SetDarkroomRotationLive(i / 10d);
        vm.CommitDarkroomRotationEdit();
        vm.SetDarkroomRotationLive(28);
        Assert.Equal(15, vm.Rotation);
        vm.CancelDarkroomRotationEdit();
        Assert.Equal(2.5, vm.Rotation);
        vm.Undo();
        Assert.Equal(0, vm.Rotation);
        vm.Redo();
        Assert.Equal(2.5, vm.Rotation);
        vm.ResetDarkroomRotation();
        Assert.Equal(0, vm.Rotation);
        vm.Undo();
        Assert.Equal(2.5, vm.Rotation);
    }

    [AvaloniaFact]
    public async Task Imported_crop_keeps_exact_shape_and_portrait_defaults_follow_the_frame()
    {
        using var vm = await Open();
        vm.SetCrop((.1, .1, .37, .72));
        var old = vm.OpticalRect!.Value;
        vm.SetDarkroomOpticalCropLive(2.4, -.4, .3);
        vm.CommitDarkroomOpticalCropEdit();
        var lifted = vm.OpticalRect!.Value;
        Assert.Equal(old.W / old.H, lifted.W / lifted.H, 9);
        vm.ResetDarkroomOpticalCrop();
        vm.RotateCcw();
        vm.DarkroomPaperAspect = DarkroomPaperAspect.Ratio4x3;
        Assert.True(vm.DarkroomPaperPortrait);
        vm.ResetDarkroomOpticalCrop();
        Assert.Equal(DarkroomPaperAspect.Original, vm.DarkroomPaperAspect);
        Assert.Null(vm.OpticalRect);
        vm.Undo();
        Assert.Equal(DarkroomPaperAspect.Ratio4x3, vm.DarkroomPaperAspect);
    }

    [AvaloniaFact]
    public async Task Outer_blade_rotates_full_frame_and_zoom_locks_angle()
    {
        using var vm = await Open();
        vm.ResetDarkroomOpticalCrop();
        vm.DarkroomBorderPercent = 6;
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            await PhaseBRoll.Settle(vm);
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var blades = window.EaselBladesOverlay;
            var start = blades.TranslatePoint(new Point(blades.Bounds.Width / 2, 8), window)!.Value;
            var end = start + new Vector(22, 0);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.True(window.PrintComposition.IsVisible);
            Assert.True(vm.Rotation > 0);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(0, vm.Rotation);
            Assert.False(window.PrintComposition.IsVisible);
            window.QuickCropBtn.IsChecked = true;
            window.QuickCropBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.True(window.DarkroomCropInteractiveHint.IsEffectivelyVisible);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Assert.True(vm.Rotation > 0);
            Assert.False(window.PrintComposition.IsVisible);
            vm.Undo();
            Assert.Equal(0, vm.Rotation);
            Assert.True(window.CropDoneBtn.IsEffectivelyVisible);
            window.CropDoneBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Zoom100Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            start += new Vector(0, 65);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + new Vector(35, 0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(start + new Vector(35, 0), MouseButton.Left);
            Assert.Equal(0, vm.Rotation);
            Assert.Null(vm.OpticalRect);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [Fact]
    public void Optical_state_round_trips_and_clamps_without_rewriting_legacy_aspects()
    {
        Assert.Null(DarkroomOpticalCropMath.ToCropRect(1.001, 1, 1));
        Assert.Null(DarkroomOpticalCropMath.ToCropRect(double.NaN, 0, 0));
        Assert.Equal((1d, 0d, 0d), DarkroomOpticalCropMath.FromCropRect(null));
        foreach (double m in new[] { 1.01, 2.25, 3, 5 })
        foreach (double x in new[] { -2, -.3, 0, .5, 2 })
        {
            var r = DarkroomOpticalCropMath.ToCropRect(m, x, -x)!.Value;
            Assert.Equal(r.W, r.H);
            Assert.InRange(r.X + r.W, 0, 1);
            Assert.InRange(r.Y + r.H, 0, 1);
            var state = DarkroomOpticalCropMath.FromCropRect(r);
            Assert.Equal(Math.Min(m, 3), state.Magnification, 9);
            Assert.Equal(Math.Clamp(x, -1, 1), state.OffsetX, 9);
            Assert.Equal(-state.OffsetX, state.OffsetY, 9);
        }
        Assert.Equal((2d, -1d, 1d), DarkroomOpticalCropMath.FromCropRect((0, .25, .5, .75)));
    }

    [Fact]
    public void Paper_base_is_encoded_in_destination_space_and_rows_are_unchanged()
    {
        var paper = new DarkroomModeSettings();
        Assert.Equal(3, paper.PaperBorderPercent);
        paper.PaperBorderPercent = 4;
        Assert.Throws<ArgumentOutOfRangeException>(paper.Validate);
        paper.PaperBorderPercent = 6;
        Assert.Equal(6, paper.Clone().PaperBorderPercent);
        var pixels = new ImageBuffer(53, 41);
        for (int i = 0; i < pixels.Data.Length; i++) pixels.Data[i] = i / 7000f;
        foreach (var space in new[] { ColorSpaces.Srgb, ColorSpaces.DisplayP3 })
        {
            Assert.Same(pixels, DarkroomPreviewHelpers.ApplyPaperBorder(pixels, paper, false, space, 0));
            var result = DarkroomPreviewHelpers.ApplyPaperBorder(pixels, paper, false, space, 6);
            Assert.Equal((57, 45), (result.Width, result.Height));
            var rgb = DarkroomPreviewHelpers.PaperBaseDisplayRgb(paper, false, space);
            for (int y = 0; y < result.Height; y++)
            for (int x = 0; x < result.Width; x++)
            for (int c = 0; c < 3; c++)
            {
                float expected = x < 2 || x >= 55 || y < 2 || y >= 43 ? rgb[c] : pixels.Data[((y - 2) * 53 + x - 2) * 3 + c];
                Assert.Equal(expected, result.Data[(y * 57 + x) * 3 + c]);
            }
        }
    }

    private static async Task<MainViewModel> Open()
    {
        var vm = await PhaseBRoll.Open();
        vm.EnterDevelop();
        vm.RenderWorkflow = RenderWorkflowMode.Darkroom;
        await PhaseBRoll.Settle(vm);
        return vm;
    }

    [AvaloniaFact]
    public async Task Borderless_print_keeps_blades_inside_the_managed_preview()
    {
        using var vm = await Open();
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        try
        {
            window.Show();
            Assert.Equal(3, vm.DarkroomBorderPercent);
            Assert.Contains("3%", window.DarkroomPaperEaselSummary.Text);
            foreach (var border in new[] { 0, 3, 6, 10, 0 })
            foreach (var blades in new[] { true, false })
            {
                vm.DarkroomBorderPercent = border;
                vm.ShowEaselBlades = blades;
                window.UpdateLayout();
                Assert.Equal(border > 0, window.EaselPaper.IsVisible);
                Assert.Equal(blades, window.EaselBladesOverlay.IsVisible);
                Assert.Equal(blades || border > 0, window.RequiresManagedOverlay);
                if (border == 0)
                    Assert.Equal(new Thickness(blades ? EaselBladesOverlay.Blade : 0), window.ViewPort.Margin);
                if (!blades) continue;
                var overlay = window.EaselBladesOverlay;
                var viewport = window.PreviewViewport;
                var bounds = new Rect(overlay.TranslatePoint(default, viewport)!.Value, overlay.Bounds.Size);
                Assert.True(bounds.Width > 0 && bounds.Height > 0 && new Rect(viewport.Bounds.Size).Contains(bounds), bounds.ToString());
            }
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Lift_and_print_pan_are_atomic_and_inspection_locks_crop()
    {
        using var vm = await Open();
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        window.Show();
        try
        {
            var original = vm.RenderParamsForTest().CropRect;
            vm.BeginDarkroomOpticalCropEdit();
            for (int i = 1; i <= 25; i++) vm.SetDarkroomOpticalCropLive(1 + i * .05, 0, 0);
            vm.CommitDarkroomOpticalCropEdit();
            var lifted = vm.RenderParamsForTest().CropRect;
            Assert.Equal(2.25, vm.DarkroomOpticalMagnification, 8);
            Assert.Equal(2.25, window.DarkroomEnlargerRig.CropMagnification, 8);
            vm.SetDarkroomOpticalCropLive(3, 1, 1);
            vm.CancelDarkroomOpticalCropEdit();
            Assert.Equal(lifted, vm.RenderParamsForTest().CropRect);
            window.UpdateLayout();
            var port = window.ViewPort;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Point center = port.TranslatePoint(new Rect(port.Bounds.Size).Center, window)!.Value;
            void Drag(Point start)
            {
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                for (int i = 1; i <= 10; i++)
                    window.MouseMove(start + new Vector(i * 3, i), RawInputModifiers.LeftMouseButton);
                window.MouseUp(start + new Vector(30, 10), MouseButton.Left);
            }
            Drag(center);
            var panned = vm.RenderParamsForTest().CropRect;
            Assert.NotEqual(lifted, panned);
            window.Zoom100Btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.Zoom100Btn.IsChecked, "window.Zoom100Btn.IsChecked");
            var before = window.ZoomGrid.RenderTransform!.Value;
            Drag(center + new Vector(65, 0));
            Assert.NotEqual(before, window.ZoomGrid.RenderTransform.Value);
            Assert.Equal(panned, vm.RenderParamsForTest().CropRect);
            vm.Undo();
            Assert.Equal(lifted, vm.RenderParamsForTest().CropRect);
            vm.Undo();
            Assert.Equal(original, vm.RenderParamsForTest().CropRect);
        }
        finally { window.DataContext = null; window.Close(); }
    }

    [AvaloniaFact]
    public async Task Physical_controls_and_stage_follow_each_other_and_mat_is_neutral()
    {
        using var vm = await Open();
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        string? previous = Environment.GetEnvironmentVariable("OPENREVELARE_REDUCED_MOTION");
        Environment.SetEnvironmentVariable("OPENREVELARE_REDUCED_MOTION", "1");
        try
        {
            window.Show();
            window.UpdateLayout();
            var rig = window.DarkroomEnlargerRig;
            Assert.NotNull(rig.NegativePreview);
            void Click(double x, double y)
            {
                window.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var stage = Fit(rig.Bounds.Width, rig.Bounds.Height);
                var at = rig.TranslatePoint(new Point(stage.X + (x + 18) * stage.Scale, stage.Y + (y + 40) * stage.Scale), window)!.Value;
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
            }
            Click(50, -20);
            Assert.True(vm.IsAdditiveHeadMode, "vm.IsAdditiveHeadMode");
            Assert.Equal(EnlargerHeadMode.AdditiveRgbLed, rig.HeadMode);
            vm.EnlargerHeadMode = DarkroomHeadMode.SubtractiveYmc;
            Assert.Equal(EnlargerHeadMode.DichroicYmc, rig.HeadMode);
            var loupe = RigCamera3D.Project(LoupeBase + 8 * System.Numerics.Vector3.UnitY);
            Click(loupe.X, loupe.Y);
            Assert.True(window.IsLoupeActive && rig.IsLoupePicked, "window.IsLoupeActive && rig.IsLoupePicked");
            window.IsLoupeActive = false;
            Assert.False(rig.IsLoupePicked);
            var k = Linkage(1);
            var lens = RigCamera3D.Project(new(0, k.LensY - 40, 38));
            Click(lens.X, lens.Y);
            Assert.Equal(1, vm.EnlargerExposureStops, 6);
            Assert.Equal(vm.EnlargerExposureStops, rig.ExposureStops);
            var lift = Badge(EnlargerHotZone.LiftCarriage, k, false);
            var fit = Fit(rig.Bounds.Width, rig.Bounds.Height);
            var start = rig.TranslatePoint(new Point(fit.X + (lift.X + 50) * fit.Scale, fit.Y + (lift.Y + 51) * fit.Scale), window)!.Value;
            var end = start - new Vector(0, 32 * fit.Scale);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Assert.InRange(vm.DarkroomOpticalMagnification, 1.94, 2.06);
            var badge = Badge(EnlargerHotZone.RubySafeFilter, Linkage(vm.DarkroomOpticalMagnification), false);
            Click(badge.X + 25, badge.Y + 11);
            Assert.Equal(PreviewObservationMode.Negative, vm.ObservationMode);
            Assert.True(rig.IsNegativeView && window.PrintComposition.IsVisible, "rig.IsNegativeView && window.PrintComposition.IsVisible");
            Assert.False(window.EaselBladesOverlay.IsVisible);
            Assert.Equal(0, window.DarkroomShutterOverlay.Opacity);
            vm.ShowPositiveView();
            Assert.False(rig.IsNegativeView);
            Assert.True(window.EaselBladesOverlay.IsVisible, "window.EaselBladesOverlay.IsVisible");
            window.UpdateLayout();
            var port = window.PreviewViewport;
            Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(port.Background);
            Assert.True(port.IsEffectivelyVisible);
            var origin = port.TranslatePoint(default, window)!.Value;
            using var image = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
            image.Render(window);
            using var stream = new MemoryStream();
            image.Save(stream);
            using var bitmap = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            foreach (int y in new[] { 6, (int)port.Bounds.Height / 2, (int)port.Bounds.Height - 7 })
            {
                var pixel = bitmap.GetPixel((int)origin.X + 6, (int)origin.Y + y);
                Assert.Equal(255, pixel.Alpha);
                Assert.Equal(pixel.Red, pixel.Green);
                Assert.Equal(pixel.Red, pixel.Blue);
            }
        }
        finally
        {
            window.DataContext = null; window.Close();
            Environment.SetEnvironmentVariable("OPENREVELARE_REDUCED_MOTION", previous);
        }
    }

    [AvaloniaFact]
    public async Task Bench_width_survives_layout_transfers_and_all_stage_children_keep_one_owner()
    {
        using var vm = await Open();
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 900 };
        double width = Settings.Current.DarkroomBenchWidth;
        try
        {
            window.Show();
            Settings.Current.DarkroomBenchWidth = 600;
            Assert.Equal(520, Settings.Current.DarkroomBenchWidth);
            Settings.Current.DarkroomBenchWidth = 300;
            Assert.Equal(320, Settings.Current.DarkroomBenchWidth);
            Settings.Current.DarkroomBenchWidth = 405;
            void Check(bool bench)
            {
                window.UpdateLayout();
                Assert.Equal(bench, window.DarkroomWorkspace.IsVisible);
                if (bench) Assert.Equal(405, window.DarkroomBench.Bounds.Width);
                foreach (var control in new Control[] { window.PreviewViewport, window.PreviewToolbar, window.ProofingDock })
                {
                    Assert.Single(window.GetVisualDescendants(), v => v == control);
                    Assert.Equal(bench, control.Parent == window.DarkroomStageHost);
                }
            }
            for (int pass = 0; pass < 3; pass++)
            {
                vm.RenderWorkflow = RenderWorkflowMode.Modern; Check(false);
                vm.RenderWorkflow = RenderWorkflowMode.CinemaDi; Check(false);
                vm.RenderWorkflow = RenderWorkflowMode.Darkroom; Check(true);
                vm.EnterFilmCalibration(); Check(false);
                vm.ExitFilmCalibration(); Check(true);
                void Toggle(ToggleButton button, bool bench)
                {
                    button.IsChecked = true;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(bench);
                }
                Toggle(window.QuickCropBtn, true);
                window.CropDoneBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(true);
                Toggle(window.DustToolBtn, true);
                window.DustApplyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(true);
            }
        }
        finally { Settings.Current.DarkroomBenchWidth = width; window.DataContext = null; window.Close(); }
    }
}
