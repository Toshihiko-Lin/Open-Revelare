using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public sealed record ContactRow(RollFrame[] Frames);

public partial class MainWindow
{
    private Border? _dragTool;
    private Vector _toolOffset;
    private int _toolDepth;
    private bool _contactsOpen;

    private void SetupDarkroom()
    {
        ContactRows.AddHandler(PointerPressedEvent, (_, e) => _contactModifiers = e.KeyModifiers, RoutingStrategies.Tunnel);
        var gridFlyout = (Flyout)DarkroomCarrierButton.Flyout!;
        gridFlyout.Opening += (_, _) =>
        {
            if (Vm is not { } vm) return;
            _contactsOpen = true;
            UpdateManagedOverlay();
            foreach (var frame in vm.Frames) frame.IsInCarrier = frame == vm.CurrentFrame;
            ContactRows.ItemsSource = vm.Frames.Chunk(4).Select(row => new ContactRow(row)).ToArray();
            if (vm.CurrentFrame != null) ContactRows.ScrollIntoView(vm.Frames.IndexOf(vm.CurrentFrame) / 4);
        };
        gridFlyout.Closed += (_, _) =>
        {
            _contactsOpen = false;
            ContactRows.ItemsSource = null;
            UpdateManagedOverlay();
        };
        foreach (var tool in DarkroomFloatingLayer.Children.OfType<Border>())
        {
            tool.AddHandler(PointerPressedEvent, (_, _) => tool.ZIndex = ++_toolDepth, RoutingStrategies.Tunnel);
            tool.SizeChanged += (_, _) => ClampTool(tool, Canvas.GetLeft(tool), Canvas.GetTop(tool));
        }
        DarkroomFloatingLayer.SizeChanged += (_, _) =>
        {
            foreach (var tool in DarkroomFloatingLayer.Children.OfType<Border>())
            {
                tool.MaxWidth = DarkroomFloatingLayer.Bounds.Width;
                ClampTool(tool, Canvas.GetLeft(tool), Canvas.GetTop(tool));
            }
        };
        PreviewViewport.SizeChanged += (_, _) => UpdateEasel();
        ViewPort.SizeChanged += (_, _) => LayoutEasel();
        AddHandler(KeyDownEvent, (_, e) => HandleDarkroomKey(e), RoutingStrategies.Tunnel);
    }

    private bool HandleDarkroomKey(KeyEventArgs e)
    {
        if (e.Handled || Vm is not { HasAnyDarkroomFloatingWindow: true, IsOnboardingActive: false } vm || IsDustComparing) return false;
        if (e.Key == Key.Enter && vm.IsRingAroundOpen) vm.CommitRingAroundSession();
        else if (e.Key == Key.Escape && vm.IsRingAroundOpen) vm.CancelRingAroundSession();
        else if (e.Key == Key.Escape) vm.CloseAllDarkroomFloatingWindows();
        else return false;
        return e.Handled = true;
    }

    private void UpdateManagedOverlay()
    {
        if (OperatingSystem.IsWindows())
            WindowsPreview.SetManagedOverlayActive(_managedCropOverlay || _contactsOpen || EaselPaper.IsVisible ||
                Vm?.IsOnboardingActive == true || Vm?.HasAnyDarkroomFloatingWindow == true);
    }

    private void UpdateGradeButtons(MainViewModel vm)
    {
        foreach (var button in GradeButtons.Children.OfType<Button>())
            button.Classes.Set("primary", ToolValue(button) == vm.DarkroomPaperGrade);
    }

