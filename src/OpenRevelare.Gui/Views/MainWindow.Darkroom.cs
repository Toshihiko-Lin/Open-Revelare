using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Animation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private Border? _dragTool;
    private Vector _toolOffset;
    private int _toolDepth;
    private bool _contactsOpen;

    private void SetupDarkroom()
    {
        ContactSheetGrid.AddHandler(PointerPressedEvent, (_, e) => _contactModifiers = e.KeyModifiers, RoutingStrategies.Tunnel);
        _timerPulse.Tick += (_, _) =>
        {
            _timerPulse.Stop();
            TimerWellBorder.Classes.Remove("pulse");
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
        PreviewViewport.SizeChanged += (_, _) =>
        {
            UpdateEasel();
            if (_contactsOpen) LayoutContacts();
        };
        ViewPort.SizeChanged += (_, _) => LayoutEasel();
        AddHandler(KeyDownEvent, (_, e) => HandleDarkroomKey(e), RoutingStrategies.Tunnel);
    }

    private bool HandleDarkroomKey(KeyEventArgs e)
    {
        if (_contactsOpen && !e.Handled) return HandleContactKey(e);
        if (e.Handled || Vm is not { HasAnyDarkroomFloatingWindow: true, IsOnboardingActive: false } vm || IsDustComparing) return false;
        if (e.Key == Key.Enter && vm.IsRingAroundOpen) vm.CommitRingAroundSession();
        else if (e.Key == Key.Escape && vm.IsRingAroundOpen) vm.CancelRingAroundSession();
        else if (e.Key == Key.Escape) vm.CloseAllDarkroomFloatingWindows();
        else return false;
        return e.Handled = true;
    }

    internal bool RequiresManagedOverlay => _managedCropOverlay || _contactsOpen || EaselPaper.IsVisible ||
        Vm?.IsOnboardingActive == true || Vm?.HasAnyDarkroomFloatingWindow == true;

    private void UpdateManagedOverlay()
    {
        if (OperatingSystem.IsWindows())
            WindowsPreview.SetManagedOverlayActive(RequiresManagedOverlay);
    }

    private void UpdateGradeButtons(MainViewModel vm)
    {
        foreach (var button in GradeButtons.Children.OfType<Button>())
            button.Classes.Set("active", ToolValue(button) == vm.DarkroomPaperGrade);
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

    private ContactSheetMetrics _sheet;
    private int _contactFocus;
    private KeyModifiers _contactModifiers;

    private void OnToggleContactSheet(object? sender, RoutedEventArgs e)
    {
        if (_contactsOpen) CloseContactSheet();
        else OpenContactSheet();
    }

    private void OpenContactSheet()
    {
        if (Vm is not { IsDarkroomWorkflow: true, IsDevelopOpen: true } vm || DustToolbar.IsVisible) return;
        _contactsOpen = true;
        DarkroomCarrierButton.IsChecked = true;
        UpdateManagedOverlay();
        DarkroomToolRail.IsEnabled = false;
        DarkroomToolRail.Opacity = .5;
        _contactFocus = vm.CurrentFrame is { } frame ? vm.Frames.IndexOf(frame) : 0;
        LayoutContacts();
        ContactSheetCard.Transitions = null;
        ContactSheetCard.Opacity = 0;
        ContactSheetLayer.IsVisible = true;
        if (!MotionPreferences.IsReducedMotionEnabled())
            ContactSheetCard.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(120) }
            };
        ContactSheetCard.Opacity = 1;
    }

    private void OnCloseContactSheet(object? sender, RoutedEventArgs e) => CloseContactSheet();

    private void CloseContactSheet()
    {
        if (!_contactsOpen) return;
        ContactSheetLayer.IsVisible = false;
        ContactSheetGrid.ItemsSource = null;
        DarkroomToolRail.IsEnabled = true;
        DarkroomToolRail.Opacity = 1;
        _contactsOpen = false;
        _contactModifiers = KeyModifiers.None;
        DarkroomCarrierButton.IsChecked = false;
        DarkroomCarrierButton.Focus();
        UpdateManagedOverlay();
    }

    private void LayoutContacts()
    {
        if (!_contactsOpen || Vm is not { } vm) return;
        var bounds = PreviewViewport.Bounds;
        int count = vm.Frames.Count;
        _contactFocus = Math.Clamp(_contactFocus, 0, Math.Max(0, count - 1));
        var metrics = ContactSheetLayout.Compute(bounds.Width, bounds.Height, count);
        int page = ContactSheetLayout.PageForFrame(_contactFocus, metrics.PageSize);
        _sheet = page == 0 ? metrics : ContactSheetLayout.Compute(bounds.Width, bounds.Height, count, page);
        ContactSheetCard.Width = _sheet.SheetWidth;
        ContactSheetCard.Height = _sheet.SheetHeight;
        // Each cell contributes half the gutter on all sides, including the outside edges.
        ContactSheetGrid.Width = _sheet.Columns * (_sheet.CellWidth + ContactSheetLayout.CellGap);
        ContactSheetGrid.Height = _sheet.GridHeight + ContactSheetLayout.CellGap;
        if (ContactSheetGrid.ItemsPanelRoot is UniformGrid panel) ConfigureContactPanel(panel);
        int current = vm.CurrentFrame is { } active ? vm.Frames.IndexOf(active) + 1 : 0;
        string number = current.ToString("00", CultureInfo.InvariantCulture);
        ContactSheetHeaderTitle.Text = Loc.F($"整卷 {count} 帧 · 已装片 #{number}");
        ContactSheetPageText.Text = $"{page + 1} / {_sheet.PageCount}";
        ContactPrevPage.IsEnabled = page > 0;
        ContactNextPage.IsEnabled = page + 1 < _sheet.PageCount;
        var frames = vm.Frames.Skip(_sheet.StartIndex).Take(_sheet.VisibleCount).ToArray();
        foreach (var item in frames) item.IsInCarrier = item == vm.CurrentFrame;
        ContactSheetGrid.ItemsSource = frames;
        Dispatcher.UIThread.Post(FocusContact, DispatcherPriority.Loaded);
    }

    private void OnContactPanelLoaded(object? sender, RoutedEventArgs e) => ConfigureContactPanel((UniformGrid)sender!);

    private void ConfigureContactPanel(UniformGrid panel)
    {
        panel.Columns = _sheet.Columns;
        panel.Rows = _sheet.Rows;
    }

    private void FocusContact()
    {
        if (!_contactsOpen || _sheet.VisibleCount == 0) return;
        ContactSheetGrid.ContainerFromIndex(_contactFocus - _sheet.StartIndex)?.GetVisualDescendants()
            .OfType<Button>().FirstOrDefault(b => b.Classes.Contains("contactTile"))?.Focus(NavigationMethod.Directional);
    }

    private void OnContactFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is Button { DataContext: RollFrame frame } && Vm is { } vm)
            _contactFocus = vm.Frames.IndexOf(frame);
    }

    private void OnContactPage(object? sender, RoutedEventArgs e) => TurnContactPage(sender == ContactNextPage ? 1 : -1);

    private void OnContactWheel(object? sender, PointerWheelEventArgs e)
    {
        TurnContactPage(-Math.Sign(e.Delta.Y));
        e.Handled = true;
    }

    private void TurnContactPage(int direction)
    {
        if (direction == 0 || (uint)(_sheet.PageIndex + direction) >= _sheet.PageCount) return;
        _contactFocus += direction * _sheet.PageSize;
        LayoutContacts();
    }

    private bool HandleContactKey(KeyEventArgs e)
    {
        if (Vm is not { } vm) return false;
        if (e.Key == Key.Escape) CloseContactSheet();
        else if (e.Source is Visual source && source != this && source != ContactSheetLayer &&
                 !source.GetVisualAncestors().Contains(ContactSheetLayer)) return false;
        else if (e.Key is Key.PageUp or Key.PageDown) TurnContactPage(e.Key == Key.PageUp ? -1 : 1);
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && vm.Frames.Count > 0)
        {
            int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
            int dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
            _contactFocus = ContactSheetLayout.MoveFocus(_contactFocus, dx, dy, vm.Frames.Count, _sheet.Columns);
            if (ContactSheetLayout.PageForFrame(_contactFocus, _sheet.PageSize) != _sheet.PageIndex) LayoutContacts();
            else FocusContact();
        }
        else if (e.Key is Key.Space or Key.Enter && (uint)_contactFocus < vm.Frames.Count)
        {
            if (e.Source is Button button && !button.Classes.Contains("contactTile")) return false;
            var frame = vm.Frames[_contactFocus];
            if (e.Key == Key.Space) vm.FilmstripSelection.ToggleCheck(frame);
            else LoadContact(frame);
        }
        else return false;
        return e.Handled = true;
    }

    private void LoadContact(RollFrame frame)
    {
        CloseContactSheet();
        Vm?.FilmstripSelection.SelectSingle(frame);
    }

    private void OnContactCheck(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: RollFrame frame } && Vm is { } vm)
        {
            if (_contactModifiers.HasFlag(KeyModifiers.Shift)) vm.FilmstripSelection.SelectRangeTo(frame);
            else vm.FilmstripSelection.ToggleCheck(frame);
            _contactModifiers = KeyModifiers.None;
        }
        e.Handled = true;
    }

    private void OnContactClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button { DataContext: RollFrame frame }) return;
        if (_contactModifiers.HasFlag(KeyModifiers.Shift)) vm.FilmstripSelection.SelectRangeTo(frame);
        else if ((_contactModifiers & (Accel | KeyModifiers.Control)) != 0) vm.FilmstripSelection.ToggleCheck(frame);
        else LoadContact(frame);
        _contactModifiers = KeyModifiers.None;
    }

    private void MoveCarrier(int delta)
    {
        if (Vm is not { CurrentFrame: { } frame } vm) return;
        CloseContactSheet();
        int index = vm.Frames.IndexOf(frame) + delta;
        if ((uint)index < vm.Frames.Count) vm.FilmstripSelection.SelectSingle(vm.Frames[index]);
    }
    private void OnDarkroomPrevFrame(object? sender, RoutedEventArgs e) => MoveCarrier(-1);
    private void OnDarkroomNextFrame(object? sender, RoutedEventArgs e) => MoveCarrier(1);
    private static double ToolValue(object? sender) => double.Parse(((Button)sender!).Tag!.ToString()!, CultureInfo.InvariantCulture);
    private void OnApplyDarkroomPaperToRoll(object? sender, RoutedEventArgs e) => Vm?.ApplyDarkroomPaperToRoll();
    private readonly DispatcherTimer _timerPulse = new() { Interval = TimeSpan.FromMilliseconds(140) };

    private void UpdateEnlargerControls(MainViewModel vm)
    {
        EnlargerStepMinusHalf.IsEnabled = EnlargerStepMinusQuarter.IsEnabled = vm.EnlargerExposureStops > -4;
        EnlargerStepPlusHalf.IsEnabled = EnlargerStepPlusQuarter.IsEnabled = vm.EnlargerExposureStops < 4;
        foreach (var radio in ToningButtons.Children.OfType<RadioButton>())
            radio.IsChecked = ToolValue(radio) == vm.DarkroomBwToningIndex;
    }

    private void OnBwToning(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.DarkroomBwToningIndex = (int)ToolValue(sender);
    }

    private void OnStepEnlargerStops(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button { IsEnabled: true }) return;
        double before = vm.EnlargerExposureStops;
        vm.StepEnlargerStops(ToolValue(sender));
        if (vm.EnlargerExposureStops == before || MotionPreferences.IsReducedMotionEnabled()) return;
        _timerPulse.Stop();
        TimerWellBorder.Classes.Set("pulse", true);
        _timerPulse.Start();
    }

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
