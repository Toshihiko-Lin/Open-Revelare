using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private WeakReference<Core.ImageBuffer>? _carrierSource;
    private (int Turns, bool FlipH, bool FlipV, double Rotation, string Space) _carrierGeometry;
    private Bitmap? _carrierFilm, _paperPixel;
    private (string Space, float R, float G, float B)? _paperKey;
    private bool _shiftCarrier;
    private int _shutterGeneration;
    private bool? _shutterTarget;
    private (Point Start, Rect Box, double? Angle)? _composition;
    private static readonly Cursor RotateCursor = new(StandardCursorType.Cross);

    private bool _benchResized;
    private Vector? _benchOffsetBeforeMeter;

    private void SetupBenchGrips()
    {
        var settings = Settings.Current;
        PaneGrip.Attach(DarkroomBenchSplitter, Dock.Left, () => DarkroomBench.Bounds.Width, value =>
        {
            _benchResized = value.HasValue;
            settings.DarkroomBenchWidth = value ?? 388;
            SizeBench(Bounds.Width);
        });
        PaneGrip.Attach(DarkroomRigSplitter, Dock.Top, () => DarkroomEnlargerRig.Height, value =>
        {
            settings.DarkroomRigHeight = value;
            SizeBench(Bounds.Width);
        });
        PaneGrip.Attach(DarkroomCarrierSplitter, Dock.Bottom, () => DarkroomCarrierBar.Height, value =>
        {
            settings.DarkroomCarrierHeight = value;
            SizeBench(Bounds.Width);
        });
        PaneGrip.Attach(DarkroomProofSplitter, Dock.Bottom, () => ProofingBody.Height, value =>
        {
            settings.DarkroomProofHeight = value;
            SizeProofingDock();
        });
    }

    private void SizeBench(double width)
    {
        var settings = Settings.Current;
        double bench = settings.DarkroomBenchWidth;
        if (!_benchResized && bench == 388)
            bench = width <= 1040 ? 340 : width <= 1360 ? 352 : width <= 1680 ? 368 : 388;
        DarkroomWorkspace.ColumnDefinitions[0].Width = new(Math.Min(bench, Math.Max(320, width - 460)));

        double height = Bounds.Height > 0 ? Bounds.Height : Height;
        NegativeCarrierWindow.Height = height < 820 ? 54 : 66;
        bool metering = Vm?.IsMeterActive == true;
        DarkroomRigSplitter.IsEnabled = !metering;
        double available = height - ((Border)NavigationBar.Parent!).Height - StatusBar.Height
            - NegativeCarrierWindow.Height - DarkroomRigSplitter.Height - DarkroomCarrierSplitter.Height
            - DarkroomCarrierBar.Margin.Top - DarkroomCarrierBar.Margin.Bottom - (metering ? MeterFooterBar.Height : 0);
        double budget = available - BenchScroll.MinHeight;
        double rig = metering ? 110 : settings.DarkroomRigHeight ?? (height <= 700 ? 182 : 200);
        double carrier = settings.DarkroomCarrierHeight ?? (height < 820 ? 136 : 164);
        // Keep the preferred dimensions intact when the window shrinks.
        DarkroomEnlargerRig.Height = Math.Min(rig, Math.Max(110, budget - 104));
        DarkroomCarrierBar.Height = Math.Min(carrier, Math.Max(104, budget - DarkroomEnlargerRig.Height));
        BenchScroll.MaxHeight = Math.Max(BenchScroll.MinHeight, available - DarkroomEnlargerRig.Height - DarkroomCarrierBar.Height);
    }

    private void UpdateMeterBench()
    {
        if (Vm?.IsMeterActive == true)
        {
            if (!DarkroomWorkspace.IsVisible || _benchOffsetBeforeMeter.HasValue) return;
            _benchOffsetBeforeMeter = BenchScroll.Offset;
            WorkspaceControlHost.Transfer(MeterLauncher, MeterActivePanel, 0);
            MeterAdvancedExpander.IsExpanded = MeterDiagnosticsExpander.IsExpanded = false;
            SizeBench(Bounds.Width);
            BenchScroll.Offset = default;
        }
        else if (_benchOffsetBeforeMeter is { } offset)
        {
            _benchOffsetBeforeMeter = null;
            WorkspaceControlHost.Transfer(MeterLauncher, MeterLauncherHost);
            SizeBench(Bounds.Width);
            // Wait for the regular bench content to contribute its scroll extent again.
            Dispatcher.UIThread.Post(() =>
            {
                if (Vm?.IsMeterActive != true) BenchScroll.Offset = offset;
            }, DispatcherPriority.Loaded);
        }
    }

    private void ConfigureBench(bool active, double width)
    {
        bool changed = DarkroomWorkspace.IsVisible != active;
        DarkroomWorkspace.IsVisible = DarkroomPrintTools.IsVisible = active;
        CinemaWorkspace.IsVisible = !active;
        if (active)
        {
            InspectorWorkspace.IsVisible = InspectorSplitter.IsVisible = false;
            SizeBench(width);
        }
        if (!changed) return;
        if (active)
        {
            CarrierStack.Refresh();
            UpdateBenchMat();
        }
        if (!active)
        {
            ClearEaselCursor();
            StopExposurePulse();
            StopShutter();
            FinishComposition(false);
            Vm?.CancelDarkroomOpticalCropEdit();
        }
        var host = active ? DarkroomStageHost : PreviewWorkspace;
        WorkspaceControlHost.Transfer(PreviewToolbar, active ? DarkroomStageHost : PreviewToolbarHost, 0);
        WorkspaceControlHost.Transfer(NoticeStrip, host, 1);
        WorkspaceControlHost.Transfer(PreviewViewport, host, 2);
        Grid.SetRow(ProofingDock, active ? 4 : 3);
        WorkspaceControlHost.Transfer(ProofingDock, host, active ? 4 : 3);
        UpdateProofingDock();
        UpdateEasel();
    }

    private void UpdateBenchMat()
    {
        var color = App.ViewerColor(Settings.Current.ViewerBackground);
        byte gray = (byte)Math.Round(.2126 * color.R + .7152 * color.G + .0722 * color.B);
        DarkroomStageHost.Resources["ViewerBrush"] = new SolidColorBrush(Color.FromRgb(gray, gray, gray));
    }

    private void SetupBench()
    {
        void RefreshPaperTools()
        {
            if (DarkroomWorkspace.IsVisible && Vm is { } vm) SyncBench(vm);
        }
        Loc.Changed += RefreshPaperTools;
        Closed += (_, _) => Loc.Changed -= RefreshPaperTools;
        DarkroomPaperAspectCombo.SelectionChanged += (_, _) =>
        {
            if (DarkroomPaperAspectCombo.DataContext is MainViewModel vm && DarkroomPaperAspectCombo.SelectedIndex is >= 0 and var index && index != (int)vm.DarkroomPaperAspect)
                vm.DarkroomPaperAspect = (DarkroomPaperAspect)index;
        };
        DarkroomPaperOrientationBtn.Click += (_, _) => Vm?.ToggleDarkroomPaperOrientation();
        DarkroomRotationReadoutBtn.Click += (_, _) => Vm?.ResetDarkroomRotation();
        // The paper and blades extend beyond the inset Overlay. Capture there only after hit testing.
        PreviewViewport.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (CanEdgeRotate && e.GetCurrentPoint(Overlay).Properties.IsLeftButtonPressed && BeginComposition(e))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        PreviewViewport.PointerMoved += (_, e) =>
        {
            if (_composition != null || _panning) return;
            var zone = CanEdgeRotate && LetterboxRect() is { } box ? EaselZone(e.GetPosition(Overlay), box) : EaselHitZone.None;
            Cursor? cursor = zone == EaselHitZone.EdgeRotate ? RotateCursor : zone == EaselHitZone.InnerPan && CanCompose ? GrabCursor : null;
            if (cursor != null) PreviewViewport.Cursor = Overlay.Cursor = cursor;
            else ClearEaselCursor();
        };
        PreviewViewport.PointerExited += (_, _) => { if (_composition == null) ClearEaselCursor(); };
        ActualThemeVariantChanged += (_, _) => UpdateBenchMat();
        DarkroomStageHost.SizeChanged += (_, _) =>
        {
            DarkroomStageHost.Classes.Set("compactTools", DarkroomStageHost.Bounds.Width < 1010);
            SizeProofingDock();
            RefreshPaperTools();
        };
        foreach (var button in new[] { CarrierAdvance, CarrierGate })
            button.AddHandler(PointerPressedEvent, (_, e) => _shiftCarrier = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        var rig = DarkroomEnlargerRig;
        rig.HeadModeToggleRequested += (_, _) =>
        {
            if (Vm is { IsDarkroomColorPaper: true } vm)
                vm.EnlargerHeadMode = vm.IsAdditiveHeadMode ? DarkroomHeadMode.SubtractiveYmc : DarkroomHeadMode.AdditiveRgb;
        };
        rig.ExposureStopStepRequested += (_, e) => Vm?.StepEnlargerStops(e.DeltaStops);
        rig.LoupeToggleRequested += (_, _) => IsLoupeActive = !IsLoupeActive;
        rig.NegativeViewToggleRequested += (_, _) => ToggleNegative();
        rig.EaselBladesToggleRequested += (_, _) => { if (Vm is { } vm) vm.ShowEaselBlades = !vm.ShowEaselBlades; };
        rig.CarrierAdvanceRequested += (_, e) => { if (e.OpenLightbox) OpenContactSheet(); else MoveCarrier(e.Delta); };
        rig.MagnificationChanging += (_, e) =>
        {
            if (Vm is { } vm) vm.SetDarkroomOpticalCropLive(e.Magnification, vm.DarkroomOpticalOffsetX, vm.DarkroomOpticalOffsetY);
        };
        rig.MagnificationCommitted += (_, _) => Vm?.CommitDarkroomOpticalCropEdit();
        rig.MagnificationCanceled += (_, _) => Vm?.CancelDarkroomOpticalCropEdit();
        rig.MagnificationResetRequested += (_, _) => Vm?.ResetDarkroomOpticalCrop();
        Closed += (_, _) => { StopShutter(); _carrierFilm?.Dispose(); _paperPixel?.Dispose(); };
    }

    private void OnAdvanceCarrier(object? sender, RoutedEventArgs e)
    {
        if (_shiftCarrier) OpenContactSheet();
        else MoveCarrier(1);
        _shiftCarrier = false;
    }

    private void OnOpticalReset(object? sender, RoutedEventArgs e) => Vm?.ResetDarkroomOpticalCrop();
    private void OnBorderChoice(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.DarkroomBorderPercent = (int)ToolValue(sender);
    }

    private void SyncBench(MainViewModel vm)
    {
        DarkroomEnlargerRig.HeadMode = vm.IsAdditiveHeadMode ? EnlargerHeadMode.AdditiveRgbLed : EnlargerHeadMode.DichroicYmc;
        if (_shutterTarget == null) DarkroomEnlargerRig.IsNegativeView = vm.ObservationMode == PreviewObservationMode.Negative;
        foreach (var choice in BorderChoices.Children.OfType<RadioButton>())
            choice.IsChecked = ToolValue(choice) == vm.DarkroomBorderPercent;
        DarkroomPaperAspectCombo.SelectedIndex = (int)vm.DarkroomPaperAspect;
        DarkroomRotationReadoutBtn.Content = $"{vm.Rotation:+0.0;-0.0;0.0}°";
        DarkroomRotationReadoutBtn.FontWeight = Math.Abs(vm.Rotation) > 1e-6 ? FontWeight.Bold : FontWeight.Normal;
        UpdatePaperEaselSummary(vm);
        var source = vm.CarrierSource;
        if (!vm.IsDarkroomRotationEditing && (_carrierGeometry != vm.CarrierGeometry || _carrierSource == null ||
            !_carrierSource.TryGetTarget(out var cached) || cached != source))
        {
            _carrierGeometry = vm.CarrierGeometry;
            _carrierSource = source == null ? null : new(source);
            var previous = _carrierFilm;
            DarkroomEnlargerRig.NegativePreview = _carrierFilm = vm.CreateCarrierNegative();
            vm.Retire(previous);
        }
        CarrierFilm.Update(_carrierFilm, null, CropBox(vm));
        CarrierNumber.Text = vm.CurrentFrame is { } frame ? $"#{vm.Frames.IndexOf(frame) + 1:00}" : string.Empty;
        string mag = $"{vm.DarkroomOpticalMagnification:0.00}×";
        CarrierStatus.Text = Loc.T(vm.HasDarkroomOpticalCrop ? "片夹入槽 · 光学裁切" : "片夹入槽 · 满幅") + " " + mag;
        CarrierStatus.Foreground = vm.HasDarkroomOpticalCrop
            ? new SolidColorBrush(Color.Parse(ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? "#895514" : "#E6AA57"))
            : CarrierNumber.Foreground;
        string reset = Loc.T("裁切") + " " + mag + " · " + Loc.T("复位");
        ResetOpticalCrop.Content = DarkroomStageHost.Bounds.Width < 720 ? Loc.T("复位") : reset;
        ToolTip.SetTip(ResetOpticalCrop, reset);
    }

    private static Rect? CropBox(MainViewModel vm) => vm.HasDarkroomOpticalCrop && vm.OpticalRect is { } c
        ? new Rect(c.X, c.Y, c.W, c.H) : null;

    private void StopShutter()
    {
        _shutterGeneration++;
        _shutterTarget = null;
        DarkroomShutterOverlay.Opacity = 0;
    }

    private async void Shutter(bool negative)
    {
        if (Vm is not { } vm) return;
        int generation = ++_shutterGeneration;
        _shutterTarget = negative;
        DarkroomEnlargerRig.IsNegativeView = negative;
        bool animate = !MotionPreferences.IsReducedMotionEnabled();
        UpdateManagedOverlay();
        long start = Environment.TickCount64;
        double initial = DarkroomShutterOverlay.Opacity;
        bool swapped = false;
        while (generation == _shutterGeneration)
        {
            long elapsed = animate ? Environment.TickCount64 - start : 195;
            if (!swapped && elapsed >= 75)
            {
                DarkroomShutterOverlay.Opacity = animate ? .95 : 0;
                if (negative) vm.ShowNegativeView(); else vm.ShowPositiveView();
                swapped = true;
                if (generation != _shutterGeneration) return;
                if (animate) { await Task.Delay(8); continue; }
            }
            if (elapsed >= 195) break;
            DarkroomShutterOverlay.Opacity = elapsed < 75
                ? initial + (.95 - initial) * Math.Pow(elapsed / 75d, 2)
                : .95 * Math.Pow((195 - elapsed) / 120d, 3);
            await Task.Delay(8);
        }
        if (generation != _shutterGeneration) return;
        StopShutter();
        UpdateEasel();
    }

    private void ClearEaselCursor()
    {
        if (PreviewViewport.Cursor != RotateCursor && PreviewViewport.Cursor != GrabCursor) return;
        PreviewViewport.ClearValue(CursorProperty);
        UpdatePanCursor();
    }

    private EaselHitZone EaselZone(Point point, Rect box) =>
        DarkroomOpticalCropMath.HitTestEasel(point, box, ViewPort.Margin.Left + 24);

    private bool CanCompose => CanEdgeRotate && Vm is { HasDarkroomOpticalCrop: true };
    private bool CanEdgeRotate => DarkroomWorkspace.IsVisible && _zoom <= 1.001 && (CanInspect || _mode == SampleMode.DarkroomCrop) && !IsLoupeActive &&
        Vm is { HasImage: true, ObservationMode: PreviewObservationMode.Normal } && _shutterTarget == null;

    private bool BeginComposition(PointerPressedEventArgs e)
    {
        if (_composition != null || Vm is not { } vm || LetterboxRect() is not { } box) return false;
        Point p = e.GetPosition(Overlay);
        var zone = EaselZone(p, box);
        if (zone == EaselHitZone.EdgeRotate)
        {
            vm.BeginDarkroomRotationEdit();
            if (!vm.IsDarkroomRotationEditing) return false;
            _composition = (p, box, vm.Rotation);
        }
        else if (zone == EaselHitZone.InnerPan && CanCompose && e.ClickCount != 2)
        {
            vm.BeginDarkroomOpticalCropEdit();
            _composition = (p, box, null);
        }
        else return false;
        CaptureOverlayPointer(e.Pointer);
        LayoutEasel();
        UpdateManagedOverlay();
        return true;
    }

    private void FinishComposition(bool commit)
    {
        if (_composition is not { } drag) return;
        _composition = null;
        ClearEaselCursor();
        if (drag.Angle != null)
        {
            if (commit && CanEdgeRotate) Vm?.CommitDarkroomRotationEdit(); else Vm?.CancelDarkroomRotationEdit();
        }
        else if (commit && CanCompose) Vm?.CommitDarkroomOpticalCropEdit(); else Vm?.CancelDarkroomOpticalCropEdit();
        ReleaseOverlayPointer();
        LayoutEasel();
        UpdateManagedOverlay();
    }
}