    private void UpdateEasel()
    {
        bool show = Vm is { ShowEaselBorder: true, IsDarkroomWorkflow: true, IsDevelopOpen: true, HasImage: true };
        if (!show && !EaselPaper.IsVisible) return;
        EaselPaper.IsVisible = show;
        var size = PreviewViewport.Bounds;
        ViewPort.Margin = new Thickness(show ? Math.Max(0, Math.Min(size.Width, size.Height) - 16) * .055 : 0);
        if (show)
        {
            var rgb = Vm!.DarkroomPaperBaseDisplayRgb;
            static byte Encode(float v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
            EaselPaper.Background = new SolidColorBrush(Color.FromRgb(Encode(rgb[0]), Encode(rgb[1]), Encode(rgb[2])));
        }
        UpdateManagedOverlay();
        LayoutEasel();
    }

    private void LayoutEasel()
    {
        if (Vm is not { IsDarkroomWorkflow: true } vm) return;
        vm.SetDarkroomViewport(_zoom > 1 && VisibleRoiNorm(0) is { } roi ? (roi.X, roi.Y, roi.W, roi.H) : null);
        if (!EaselPaper.IsVisible || LetterboxRect() is not { } box) return;
        double edge = .06 * Math.Min(box.Width, box.Height) * _zoom;
        Canvas.SetLeft(EaselPaper, ViewPort.Bounds.X + box.X * _zoom + _pan.X - edge);
        Canvas.SetTop(EaselPaper, ViewPort.Bounds.Y + box.Y * _zoom + _pan.Y - edge);
        EaselPaper.Width = box.Width * _zoom + edge * 2;
        EaselPaper.Height = box.Height * _zoom + edge * 2;
    }

    private void ClampTool(Border tool, double x, double y)
    {
        var bounds = DarkroomFloatingLayer.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        Canvas.SetLeft(tool, Math.Clamp(x, 0, Math.Max(0, bounds.Width - tool.Bounds.Width)));
        Canvas.SetTop(tool, Math.Clamp(y, 0, Math.Max(0, bounds.Height - tool.Bounds.Height)));
    }
    private void OnToolDragStart(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Grid header || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed ||
            e.Source is Visual v && v.GetSelfAndVisualAncestors().OfType<Button>().Any()) return;
        _dragTool = header.FindAncestorOfType<Border>();
        if (_dragTool == null) return;
        _toolOffset = e.GetPosition(DarkroomFloatingLayer) - _dragTool.Bounds.Position;
        e.Pointer.Capture(header);
        e.Handled = true;
    }
    private void OnToolDragMove(object? sender, PointerEventArgs e)
    {
        if (_dragTool == null || e.Pointer.Captured != sender) return;
        var point = e.GetPosition(DarkroomFloatingLayer) - _toolOffset;
        ClampTool(_dragTool, point.X, point.Y);
    }
    private void OnToolDragEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragTool == null) return;
        _dragTool = null;
        e.Pointer.Capture(null);
    }

    private void OnContactClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button { DataContext: RollFrame frame }) return;
        if (_contactModifiers.HasFlag(KeyModifiers.Shift)) vm.FilmstripSelection.SelectRangeTo(frame);
        else if (_contactModifiers.HasFlag(Accel)) vm.FilmstripSelection.ToggleCheck(frame);
        else
        {
            DarkroomCarrierButton.Flyout?.Hide();
            vm.FilmstripSelection.SelectSingle(frame);
        }
        _contactModifiers = KeyModifiers.None;
    }
    private KeyModifiers _contactModifiers;
    private void MoveCarrier(int delta)
    {
        if (Vm is not { CurrentFrame: { } frame } vm) return;
        int index = vm.Frames.IndexOf(frame) + delta;
        if ((uint)index < vm.Frames.Count) vm.FilmstripSelection.SelectSingle(vm.Frames[index]);
    }
    private void OnDarkroomPrevFrame(object? sender, RoutedEventArgs e) => MoveCarrier(-1);
    private void OnDarkroomNextFrame(object? sender, RoutedEventArgs e) => MoveCarrier(1);
    private static double ToolValue(object? sender) => double.Parse(((Button)sender!).Tag!.ToString()!, CultureInfo.InvariantCulture);
    private void OnApplyDarkroomPaperToRoll(object? sender, RoutedEventArgs e) => Vm?.ApplyDarkroomPaperToRoll();
    private void OnStepEnlargerStops(object? sender, RoutedEventArgs e) => Vm?.StepEnlargerStops(ToolValue(sender));
    private void OnResetDarkroomEnlarger(object? sender, RoutedEventArgs e) => Vm?.ResetDarkroomEnlarger();
    private void OnGradeClick(object? sender, RoutedEventArgs e) => Vm?.SelectGradeStripGrade(ToolValue(sender));
    private void OnSampleDarkroomGreyClick(object? sender, RoutedEventArgs e) => ToggleSampling(sender, SampleMode.DisplayNeutral,
        Loc.T("框选灰条或中性区域以调整滤色。Esc 取消。"), useNegative: false);
    private async void OnAutoDarkroomFilterClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.AutoDarkroomFilterAiAsync();
    }
    private void OnHeadMode(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.EnlargerHeadMode = sender is Button { Tag: "RGB" }
            ? DarkroomHeadMode.AdditiveRgb : DarkroomHeadMode.SubtractiveYmc;
    }
    private void OnRingStep(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.RingAroundStepCc = ToolValue(sender);
    }
    private void OnRingTileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DarkroomRingAroundTileVm tile }) Vm?.StepRingAroundCandidate(tile);
    }
    private void OnCommitRing(object? sender, RoutedEventArgs e) => Vm?.CommitRingAroundSession();
    private void OnStripCount(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.TestStripStepCount = vm.TestStripStepCount == 5 ? 7 : 5;
        StripCount.Content = vm.TestStripStepCount == 5 ? Loc.T("5 档") : Loc.T("7 档");
    }
    private void OnStripStep(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.TestStripStepStops = vm.TestStripStepStops == .25 ? .5 : .25;
        StripStep.Content = vm.TestStripStepStops == .25 ? Loc.T("¼ 档") : Loc.T("½ 档");
    }
    private void OnStripTileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DarkroomStripTileVm tile }) return;
        if (tile.Step != null) Vm?.ApplyTestStripStep(tile.Step);
        else Vm?.SelectGradeStripGrade(tile.Grade);
    }
    private void OnCloseTool(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        switch ((sender as Button)?.Tag)
        {
            case "RingAround": vm.CancelRingAroundSession(); break;
            case "TestStrip": vm.IsTestStripOpen = false; break;
            case "GradeStrip": vm.IsGradeStripOpen = false; break;
            case "HdCurve": vm.IsHdCurveOpen = false; break;
        }
    }
}
