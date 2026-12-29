using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using System.Diagnostics;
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
    private Window? _proofWindow;
    private bool _contactsOpen;
    private bool _contactsTransitioning;
    private bool _contactsClosing;
    private int _contactsTransitionGeneration;
    internal bool IsContactsTransitioning => _contactsTransitioning;

    private void SetupDarkroom()
    {
        SetupBench();
        BindFilterStep(YellowMinus, 'Y', -1);
        BindFilterStep(YellowPlus, 'Y', 1);
        BindFilterStep(MagentaMinus, 'M', -1);
        BindFilterStep(MagentaPlus, 'M', 1);
        BindFilterStep(CyanMinus, 'C', -1);
        BindFilterStep(CyanPlus, 'C', 1);
        RedMinus.Click += (_, _) => Vm?.StepLamp(0, -1d / 6);
        RedPlus.Click += (_, _) => Vm?.StepLamp(0, 1d / 6);
        GreenMinus.Click += (_, _) => Vm?.StepLamp(1, -1d / 6);
        GreenPlus.Click += (_, _) => Vm?.StepLamp(1, 1d / 6);
        BlueMinus.Click += (_, _) => Vm?.StepLamp(2, -1d / 6);
        BluePlus.Click += (_, _) => Vm?.StepLamp(2, 1d / 6);
        TimerSecondsInput.AddHandler(KeyDownEvent, OnTimerSecondsKey, RoutingStrategies.Tunnel);
        TimerSecondsInput.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (TimerSecondsInput.IsFocused || !e.GetCurrentPoint(TimerSecondsInput).Properties.IsLeftButtonPressed) return;
            // The first press edits the whole time. Subsequent presses position the caret.
            TimerSecondsInput.Focus();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ContactSheetBackdrop.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            CloseContactSheet();
        };
        ContactSheetGrid.AddHandler(PointerPressedEvent, (_, e) => _contactModifiers = e.KeyModifiers, RoutingStrategies.Tunnel);
        // Space toggles selection on key down. Suppress the tile button's click on release.
        ContactSheetGrid.AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Space && e.Source is Button tile && tile.Classes.Contains("contactTile"))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        _timerPulse.Tick += (_, _) => StopExposurePulse();
        Closed += (_, _) => StopExposurePulse();
        PreviewWorkspace.SizeChanged += (_, _) => SizeProofingDock();
        ProofingBody.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) SizeProofingDock();
        };
        ProofingContent.SizeChanged += (_, _) => SizeProofingDock();
        PreviewViewport.SizeChanged += (_, _) =>
        {
            if (DarkroomProofSplitter.IsVisible) SizeProofingDock();
            UpdateEasel();
        };
        WorkspaceGrid.SizeChanged += (_, _) => LayoutContacts();
        Closed += (_, _) => CancelContactsTransition();
        ActualThemeVariantChanged += (_, _) => UpdateContactTheme();
        UpdateContactTheme();
        EaselPaper.RenderTransform = _paperTranslation;
        EaselBladesOverlay.RenderTransform = _bladeTranslation;
        ScalingChanged += (_, _) => EaselBladesOverlay.Child?.InvalidateVisual();
        ViewPort.SizeChanged += (_, _) =>
        {
            if (_composition is { } drag && LetterboxRect() is { } box)
                _composition = drag with { Box = box };
            LayoutEasel();
        };
        AddHandler(KeyDownEvent, (_, e) => HandleDarkroomKey(e), RoutingStrategies.Tunnel);
    }

    private bool HandleDarkroomKey(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is Border grip && grip.Classes.Contains("diGrip")) return false;
        if (_contactsOpen && !e.Handled) return HandleContactKey(e);
        if (e.Handled || Vm is not { HasAnyDarkroomFloatingWindow: true, IsOnboardingActive: false } vm || DustToolbar.IsVisible ||
            _mode != SampleMode.None || IsTextEditing(e.Source as IInputElement) ||
            IsTextEditing((e.Source as Visual)?.GetVisualRoot() is Window owner ? owner.FocusManager?.GetFocusedElement() : FocusManager?.GetFocusedElement())) return false;
        if (e.Key == Key.Enter && vm.IsRingAroundOpen) vm.CommitRingAroundSession();
        else if (e.Key == Key.Escape && vm.IsRingAroundOpen) vm.CancelRingAroundSession();
        else if (e.Key == Key.Escape) vm.CloseAllDarkroomFloatingWindows();
        else return false;
        return e.Handled = true;
    }

    internal bool RequiresManagedOverlay => IsLoupeActive || _managedCropOverlay || _contactsOpen || _contactsTransitioning ||
        EaselPaper.IsVisible || EaselBladesOverlay.IsVisible || PrintComposition.IsVisible || _shutterTarget != null ||
        Vm?.IsOnboardingActive == true || DustFloatingPalette.IsVisible || CropFloatingPalette.IsVisible || Vm?.IsDustReviewActive == true;

    private void UpdateManagedOverlay()
    {
        if (OperatingSystem.IsWindows())
            WindowsPreview.SetManagedOverlayActive(RequiresManagedOverlay);
    }

    private void UpdateGradeButtons(MainViewModel vm)
    {
        foreach (var button in MultigradeScale.Children.OfType<Button>())
            button.Classes.Set("active", ToolValue(button) == vm.DarkroomPaperGrade);
    }

    private bool _easelPending;
    private readonly TranslateTransform _paperTranslation = new();
    private readonly TranslateTransform _bladeTranslation = new();

    private void UpdateEasel()
    {
        if (Vm is not { } vm) return;
        _easelPending = vm.IsUiBatchActive;
        if (_easelPending) return;
        bool active = DarkroomWorkspace.IsVisible && vm.IsDarkroomWorkflow;
        if (active) SyncBench(vm);
        bool print = active && vm.HasImage && vm.ObservationMode == PreviewObservationMode.Normal;
        EaselPaper.IsVisible = print && vm.DarkroomBorderPercent > 0;
        EaselBladesOverlay.IsVisible = print && vm.ShowEaselBlades;
        // Proxy renders round both crop endpoints independently. Fit the photo and easel
        // to the oriented, unrounded crop, including when the settled render arrives.
        Size? printSize = null;
        if (print && vm.CarrierSource != null)
        {
            double aspect = vm.OrientedFrameAspect;
            if (!vm.CropEditing && vm.CurrentCrop is { W: > 0, H: > 0 } crop)
                aspect *= crop.W / crop.H;
            printSize = new Size(aspect, 1);
        }
        PreviewImg.LogicalSize = printSize;
        PreviewImg.UseLayoutRounding = printSize == null;
        double blade = EaselBladesOverlay.IsVisible ? Controls.EaselBladesOverlay.Blade : 0;
        double fraction = print ? vm.DarkroomBorderPercent / 100d : 0;
        double available = Math.Max(0, Math.Min(PreviewViewport.Bounds.Width, PreviewViewport.Bounds.Height) - 16 - 2 * blade);
        ViewPort.Margin = new Thickness(blade + available * fraction / (1 + 2 * fraction));
        if (EaselPaper.IsVisible)
        {
            var rgb = vm.DarkroomPaperBaseDisplayRgb;
            var key = (vm.CurrentOutputSpace.Name, rgb[0], rgb[1], rgb[2]);
            if (_paperKey != key)
            {
                _paperKey = key;
                var previous = _paperPixel;
                PaperBaseFill.Source = _paperPixel = Interop.BitmapConvert.ToBitmap(new Core.ImageBuffer(1, 1, rgb), vm.CurrentOutputSpace);
                vm.Retire(previous);
            }
        }
        LayoutEasel();
        UpdateManagedOverlay();
    }

    private void LayoutEasel()
    {
        PrintComposition.IsVisible = DarkroomWorkspace.IsVisible && (_composition != null ||
            Vm is { ObservationMode: PreviewObservationMode.Negative, HasDarkroomOpticalCrop: true });
        if (Vm is not { IsDarkroomWorkflow: true } vm) return;
        vm.SetDarkroomViewport(_zoom > 1 && VisibleRoiNorm(0) is { } roi ? (roi.X, roi.Y, roi.W, roi.H) : null);
        if ((_composition?.Box ?? LetterboxRect()) is not { } box) return;
        if (PrintComposition.IsVisible) PrintComposition.Update(null, box, _composition == null ? CropBox(vm) : null,
            _composition != null, _composition?.Angle != null ? vm.Rotation : null);
        double edge = vm.DarkroomBorderPercent / 100d * Math.Min(box.Width, box.Height) * _zoom;
        void Place(Control control, TranslateTransform translation, double pad)
        {
            double width = box.Width * _zoom + pad * 2, height = box.Height * _zoom + pad * 2;
            if (double.IsNaN(control.Width) || Math.Abs(control.Width - width) > 1e-3) control.Width = width;
            if (double.IsNaN(control.Height) || Math.Abs(control.Height - height) > 1e-3) control.Height = height;
            // ApplyTransform updates these in the same turn as ZoomGrid, without arranging the canvas.
            translation.X = ViewPort.Bounds.X + box.X * _zoom + _pan.X - pad;
            translation.Y = ViewPort.Bounds.Y + box.Y * _zoom + _pan.Y - pad;
        }
        if (EaselPaper.IsVisible) Place(EaselPaper, _paperTranslation, edge);
        if (EaselBladesOverlay.IsVisible) Place(EaselBladesOverlay, _bladeTranslation, edge + Controls.EaselBladesOverlay.Blade);
    }

    private void UpdateProofingDock()
    {
        bool available = Vm is { IsDarkroomWorkflow: true, IsDevelopOpen: true, HasImage: true }
            && DarkroomWorkspace.IsVisible && !_contactsOpen;
        if (!available || Vm?.HasAnyDarkroomFloatingWindow != true) _proofWindow?.Close();
        // Pause proofing in place. Collapsing its auto-sized row would change the zoomed viewport.
        bool paused = DustToolbar.IsVisible || IsCropPanelOpen;
        ProofingContent.IsEnabled = DarkroomProofSplitter.IsEnabled = !paused;
        ProofingDock.IsVisible = available && _proofWindow == null && (!paused || ProofingDock.IsVisible);
        _suspension.SyncProof(Vm);
        DarkroomCarrierBar.IsVisible = DarkroomWorkspace.IsVisible && Vm is { IsDarkroomWorkflow: true, IsDevelopOpen: true };
        SizeProofingDock();
    }

    private void UpdatePaperEaselSummary(MainViewModel vm)
    {
        string aspect = vm.DarkroomPaperAspect != DarkroomPaperAspect.Original &&
            DarkroomPaperAspectCombo.SelectedItem is ComboBoxItem { Content: string ratio } ? ratio : Loc.T("原比例");
        if (vm.DarkroomPaperPortrait && aspect.Split(':') is [var w, var h]) aspect = $"{h}:{w}";
        string angle = Math.Abs(vm.Rotation) >= .05 ? $" · {DarkroomRotationReadoutBtn.Content}" : "";
        string border = $"{vm.DarkroomBorderPercent}%";
        if (angle.Length == 0) border += " " + Loc.T("白边");
        string blades = vm.ShowEaselBlades ? " · " + Loc.T("尺框") : "";
        DarkroomPaperEaselSummary.Text = $"{aspect}{angle} · {border}{blades}";
    }

    private bool? _compactProofing;

    private void OnCompactProofingClick(object? sender, RoutedEventArgs e)
    {
        _compactProofing = CompactProofingBtn.IsChecked;
        Settings.Current.DarkroomProofHeight = null;
        Settings.Save();
        SizeProofingDock();
    }

    private void SizeProofingDock()
    {
        bool compact = _compactProofing ?? (Bounds.Height > 0 ? Bounds.Height : Height) <= 820;
        CompactProofingBtn.IsVisible = _proofWindow == null;
        CompactProofingBtn.IsChecked = compact;
        CompactProofingBtn.Content = compact ? Loc.T("紧凑") : Loc.T("标准");
        DarkroomProofSplitter.IsVisible = ProofingDock.IsVisible && ProofingBody.IsVisible;
        double preferred = Settings.Current.DarkroomProofHeight ?? (compact ? 144 : 206);
        double room = DarkroomStageHost.Bounds.Height - PreviewToolbar.Height - DarkroomStageHost.RowDefinitions[1].ActualHeight
            - DarkroomProofSplitter.Height - ProofingBar.Height - 240;
        ProofingBody.Height = _proofWindow == null
            ? Math.Min(preferred, Math.Max(0, room))
            : Math.Max(0, _proofWindow.ClientSize.Height - 30);
        var host = ProofingContent.Bounds.Width >= 900 ? WideProofOptions : CompactProofOptions;
        WorkspaceControlHost.Transfer(ProofOptions, host);
    }

    private void OnDetachProof(object? sender, RoutedEventArgs e)
    {
        if (_proofWindow != null || Vm is not { HasAnyDarkroomFloatingWindow: true } vm) return;
        var window = new Window
        {
            Title = Loc.T("相纸放印"), Width = 900, Height = 340, MinWidth = 520, MinHeight = 240,
            DataContext = vm, RequestedThemeVariant = ActualThemeVariant
        };
        _proofWindow = window;
        ProofingDock.Child = null;
        DarkroomProofSplitter.IsVisible = ProofingDock.IsVisible = DetachProof.IsVisible = false;
        window.Content = ProofingContent;
        _suspension.SyncProof(vm);
        window.AddHandler(KeyDownEvent, (_, key) => HandleDarkroomKey(key), RoutingStrategies.Tunnel);
        window.SizeChanged += (_, _) => SizeProofingDock();
        window.Closed += (_, _) =>
        {
            _proofWindow = null;
            window.Content = null;
            ProofingDock.Child = ProofingContent;
            DetachProof.IsVisible = true;
            UpdateProofingDock();
        };
        window.Show(this);
    }

    private ContactSheetMetrics _sheet;
    private int _contactFocus;
    private KeyModifiers _contactModifiers;

    private void OnToggleContactSheet(object? sender, RoutedEventArgs e)
    {
        if (_contactsOpen && !_contactsClosing) CloseContactSheet();
        else OpenContactSheet();
    }

    private void UpdateContactTheme() => ContactSheetLayer.Classes.Set("day", ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light);

    private void OnContactMode(object? sender, RoutedEventArgs e) => SetContactMode(sender == ContactSheetPositiveModeBtn);

    private void SetContactMode(bool positive)
    {
        ContactSheetNegativeModeBtn.IsChecked = !positive;
        ContactSheetPositiveModeBtn.IsChecked = positive;
        ContactSheetLayer.Classes.Set("proof", positive);
    }

    private RollFrame? _hoveredContact;
    private double _contactWheelDelta;
    private ulong? _contactWheelTime;

    private void OpenContactSheet()
    {
        if (Vm is not { IsDarkroomWorkflow: true, IsDevelopOpen: true, IsFilmCalibrationOpen: false } vm ||
            DustToolbar.IsVisible || IsCropPanelOpen || (_contactsOpen && !_contactsClosing)) return;
        int generation = ++_contactsTransitionGeneration;
        _contactsTransitioning = _contactsOpen = true;
        _contactsClosing = false;
        UpdateManagedOverlay();
        DarkroomCarrierButton.IsChecked = true;
        SetContactMode(false);
        UpdateWorkspaceLayout();
        _contactFocus = vm.CurrentFrame is { } frame ? vm.Frames.IndexOf(frame) : 0;
        LayoutContacts();
        if (!ContactSheetLayer.IsVisible) ContactSheetLayer.Opacity = 0;
        ContactLightTable.IsHitTestVisible = true;
        ContactSheetLayer.IsVisible = true;
        _ = FadeContactsAsync(generation, 1, 140);
    }

    private void OnCloseContactSheet(object? sender, RoutedEventArgs e) => CloseContactSheet();

    private void CloseContactSheet()
    {
        if (!_contactsOpen || _contactsClosing) return;
        int generation = ++_contactsTransitionGeneration;
        _contactsTransitioning = _contactsClosing = true;
        UpdateManagedOverlay();
        ContactLightTable.IsHitTestVisible = false;
        _ = FadeContactsAsync(generation, 0, 120);
    }

    private async Task FadeContactsAsync(int generation, double target, int duration)
    {
        double from = ContactSheetLayer.Opacity;
        var elapsed = Stopwatch.StartNew();
        if (!MotionPreferences.IsReducedMotionEnabled())
        {
            while (elapsed.ElapsedMilliseconds < duration)
            {
                await Task.Delay(15);
                if (generation != _contactsTransitionGeneration) return;
                ContactSheetLayer.Opacity = from + (target - from) * Math.Min(1, elapsed.Elapsed.TotalMilliseconds / duration);
            }
        }
        if (generation != _contactsTransitionGeneration) return;
        ContactSheetLayer.Opacity = target;
        if (_contactsClosing)
        {
            HideContacts();
            UpdateWorkspaceLayout();
            DarkroomCarrierButton.Focus();
        }
        if (generation != _contactsTransitionGeneration) return;
        _contactsTransitioning = false;
        UpdateManagedOverlay();
    }

    private void HideContacts()
    {
        ContactSheetLayer.IsVisible = false;
        ContactSheetGrid.ItemsSource = null;
        _hoveredContact = null;
        _contactWheelTime = null;
        _contactWheelDelta = 0;
        _contactsClosing = _contactsOpen = false;
        _contactModifiers = KeyModifiers.None;
        DarkroomCarrierButton.IsChecked = false;
    }

    private void CancelContactsTransition()
    {
        if (!_contactsOpen && !_contactsTransitioning) return;
        ++_contactsTransitionGeneration;
        HideContacts();
        _contactsTransitioning = false;
        UpdateManagedOverlay();
    }

    private void LayoutContacts()
    {
        if (!_contactsOpen || _contactsClosing || Vm is not { } vm) return;
        var bounds = WorkspaceGrid.Bounds;
        double cardW = Math.Clamp(Math.Round(bounds.Width * .78), Math.Min(Math.Max(320, bounds.Width - 40), 640), 1040);
        double cardH = Math.Clamp(Math.Round(bounds.Height * .76), Math.Min(Math.Max(280, bounds.Height - 40), 440), 700);
        ContactLightTable.Width = cardW;
        ContactLightTable.Height = cardH;
        int count = vm.Frames.Count;
        _contactFocus = Math.Clamp(_contactFocus, 0, Math.Max(0, count - 1));
        var metrics = ContactSheetLayout.Compute(cardW, cardH, count);
        int page = ContactSheetLayout.PageForFrame(_contactFocus, metrics.PageSize);
        _sheet = page == 0 ? metrics : ContactSheetLayout.Compute(cardW, cardH, count, page);
        // Each cell contributes half the gutter on all sides, including the outside edges.
        ContactSheetGrid.Width = _sheet.Columns * (_sheet.CellWidth + ContactSheetLayout.CellGap);
        ContactSheetGrid.Height = _sheet.GridHeight + ContactSheetLayout.CellGap;
        if (ContactSheetGrid.ItemsPanelRoot is UniformGrid panel) ConfigureContactPanel(panel);
        _hoveredContact = null;
        UpdateContactTitle();
        ContactPrevPage.IsVisible = ContactNextPage.IsVisible = _sheet.PageCount > 1;
        ContactSheetRange.Text = count == 0 ? "" : $"· #{_sheet.StartIndex + 1:D2}–#{_sheet.StartIndex + _sheet.VisibleCount:D2}";
        ContactSheetPageText.Text = $"{page + 1} / {_sheet.PageCount}";
        ContactPrevPage.IsEnabled = page > 0;
        ContactNextPage.IsEnabled = page + 1 < _sheet.PageCount;
        var frames = vm.Frames.Skip(_sheet.StartIndex).Take(_sheet.VisibleCount).ToArray();
        foreach (var item in frames) item.IsInCarrier = item == vm.CurrentFrame;
        ContactSheetGrid.ItemsSource = frames;
        Dispatcher.UIThread.Post(FocusContact, DispatcherPriority.Loaded);
    }

    private void UpdateContactTitle()
    {
        if (!_contactsOpen || _contactsClosing || Vm is not { } vm) return;
        int current = vm.CurrentFrame is { } frame ? vm.Frames.IndexOf(frame) + 1 : 0;
        string number = current.ToString("00", CultureInfo.InvariantCulture);
        ContactSheetHeaderTitle.Text = Loc.F($"整卷 {vm.Frames.Count} 帧 · 已装片 #{number}") + " · " + Loc.F($"已选 {vm.SelectedFrameCount} 帧");
        UpdateContactStatus();
    }

    private void UpdateContactStatus()
    {
        if (Vm is not { } vm || (uint)_contactFocus >= vm.Frames.Count)
        {
            ContactFrameStatus.Text = "";
            return;
        }
        var frame = _hoveredContact ?? vm.Frames[_contactFocus];
        string status = $"#{vm.Frames.IndexOf(frame) + 1:D2} / {vm.Frames.Count}";
        if (frame == vm.CurrentFrame) status += " · " + Loc.T("已装片");
        if (frame.HasFrameOverride) status += " · " + Loc.T("独立覆写");
        if (frame.IsSelected) status += " · " + Loc.T("已选");
        ContactFrameStatus.Text = status;
    }

    private void OnContactEnter(object? sender, PointerEventArgs e)
    {
        if (sender is not Button { DataContext: RollFrame frame }) return;
        _hoveredContact = frame;
        UpdateContactStatus();
    }

    private void OnContactExit(object? sender, PointerEventArgs e)
    {
        if (sender is not Button { DataContext: RollFrame frame } || _hoveredContact != frame) return;
        _hoveredContact = null;
        UpdateContactStatus();
    }

    private void OnContactPanelLoaded(object? sender, RoutedEventArgs e) => ConfigureContactPanel((UniformGrid)sender!);

    private void ConfigureContactPanel(UniformGrid panel)
    {
        panel.Columns = _sheet.Columns;
        panel.Rows = _sheet.Rows;
    }

    private void FocusContact()
    {
        if (!_contactsOpen || _contactsClosing || _sheet.VisibleCount == 0) return;
        ContactSheetGrid.ContainerFromIndex(_contactFocus - _sheet.StartIndex)?.GetVisualDescendants()
            .OfType<Button>().FirstOrDefault(b => b.Classes.Contains("contactTile"))?.Focus(NavigationMethod.Directional);
    }

    private void OnContactFocus(object? sender, GotFocusEventArgs e)
    {
        if (sender is Button { DataContext: RollFrame frame } && Vm is { } vm)
        {
            _contactFocus = vm.Frames.IndexOf(frame);
            _hoveredContact = null;
            UpdateContactStatus();
        }
    }

    private void OnContactPage(object? sender, RoutedEventArgs e) => TurnContactPage(sender == ContactNextPage ? 1 : -1);

    private void OnContactWheel(object? sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (_contactsClosing || _sheet.PageCount <= 1 || e.Delta.Y == 0) return;
        // Use input time so a queued trackpad burst stays a single gesture even when the
        // new page takes longer to render. Synthetic events may have no timestamp.
        ulong now = e.Timestamp != 0 ? e.Timestamp : (ulong)Environment.TickCount64;
        if (_contactWheelTime is { } last && unchecked(now - last) < 120) return;
        if (Math.Sign(_contactWheelDelta) != Math.Sign(e.Delta.Y)) _contactWheelDelta = 0;
        _contactWheelDelta += e.Delta.Y;
        if (Math.Abs(_contactWheelDelta) < 1) return;
        int direction = -Math.Sign(_contactWheelDelta);
        _contactWheelDelta = 0;
        _contactWheelTime = now;
        TurnContactPage(direction);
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
        if (_contactsClosing) return e.Handled = true;
        if (e.Key == Key.Escape) CloseContactSheet();
        else if (e.Source is Visual source && source != this && source != ContactSheetLayer &&
                 !source.GetVisualAncestors().Contains(ContactSheetLayer)) return false;
        else if (e.Key is Key.PageUp or Key.PageDown) TurnContactPage(e.Key == Key.PageUp ? -1 : 1);
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && vm.Frames.Count > 0)
        {
            // Window-sourced shortcuts are also used by the workbench command router.
            if (e.Source is Visual target && target != this && target != ContactSheetGrid &&
                !target.GetVisualAncestors().Contains(ContactSheetGrid)) return false;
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
        if (_contactsClosing || Vm is not { } vm) return;
        CloseContactSheet();
        if (vm.CurrentFrame == frame) DarkroomEnlargerRig.TriggerCarrierSlide();
        vm.FilmstripSelection.SelectSingle(frame);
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

    private void OnCarrierCheck(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && ((sender as CheckBox)?.DataContext as RollFrame ?? vm.CurrentFrame) is { } frame)
            vm.FilmstripSelection.ToggleCheck(frame);
        e.Handled = true;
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
        EnlargerStepMinusFull.IsEnabled = EnlargerStepMinusHalf.IsEnabled =
            EnlargerStepMinus.IsEnabled = EnlargerStepMinusSixth.IsEnabled = vm.EnlargerExposureStops > -4 + 1e-12;
        EnlargerStepPlusFull.IsEnabled = EnlargerStepPlusHalf.IsEnabled =
            EnlargerStepPlus.IsEnabled = EnlargerStepPlusSixth.IsEnabled = vm.EnlargerExposureStops < 4 - 1e-12;
        foreach (var radio in ToningButtons.Children.OfType<RadioButton>())
            radio.IsChecked = ToolValue(radio) == vm.DarkroomBwToningIndex;
    }

    private void BindFilterStep(Button button, char filter, int direction)
    {
        // Click itself carries no modifiers. Capture Shift before the button handles the press.
        bool shift = false;
        button.AddHandler(PointerPressedEvent, (_, e) => shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        button.AddHandler(KeyDownEvent, (_, e) => shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        button.Click += (_, _) =>
        {
            Vm?.StepFilter(filter, direction * (shift ? 5 : 1));
            shift = false;
        };
    }

    private void OnDarkroomHeadClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { IsDarkroomColorPaper: true } vm)
            vm.EnlargerHeadMode = sender == DarkroomHeadRgbBtn ? DarkroomHeadMode.AdditiveRgb : DarkroomHeadMode.SubtractiveYmc;
    }

    private void OnTimerSecondsFocus(object? sender, GotFocusEventArgs e)
    {
        TimerSecondsInput.Text = Vm?.EnlargerTimerSeconds.ToString("0.############", CultureInfo.InvariantCulture);
        TimerSecondsInput.SelectAll();
    }

    private void OnTimerSecondsBlur(object? sender, RoutedEventArgs e) => TimerSecondsInput.Text = null;

    private void OnTimerSecondsKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Enter)
        {
            string? text = TimerSecondsInput.Text;
            if ((!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double seconds) &&
                 !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) || !double.IsFinite(seconds))
            {
                TimerSecondsInput.SelectAll();
                return;
            }
            Vm?.SetTimerSeconds(seconds);
        }
        FocusManager?.ClearFocus();
    }

    private void OnPaperAppearance(object? sender, RoutedEventArgs e) =>
        Vm?.SetPaperAppearance(sender == DisplayBalancedPaper);

    private void OnBwToning(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.DarkroomBwToningIndex = (int)ToolValue(sender);
    }

    private void OnStepEnlargerStops(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not Button { IsEnabled: true }) return;
        vm.StepEnlargerStops(ToolValue(sender));
    }

    private void OnResetExposure(object? sender, RoutedEventArgs e)
    {
        Vm?.ResetTimer();
    }

    private double _lastExposure;
    private void StopExposurePulse()
    {
        _timerPulse.Stop();
        TimerWellBorder.Classes.Remove("pulse");
    }

    private void PulseExposure(double value)
    {
        if (value == _lastExposure) return;
        _lastExposure = value;
        if (!DarkroomWorkspace.IsVisible || MotionPreferences.IsReducedMotionEnabled()) return;
        _timerPulse.Stop();
        TimerWellBorder.Classes.Set("pulse", true);
        _timerPulse.Start();
    }

    private void OnResetDarkroomFinishing(object? sender, RoutedEventArgs e) => Vm?.ResetDarkroomFinishing();
    private void OnResetDarkroomEnlarger(object? sender, RoutedEventArgs e) => Vm?.ResetDarkroomEnlarger();
    private void OnGradeClick(object? sender, RoutedEventArgs e) => Vm?.SelectGradeStripGrade(ToolValue(sender));
    private void OnMeterStart(object? sender, RoutedEventArgs e)
    {
        Vm?.StartMeter();
        if (Vm?.MeterState == MainViewModel.MeterStep.Grey)
            EnterMode(SampleMode.MeterGrey, Vm.MeterConclusion, false);
    }

    private void OnMeterCancel(object? sender, RoutedEventArgs e)
    {
        if (_mode is SampleMode.MeterGrey or SampleMode.MeterShadow) ExitMode();
        Vm?.CancelMeter();
    }

    private void OnReselectMeterShadow(object? sender, RoutedEventArgs e)
    {
        Vm?.ReselectMeterShadow();
        if (Vm?.MeterState == MainViewModel.MeterStep.Shadow)
            EnterMode(SampleMode.MeterShadow, Vm.MeterReport, false);
    }

    private void OnMeterApply(object? sender, RoutedEventArgs e) => Vm?.ApplyMeter();

    private void OnSampleDarkroomGreyClick(object? sender, RoutedEventArgs e) => ToggleSampling(sender, SampleMode.DisplayNeutral,
        Loc.T("框选灰条或中性区域以调整滤色。Esc 取消。"), useNegative: false);
    private async void OnAutoDarkroomFilterClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (!vm.IsDeepWbInstalled) { OnInstallDeepWbClick(sender, e); return; }
        await vm.AutoDarkroomFilterAiAsync();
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
    private void OnStripMode(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.TestStripSameRoiMode = sender is Button { Tag: "same" };
    }
    private void OnCloseTool(object? sender, RoutedEventArgs e) => Vm?.CloseAllDarkroomFloatingWindows();
}
