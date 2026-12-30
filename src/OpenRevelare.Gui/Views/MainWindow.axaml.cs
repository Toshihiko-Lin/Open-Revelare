using System.Diagnostics;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Controls;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow : Window
{
    private readonly ExitSaveWorkflow _exitSave = new();
    private readonly UpdateWorkflow<Updater.UpdateInfo> _updateWorkflow;

    private enum AutoCalibrationMode { RollShared, CurrentFrame, RollPerFrame }

    private AutoCalibrationMode _autoCalibrationMode = AutoCalibrationMode.RollShared;

    private bool _rollProgressPlacementQueued;
    private void UpdateRollProgressPlacement()
    {
        if (_rollProgressPlacementQueued) return;
        _rollProgressPlacementQueued = true;
        // Wait until a mode/size change has laid out the active content pane.
        Dispatcher.UIThread.Post(() =>
        {
            _rollProgressPlacementQueued = false;
            Control target = Vm?.IsLibraryMode == true ? Library : PreviewViewport;
            var origin = target.TranslatePoint(default, RollProgressOverlay) ?? default;
            double visibleWidth = Math.Max(0, Math.Min(target.Bounds.Width, RollProgressOverlay.Bounds.Width - origin.X));
            double cardWidth = RollProgressCardWidth(visibleWidth);
            RollProgressCard.Width = cardWidth;
            RollProgressHost.Width = cardWidth;
            bool visible = IsVisible && target.IsVisible && visibleWidth > 36 && Vm?.ShowRollProgressBanner == true;
            bool entering = visible && !RollProgressHost.IsVisible;
            RollProgressHost.IsVisible = visible;
            if (!visible) return;

            RollProgressHost.Measure(new Size(cardWidth, double.PositiveInfinity));
            double cardHeight = RollProgressHost.DesiredSize.Height;
            Canvas.SetLeft(RollProgressHost, origin.X + Math.Max(16, visibleWidth - cardWidth - 16));
            Canvas.SetTop(RollProgressHost, origin.Y + Math.Max(16, target.Bounds.Height - cardHeight - 16));
            RollProgressHost.EnsureAboveNativePreview();
            if (entering && !MotionPreferences.IsReducedMotionEnabled())
            {
                RollProgressCard.Transitions = null;
                RollProgressCard.Opacity = 0;
                RollProgressCard.Transitions = new Transitions
                {
                    new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) }
                };
                RollProgressCard.Opacity = 1;
            }
        }, DispatcherPriority.Background);
    }

    internal static double RollProgressCardWidth(double paneWidth)
        => Math.Min(360, Math.Max(1, paneWidth - 32));

    private void OnCancelLongTaskClick(object? sender, RoutedEventArgs e) => Vm?.CancelLongTask();

    private void OnSliderInteractionStarted(object? sender, RoutedEventArgs e)
    {
        Vm?.BeginInteractive();
        e.Handled = true;
    }

    private void OnSliderInteractionEnded(object? sender, RoutedEventArgs e)
    {
        Vm?.EndInteractive();
        e.Handled = true;
    }

    private void ApplyScopeHeight()
    {
        if (GradingConsole.IsVisible)
        {
            ScopePlotHost.Height = Math.Max(1, CinemaScopes.Bounds.Height - 84);
            return;
        }
        var settings = Settings.Current;
        double fallback = Vm switch
        {
            { IsFilmCalibrationOpen: true } => (Bounds.Height > 0 ? Bounds.Height : Height) < 760 ? 112 : 128,
            { IsCinemaDiWorkflow: true } => 156,
            { IsDarkroomWorkflow: true } => 96,
            _ => 112,
        };
        double height = settings.ScopeResized || (Vm?.IsFilmCalibrationOpen != true && settings.ScopeHeight != ScopeSizing.DefaultHeight)
            ? ScopeSizing.Clamp(settings.ScopeHeight) : fallback;
        ScopePlotHost.Height = Math.Min(height, ScopeSizing.MaxHeightForWorkspace(InspectorWorkspace.Bounds.Height));
    }

    private readonly WorkbenchSuspensionController _suspension;

    public MainWindow()
    {
        _updateWorkflow = new(_exitSave);
        _dustTraining = new(DustTrainingStore.CurrentDir, DustDraftWorkspaceUsers,
            () => Math.Max(1, Settings.Current.DustTrainingBudgetGb) * (1L << 30),
            () => Settings.Current.DustTrainingRetentionEnabled, UpdateDustToolbar,
            status => { if (Vm is { } vm) vm.StatusText = status; });
        InitializeComponent();
        _suspension = new(this);
        _dustPalette = new(this, DustFloatingPalette, DustPaletteHeader, DustPaletteBody, DustDockHeader, DustPaletteCollapseBtn);
        _cropPalette = new(this, CropFloatingPalette, CropPaletteHeader, CropPaletteBody, CropDockHeader, CropPaletteCollapseBtn);
        InitializeToolPalettes();
        FinishingColourSection.PropertyChanged += TrackStandardSection;
        WorkflowCurves.PropertyChanged += TrackStandardSection;
        AddHandler(KeyUpEvent, OnCompareKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => EndCompareKey(cancel: true);
        SetupPaneGrips();
        SetupCinema();
        SetupDarkroom();
        _manualDust = new(this, UpdatePatchLayout, QueueDustPresentation);
        ApplyScopeHeight();
        InspectorWorkspace.SizeChanged += (_, _) => ApplyScopeHeight();
        ScopeCollapseBtn.IsCheckedChanged += (_, _) => ApplyScopeHeight();
        PanelScroll.ScrollChanged += (_, e) =>
        {
            if (e.ViewportDelta != default) UpdateStandardSections();
        };
        foreach (var control in new Control[] { FinishingToneSection, WhiteBalanceSection, StandardContextStrip })
            control.SizeChanged += (_, _) => UpdateStandardSections();
        SyncQuickPreferenceControls();
        SyncAutoCalibrationModeUi();
        Loc.Changed += SyncAutoCalibrationModeUi;
        SetUpDropImport();
        SizeChanged += (_, e) =>
        {
            UpdateWorkspaceLayout();
            UpdateRollProgressPlacement();
            if ((e.PreviousSize.Height < 760) != (e.NewSize.Height < 760) && Vm?.IsFilmCalibrationOpen == true)
                ApplyScopeHeight();
        };
        PreviewToolsScroll.SizeChanged += (_, _) => UpdateCalibrationPreviewTools();
        PreviewWorkspace.SizeChanged += (_, _) =>
        {
            PreviewWorkspace.Classes.Set("compactTools", PreviewWorkspace.Bounds.Width < 580);
            Banner.MaxWidth = Math.Max(160, PreviewWorkspace.Bounds.Width - 40);
            BannerText.MaxWidth = Math.Max(80, Banner.MaxWidth - 26);
        };
        UpdateWorkspaceLayout();
        PreviewViewport.SizeChanged += (_, _) => UpdateRollProgressPlacement();
        RollProgressHost.SizeChanged += (_, _) => UpdateRollProgressPlacement();
        RollProgressOverlay.SizeChanged += (_, _) => UpdateRollProgressPlacement();
        WorkspaceScroll.ScrollChanged += (_, _) => UpdateRollProgressPlacement();
        Library.SizeChanged += (_, _) => UpdateRollProgressPlacement();
        Opened += (_, _) =>
        {
            // Some platforms first report a provisional client size before applying Width.
            _measuredWorkspaceTier = WorkspaceTier(double.IsNaN(Width) ? Bounds.Width : Width, null);
            UpdateRollProgressPlacement();
        };
        Library.OpenRequested += OnLibraryOpenRequested;
        Library.NewRollRequested += ImportNewRollAsync;
        Library.OpenProjectRequested += OnOpenProjectClick;
        Curves.CurvesChanged += (_, _) => PushCurves();
        Curves.PreserveHueChanged += (_, _) => PushCurves();
        // "More below" hints for the right-hand panel: the fixed block under the tabs takes
        // height away from them, so both the open tab and the block itself can have controls
        // hidden past the fold without any obvious sign.
        // One scroller for the whole panel now, so one thing to watch.
        WireMoreBelowHint(PanelScroll, TabsMoreHint);
        ActualThemeVariantChanged += (_, _) =>
        {
            if (_dustWindow != null) _dustWindow.RequestedThemeVariant = ActualThemeVariant;
            if (_cropWindow != null) _cropWindow.RequestedThemeVariant = ActualThemeVariant;
            UpdateWorkbench();
            QueueWindowsPresentation();
        };
        Loc.Changed += UpdateWorkbench;
        Loc.Changed += UpdateNoticeStrip;
        SyncShortcuts.AddHandler(Button.ClickEvent, (_, _) => SyncControllerButton.Flyout?.Hide());
        PanelTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source != PanelTabs) return;
            SyncInspector();
            PanelScroll.Offset = default;
            Dispatcher.UIThread.Post(() => TabsMoreHint.IsVisible = HasMoreBelow(PanelScroll));
        };
        // Popup sliders wire these same handlers directly because their events route in the popup.
        AddHandler(SliderRow.InteractionStartedEvent, OnSliderInteractionStarted);
        AddHandler(SliderRow.InteractionEndedEvent, OnSliderInteractionEnded);
        Curves.InteractionStarted += (_, _) => Vm?.BeginInteractive();
        Curves.InteractionEnded += (_, _) => Vm?.EndInteractive();
        MoreNoticesButton.Flyout = new Flyout { Content = _overflowNotices, Placement = PlacementMode.BottomEdgeAlignedRight };
        Action? detachModel = null;
        Closed += (_, _) => detachModel?.Invoke();
        DataContextChanged += (_, _) =>
        {
            detachModel?.Invoke();
            detachModel = null;
            _suspension.SyncSmartActions(Vm);
            if (_dustWindow != null) _dustWindow.DataContext = Vm;
            if (_cropWindow != null) _cropWindow.DataContext = Vm;
            if (_proofWindow != null) _proofWindow.DataContext = Vm;
            SyncLoupe();
            UpdateNoticeStrip();
            UpdateWorkspaceLayout();
            UpdateCinemaNodeThumbnails(Vm);
            if (DataContext is MainViewModel vm)
            {
                UpdateDiNodes(vm);
                // The engine behind PresentationColorManagement is Lazy ON PURPOSE, and this
                // line is what defeated it: touching it here constructed LittleCMS during window
                // construction, so a missing, quarantined or SHA-mismatched lcms2 threw out of
                // OnFrameworkInitializationCompleted — an unhandled exception with no window, no
                // message and no exit code the user could act on. "双击了没反应".
                //
                // Nothing is added to the UI to explain it. The app now simply starts: the Windows
                // presenter stays unavailable and the managed ColorManagedImage path draws
                // instead (the same fallback an unsupported display already uses), and the first
                // ManagedV2 render reports the real reason through the status bar it already has.
                // LegacyV1 projects never touch the CMM at all and keep working entirely.
                if (ActivePreview is { } preview)
                {
                    try
                    {
                        preview.ConfigureColorManagement(vm.PresentationColorManagement);
                    }
                    catch (OpenRevelare.ColorManagement.ColorManagementException ex)
                    {
                        vm.StatusText = Loc.T("色彩引擎不可用，预览已回退：") + ex.Message;
                    }
                }
                async Task<bool> ConfirmDownload()
                {
                    bool accepted = false;
                    vm.PreferDeepWbMirror = false;
                    await new InfoDialog(Loc.T("安装可选 Deep-WB 模型"),
                        Loc.T("智能色偏修正需要另行下载 Deep-WB 模型（约 17.5 MB），由 Mahmoud Afifi 等人提供，采用 CC BY-NC-SA 4.0 许可，仅限非商业用途。下载来源：本项目 GitHub 仓库；失败时自动尝试 Gitee 国内镜像。模型保存在用户数据目录，升级后保留。")
                        + "\nhttps://creativecommons.org/licenses/by-nc-sa/4.0/\n\n" + OpenRevelare.DeepWb.Onnx.DeepWbModel.InstalledPath)
                        .WithAction(Loc.T("同意许可并下载安装"), Loc.T("取消"), () => accepted = true, isDefault: false)
                        .WithSecondaryAction(Loc.T("同意许可并从国内镜像下载"), () =>
                        {
                            vm.PreferDeepWbMirror = true;
                            accepted = true;
                        })
                        .ShowDialog(this);
                    return accepted;
                }
                async Task<bool> ConfirmRelink(int count)
                {
                    bool accepted = false;
                    await new InfoDialog(Loc.T("确认旧工程原片"),
                        Loc.F($"这份旧工程有 {count} 个同名文件没有内容指纹，无法验证是不是原来的照片。请确认目录正确后再继续。"))
                        .WithAction(Loc.T("确认使用这些文件"), Loc.T("取消"), () => accepted = true, isDefault: false)
                        .ShowDialog(this);
                    return accepted;
                }
                vm.AskRelinkFolder = AskRelinkFolderAsync;
                vm.ConfirmDeepWbDownload = ConfirmDownload;
                vm.ConfirmUnverifiedRelink = ConfirmRelink;
                vm.PickLutFileAsync = PickPrintLutFileAsync;
                vm.UiBatchCompleted += BatchCompleted;
                vm.PropertyChanging += Changing;
                vm.PropertyChanged += Changed;
                vm.Frames.CollectionChanged += FramesChanged;
                vm.FrameParamsLoaded += ParamsLoaded;
                vm.RollImported += OnRollImported;
                detachModel = () =>
                {
                    vm.UiBatchCompleted -= BatchCompleted;
                    vm.PropertyChanging -= Changing;
                    vm.PropertyChanged -= Changed;
                    vm.Frames.CollectionChanged -= FramesChanged;
                    vm.FrameParamsLoaded -= ParamsLoaded;
                    vm.RollImported -= OnRollImported;
                    ClearNativeMenuBindings();
                    vm.SetCinemaNodePreviewsVisible(false);
                    if (vm.AskRelinkFolder == AskRelinkFolderAsync) vm.AskRelinkFolder = null;
                    if (vm.PickLutFileAsync == PickPrintLutFileAsync) vm.PickLutFileAsync = null;
                    if (vm.ConfirmDeepWbDownload == ConfirmDownload) vm.ConfirmDeepWbDownload = null;
                    if (vm.ConfirmUnverifiedRelink == ConfirmRelink) vm.ConfirmUnverifiedRelink = null;
                };

                void BatchCompleted()
                {
                    if (Vm != vm) return;
                    if (_workbenchPending) UpdateWorkbench();
                    if (_easelPending) UpdateEasel();
                }
                void Changing(object? sender, PropertyChangingEventArgs args)
                {
                    // Finish an in-progress stroke while the outgoing preview still supplies its geometry.
                    if (args.PropertyName == nameof(MainViewModel.CurrentFrame) &&
                        !vm.IsReorderingFrames && _dustStrokeSamples.Count > 0)
                        EndOverlayGesture();
                }
                void Changed(object? sender, PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(MainViewModel.IsMeterActive)) UpdateMeterBench();
                    if (args.PropertyName is nameof(MainViewModel.HasImage) or nameof(MainViewModel.HasLongTask))
                        _suspension.SyncSmartActions(Vm);
                    if (args.PropertyName is nameof(MainViewModel.IsLibraryMode) or nameof(MainViewModel.HasImage)
                        or nameof(MainViewModel.RenderWorkflow)) SyncLoupe();
                    if (args.PropertyName is nameof(MainViewModel.HasAnyDarkroomFloatingWindow) or nameof(MainViewModel.HasImage))
                        UpdateProofingDock();
                    if (args.PropertyName == nameof(MainViewModel.IsDustReviewActive)) UpdateManagedOverlay();
                    if (args.PropertyName == nameof(MainViewModel.SelectedFrameCount)) UpdateContactTitle();
                    if (args.PropertyName == nameof(MainViewModel.EnlargerExposureStops)) PulseExposure(vm.EnlargerExposureStops);
                    if (args.PropertyName == nameof(MainViewModel.CurrentFrame))
                    {
                        FinishComposition(false);
                        StopShutter();
                        if (DarkroomWorkspace.IsVisible)
                        {
                            CarrierStack.Refresh(advance: true);
                            DarkroomEnlargerRig.TriggerCarrierSlide();
                        }
                    }
                    if (args.PropertyName is nameof(MainViewModel.ShowEaselBlades) or nameof(MainViewModel.DarkroomBorderPercent)
                        or nameof(MainViewModel.Rotation) or nameof(MainViewModel.IsDarkroomRotationEditing)
                        or nameof(MainViewModel.DarkroomOpticalMagnification) or nameof(MainViewModel.EnlargerHeadMode)
                        or nameof(MainViewModel.CropFrameSize)
                        or nameof(MainViewModel.CurrentFrame) or nameof(MainViewModel.ObservationMode) or nameof(MainViewModel.IsDarkroomWorkflow)
                        or nameof(MainViewModel.ActiveWorkbenchView) or nameof(MainViewModel.HasImage) or nameof(MainViewModel.CurrentOutputSpace)
                        or nameof(MainViewModel.DarkroomPaperBaseDisplayRgb)) UpdateEasel();
                    if (args.PropertyName == nameof(MainViewModel.ActiveDarkroomPaperName)) UpdateOutputToolbar();
                    if (args.PropertyName is nameof(MainViewModel.EnlargerExposureStops) or nameof(MainViewModel.DarkroomBwToningIndex))
                        UpdateEnlargerControls(vm);
                    if (args.PropertyName == nameof(MainViewModel.CurrentFrame) && _contactsOpen) LayoutContacts();
                    if (args.PropertyName == nameof(MainViewModel.DarkroomPaperGrade))
                        UpdateGradeButtons(vm);
                    if (DustToolbar.IsVisible && args.PropertyName == nameof(MainViewModel.DustSpotCount))
                        _manualDust.SpotsChanged();
                    if (DustToolbar.IsVisible && args.PropertyName is nameof(MainViewModel.PreviewScene) or nameof(MainViewModel.Patch))
                        _manualDust.UpdateDetail();
                    if (args.PropertyName == nameof(MainViewModel.ActiveWorkbenchView) && _mode != SampleMode.None) ExitMode();
                    if (args.PropertyName == nameof(MainViewModel.RenderWorkflow) && IsCropPanelOpen &&
                        (_mode == SampleMode.DarkroomCrop) != vm.IsDarkroomWorkflow) ExitMode();
                    if (args.PropertyName is nameof(MainViewModel.HasImage) or nameof(MainViewModel.ActiveWorkbenchView)
                        or nameof(MainViewModel.CanChooseRenderWorkflow) or nameof(MainViewModel.IsCinemaDiWorkflow)
                        or nameof(MainViewModel.RenderWorkflow) or nameof(MainViewModel.IsFilmCalibrationOpen)
                        or nameof(MainViewModel.ObservationMode) or nameof(MainViewModel.CalibrationLocked)
                        or nameof(MainViewModel.IsCurrentFrameCalibrationOverridden) or nameof(MainViewModel.CurrentFrame))
                        UpdateWorkbench();
                    if (args.PropertyName == nameof(MainViewModel.HasLutImport))
                    {
                        if (vm.HasLutImport)
                        {
                            vm.SelectedDiNode = 2;
                            SelectDiDeck(2);
                        }
                        UpdateFocusLutBar();
                        if (CinemaFocusViewerBtn.IsChecked == true) UpdateWorkspaceLayout();
                    }
                    if (args.PropertyName == nameof(MainViewModel.IsCinemaDiWorkflow)) UpdateFocusLutBar();
                    if (args.PropertyName == nameof(MainViewModel.SelectedDiNode)) SelectDiDeck(vm.SelectedDiNode);
                    if (args.PropertyName == nameof(MainViewModel.IsColourRoll) && TrimDeck.IsVisible)
                        LayoutTrimDeck(TrimScale.Bounds.Size);
                    if (args.PropertyName is nameof(MainViewModel.DiSignalStatusText) or nameof(MainViewModel.SelectedDiNode) or nameof(MainViewModel.Aces2Reference))
                        UpdateDiNodes(vm);
                    if (args.PropertyName == nameof(MainViewModel.CinemaNodePreviews)) UpdateCinemaNodeThumbnails(vm);
                    if (args.PropertyName == nameof(MainViewModel.IsCinemaDiWorkflow)
                        || args.PropertyName == nameof(MainViewModel.ShowStockCards)
                        || vm.IsCinemaDiWorkflow && (args.PropertyName == nameof(MainViewModel.LutCategories)
                        || args.PropertyName == nameof(MainViewModel.SelectedLutCategoryKey)
                        || args.PropertyName == nameof(MainViewModel.ShowLutCategories)))
                        UpdateLutCategories(vm);
                    if (args.PropertyName == nameof(MainViewModel.CinemaLutPreviews) ||
                        vm.IsCinemaDiWorkflow && (args.PropertyName == nameof(MainViewModel.PrintLutIndex)
                            || args.PropertyName == nameof(MainViewModel.CinemaStocks)
                            || args.PropertyName == nameof(MainViewModel.LutSearchQuery)
                            || args.PropertyName == nameof(MainViewModel.LutCategories)
                            || args.PropertyName == nameof(MainViewModel.SelectedLutCategoryKey)))
                        UpdateStockCards(vm);
                    if (args.PropertyName is nameof(MainViewModel.PrintLutIndex) or nameof(MainViewModel.CurrentFramePosition))
                        RefreshTimeline();
                    if (args.PropertyName is nameof(MainViewModel.IsOnboardingActive) or nameof(MainViewModel.OnboardingStep))
                        UpdateTour();
                    if (args.PropertyName == nameof(MainViewModel.Histogram))
                        Curves.SetHistogram(vm.Histogram);
                    else if (args.PropertyName == nameof(MainViewModel.PreviewImage))
                        OnPreviewBitmapChanged();
                    else if (args.PropertyName is nameof(MainViewModel.Patch) or
                             nameof(MainViewModel.ShowClipping) or
                             nameof(MainViewModel.ShowSprocketMask))
                        UpdatePatchLayout();
                    if (args.PropertyName is nameof(MainViewModel.HasProjectDependencyWarning)
                        or nameof(MainViewModel.ShowTiffInputNotice) or nameof(MainViewModel.ShowLegacyColorPipelineNotice))
                        UpdateNoticeStrip();
                    if (args.PropertyName is nameof(MainViewModel.IsLibraryMode) or nameof(MainViewModel.ShowRollProgressBanner))
                        UpdateRollProgressPlacement();
                    if (args.PropertyName == nameof(MainViewModel.IsLibraryMode) ||
                        (args.PropertyName == nameof(MainViewModel.CurrentFrame) && !vm.IsReorderingFrames))
                    {
                        // A crop draft belongs to this frame. Same-frame undo/redo also reloads
                        // parameters, so close on a frame switch, not on every parameter reload.
                        if (IsCropPanelOpen) ExitMode();
                        CloseDustToolbar(stashDraft: true);
                        UpdateOutputToolbar();
                        _stashedDustDrafts.RetainOnly(vm.Frames);
                    }
                    if (args.PropertyName is nameof(MainViewModel.HasLongTask) or nameof(MainViewModel.IsBusy))
                    {
                        // A toolbar opened during a decode can restore once this frame's
                        // geometry and applied mask have arrived.
                        if (args.PropertyName == nameof(MainViewModel.IsBusy) && !vm.IsBusy &&
                            DustToolbar.IsVisible && TryRestoreStashedDustDraft())
                            UpdateDustReviewDisplay();
                        else
                            UpdateDustToolbar();
                    }
                    if (args.PropertyName == nameof(MainViewModel.HasLongTask) && !vm.HasLongTask && vm.Patch is null)
                        SyncSharpPatch();
                    if (args.PropertyName == nameof(MainViewModel.CurrentCrop) &&
                        _mode == SampleMode.Crop && vm.CropEditing && !_dragging)
                    {
                        _cropDraft = vm.CurrentCrop ?? CropDraftGeometry.CreateInitialDraft(_cropAspect, vm.CropFrameSize);
                        RenderCropFrame();
                    }
                    OnWindowsPresentationViewModelPropertyChanged(vm, args.PropertyName);
                }
                void FramesChanged(object? sender, NotifyCollectionChangedEventArgs args)
                {
                    RenumberTimeline();
                    CarrierStack.Refresh();
                    if (_contactsOpen) LayoutContacts();
                    if (_stashedDustDrafts.Count == 0 ||
                        (args.OldItems is null && args.Action != NotifyCollectionChangedAction.Reset))
                        return;

                    // A reorder can temporarily remove frames from the strip and reinsert them.
                    if (vm.IsReorderingFrames)
                        Dispatcher.UIThread.Post(() => _stashedDustDrafts.RetainOnly(vm.Frames), DispatcherPriority.Background);
                    else
                        _stashedDustDrafts.RetainOnly(vm.Frames);
                }
                void ParamsLoaded(FrameParams p)
                {
                    Curves.SetAll(p.CurvePointsM, p.CurvePointsR, p.CurvePointsG, p.CurvePointsB, p.CurvePreserveHue, p.CurveHasEndpoints);
                    UpdateDiNodes(vm);
                    SyncCropPreset(vm);
                    if (_mode == SampleMode.Crop)
                    {
                        _cropDraft = vm.CurrentCrop ?? CropDraftGeometry.CreateInitialDraft(_cropAspect, vm.CropFrameSize);
                        RenderCropFrame();
                    }
                    else if (!IsCropPanelOpen) ResetZoom();
                }

                UpdateWorkbench();
                UpdateEasel();
                UpdateGradeButtons(vm);
                UpdateEnlargerControls(vm);
                RenumberTimeline();
                // macOS 顶端菜单栏（P4）。挂在这里而不是构造函数里：菜单项的 IsEnabled 直接
                // 绑到 vm 上（NativeMenuItem 没有 DataContext 可继承，见 Bind 的注释），
                // 而 DataContext 是构造之后才赋的，那时 Vm 还是 null。
                SetUpNativeMenu();
            }
        };
        InitializeDustToolbar();

        Opened += async (_, _) =>
        {
            Vm?.CheckOnboardingOnStartup();
            await MaybeShowOnboarding();
            StartBackgroundUpdateCheck();
        };

        // Zoom/pan transform on the whole preview stack (image + overlay move together).
        ZoomGrid.RenderTransform = new TransformGroup { Children = { _scale, _translate } };
        ViewPort.AddHandler(Gestures.PointerTouchPadGestureMagnifyEvent, OnViewportMagnify);
        InitializeViewer();
        AddHandler(KeyDownEvent, OnHoveredSliderArrow, RoutingStrategies.Tunnel);

        // A resize changes the letterbox and the fit scale, so the pan clamp and the zoom
        // percentage both go stale unless the transform is recomputed.
        ViewPort.SizeChanged += (_, _) => ApplyTransform();
        WindowsPreview.NativePointerMoved += OnNativePreviewPointerMoved;
        Activated += (_, _) =>
        {
            Vm?.RefreshDeepWbAvailability();
            if (DustToolbar.IsVisible) UpdateDustToolbar();
            RequestDustAnimationFrame();
        };
        Deactivated += (_, _) =>
        {
            ReleaseAltLoupe();
            _spaceHeld = false;
            EndOverlayGesture();
            DustBrushRing.IsVisible = false;
            QueueDustPresentation();
        };

        // If the pointer capture is stolen (another window, a touch cancel), the drag flags would
        // otherwise stay stuck true and the next click would behave as a continued drag.
        Overlay.PointerCaptureLost += (_, e) =>
        {
            if (_overlayPointer is not null && !ReferenceEquals(_overlayPointer, e.Pointer)) return;
            _overlayPointer = null;
            EndOverlayGesture();
        };

        // Right-clicking a thumbnail must first make it the current frame — otherwise the
        // context menu (which acts on the selection) would silently operate on whatever was
        // selected before, which is exactly the kind of surprise that loses an edit.
        DiTimelineList.ContextMenu = FilmStrip.ContextMenu;
        foreach (var strip in new[] { FilmStrip, DiTimelineList })
        {
            strip.AddHandler(PointerPressedEvent, OnFilmStripPointerPressed, RoutingStrategies.Tunnel);
            strip.AddHandler(PointerMovedEvent, OnFilmStripPointerMoved, RoutingStrategies.Tunnel);
            strip.AddHandler(PointerReleasedEvent, OnFilmStripPointerReleased, RoutingStrategies.Tunnel);
            strip.PointerCaptureLost += (_, _) => EndFrameDrag(commit: false);
        }
        DiTimelineContainer.SizeChanged += (_, args) =>
        {
            if (Vm is not { } vm || args.NewSize.Height < 68) return;
            // Reserve the bar, caption, item padding and selection border even when unselected.
            double available = Math.Floor(args.NewSize.Height - 28 - 18 - 6);
            vm.TimelineStageWidth = args.NewSize.Height < 84 ? 144 : Math.Max(80, Math.Floor(available * 16 / 9));
            vm.TimelineStageSize = available;
        };
        AddHandler(PointerWheelChangedEvent, RouteWorkspaceWheel, RoutingStrategies.Tunnel);
        foreach (var stepper in new[] { DiRMinus, DiRPlus, DiGMinus, DiGPlus, DiBMinus, DiBPlus })
        {
            stepper.AddHandler(PointerPressedEvent, (_, args) => _printerShift = args.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
            stepper.AddHandler(KeyDownEvent, (_, args) => _printerShift = args.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        }
        AddHandler(KeyDownEvent, OnTourKey, RoutingStrategies.Tunnel);
        OnboardingOverlay.SizeChanged += (_, _) => PositionTour();
        TourPopover.SizeChanged += (_, _) => PositionTour();

        // Crop handles: eight identical squares, built here rather than in XAML because they
        // are positioned entirely from code anyway and eight near-duplicate elements in the
        // markup would only be noise.
        for (int i = 0; i < _cropHandleShapes.Length; i++)
        {
            var r = new Rectangle
            {
                IsVisible = false,
                Fill = PreviewOverlayStyle.HandleFillBrush,
                Stroke = PreviewOverlayStyle.HandleOutlineBrush,
                StrokeThickness = PreviewOverlayStyle.HandleOutlineThickness,
            };
            _cropHandleShapes[i] = r;
            Overlay.Children.Add(r);
        }

        SyncViewerBgChecks();
        InitializeWindowsPresentation();
    }

    private void CompleteOnboarding()
    {
        FirstUseGuide.IsVisible = false;
        try
        {
            string dir = Services.Settings.DataDir;
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "onboarded"), "1");
        }
        catch { /* onboarding is best-effort */ }
    }

    private async void OnFirstUseGuideClick(object? sender, RoutedEventArgs e) =>
        await new DocDialog().ShowDialog(this);

    private void OnFirstUseStartClick(object? sender, RoutedEventArgs e)
    {
        CompleteOnboarding();
        OnOpenClick(sender, e);
    }

    private void OnFirstUseDismissClick(object? sender, RoutedEventArgs e) => CompleteOnboarding();

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void PushCurves() =>
        Vm?.SetCurves(Curves.GetChannel(0), Curves.GetChannel(1),
                      Curves.GetChannel(2), Curves.GetChannel(3), Curves.PreserveHue, Curves.HasEndpoints);

    // ── ROI sampling / crop (checkable toggle to drag a rubber-band on the preview) ─
    // Mirrors Python's role="sampling" checkable buttons: clicking a tool arms a
    // persistent sampling mode (the button stays lit) until you draw a rect or press
    // Esc. The tools are mutually exclusive — arming one disarms the others.
    internal enum SampleMode
    {
        None, FilmBase, DMax, NeutralGrey, DisplayNeutral, Black, White, Crop, DustAdd, DustErase,
        MeterGrey, MeterShadow, Place470, Place445, MatchPrint,
        StraightenH, StraightenV, DarkroomCrop,
    }

    /// <summary>The straighten tools drag a LINE, not a rect — they read an angle, not a region.</summary>
    private static bool IsLineMode(SampleMode m) => m is SampleMode.StraightenH or SampleMode.StraightenV;
    private SampleMode _mode = SampleMode.None;
    private bool _negativeShown;
    private Point _dragStart;
    private bool _dragging;
    private Point? _dustStrokeLast;
    private readonly ManualDustView _manualDust;
    private readonly List<(Point Centre, double Radius)> _dustStrokeTrail = new();
    private readonly List<Point> _dustStrokeSamples = new();
    private bool _dustAnimationFramePending;
    private bool _dustPresentationDirty;
    private Point? _lastDustCursorPosition;

    // Set once the user closes a tool banner. The hint sits pinned at the top of the picture and
    // a tall crop frame (a vertical strip, a 3:4) reaches right up under it, so the text can end
    // up covering the very handles it is describing. Dismissing is therefore about reclaiming
    // that space, and it holds for the rest of the session rather than resetting on every re-arm.
    private bool _bannerHintDismissed;

    // Crop aspect presets (index-aligned with CropPresetCombo); null = free / no lock.
    private static readonly double?[] CropAspects = OpenRevelare.Gui.Models.CropAspectPresets.Aspects;
    private double? _cropAspect;   // locked crop width/height ratio (screen w:h)
    private bool _syncingCropPreset;

    private void SyncCropPreset(MainViewModel vm)
    {
        var size = vm.CropFrameSize;
        var crop = vm.CurrentCrop;
        var match = OpenRevelare.Gui.Models.CropAspectPresets.Match(
            (size?.W ?? 0) * (crop?.W ?? 1), (size?.H ?? 0) * (crop?.H ?? 1));
        // Reflect saved geometry without arming the tool or changing the crop on load.
        _syncingCropPreset = true;
        try
        {
            CropPresetCombo.SelectedIndex = match.Index;
            _cropAspect = match.Aspect; // retain portrait orientation of a landscape preset too
        }
        finally { _syncingCropPreset = false; }
    }

    // ── Editable crop frame ─────────────────────────────────────────────────────
    //
    // Picking a preset no longer commits a crop outright. It puts a FRAME on the picture that
    // can be dragged and resized — you position the photo inside the format rather than accept
    // whatever a centred rectangle happened to catch — and the crop is applied only on confirm.
    // Ported from the source's crop overlay (preview_widget.py::_crop_apply_drag), including
    // its anchoring rule: the corner opposite the handle you grabbed stays put.
    //
    // While this is up the preview renders UNCROPPED (Vm.CropEditing), so the frame is drawn in
    // the same space the rect is stored in and you can see what is being excluded.
    private (double X, double Y, double W, double H)? _cropDraft;
    private string? _cropHandle;                 // tl t tr r br b bl l | move | new
    private CropDragSnapshot _cropDragStart;
    private bool _managedCropOverlay;
    private bool _restoreNativeAfterCropPresentation;
    private const double HandleScreenSize = 10.0;
    private const double HandleGrabTol = 12.0;   // screen px, as in the source
    private readonly Rectangle[] _cropHandleShapes = new Rectangle[8];

    // ── Zoom / pan (visual transform on the whole preview stack; sampling math is
    // unaffected because GetPosition(Overlay) returns pre-transform local coords) ──
    private const double MaxZoom = 80.0;
    private double _zoom = 1.0;          // 1.0 = fit-to-window
    private Point _pan;                  // translate in viewport space
    private bool _panning;
    private IPointer? _overlayPointer;
    private Point _panLast;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _translate = new(0, 0);

    /// <summary>
    /// The smallest <see cref="_zoom"/> allowed right now.
    ///
    /// _zoom multiplies the FIT scale, so 1.0 means "fit the window" and that is normally the
    /// floor — zooming out past fit would only shrink the photo into a sea of background. But
    /// fit is an UPSCALE whenever the bitmap is smaller than the viewport, and that is exactly
    /// what a crop produces: halve a 1600 px preview and the 800 px result gets blown up to
    /// fill. In that state true 1:1 lives BELOW fit, at 1/FitScale — so a hard floor of 1.0 made
    /// 实际大小 a dead button. It computed a target of 1/fit &lt; 1, the clamp put it straight
    /// back to the current zoom, and nothing moved.
    /// </summary>
    private double MinZoom()
    {
        double fit = FitScale();
        return fit > 1.0 ? 1.0 / fit : 1.0;
    }

    /// <summary>
    /// The bitmap the letterbox math must measure.
    ///
    /// Read off the VIEW MODEL, never off <c>PreviewImg.Source</c>. Both are fed by the same
    /// PropertyChanged event — the control through its binding, this code through its own
    /// subscriber — and the two have no defined ordering. Reading the control therefore sees the
    /// OUTGOING bitmap whenever this runs first, which is exactly what happens on macOS: its
    /// backend runs the posted recompute ahead of the binding's layout pass far more often than
    /// X11/Win32 do. The letterbox then describes the UNCROPPED frame, and every consumer built on
    /// it — the crop overlay, the sharp patch, the pan clamp, the zoom readout — is placed against
    /// a picture that is no longer on screen.
    /// </summary>
    private Bitmap? PreviewBitmap => Vm?.PreviewImage;

    /// <summary>
    /// Source pixels across the picture currently on screen.
    ///
    /// The bitmap in the viewport is a PREVIEW — the decoded region box-downsampled to
    /// <c>PreviewMaxEdge</c> — so its own pixel count says nothing about the negative. A 11648 px
    /// scan arrives here as ~1600 px, and a zoom of "100%" measured against THAT is 1:1 with a
    /// seventh of the file: the number told the user they were at full resolution while seven
    /// source pixels sat behind every screen pixel, and the one thing 100% is for — judging focus
    /// and grain — could not be done at it.
    ///
    /// <see cref="MainViewModel.CropFrameSize"/> is the decoded region's SOURCE size, oriented;
    /// an applied crop takes its fraction of that. Zero when nothing is loaded.
    /// </summary>
    private double DisplayedSourceWidth()
    {
        if (Vm?.CropFrameSize is not { } src || src.W <= 0) return 0;
        // While the crop tool is open the preview deliberately shows the frame WHOLE, so the
        // stored rect is not what is on screen — see MainViewModel.CropEditing.
        double fraction = Vm.CropEditing ? 1.0 : Vm.CurrentCrop?.W ?? 1.0;
        return src.W * fraction;
    }

    /// <summary>
    /// DEVICE pixels per logical pixel. Everything the layout deals in is logical, so on a 150%
    /// display one logical pixel is a pixel and a half — and 100% has to mean one source pixel on
    /// one pixel of the panel, not one and a half, or the whole point of it (judging focus and
    /// grain) is lost on exactly the displays where those are hardest to judge.
    /// </summary>
    private double RenderScale()
    {
        double s = (TopLevel.GetTopLevel(this)?.RenderScaling) ?? 1.0;
        return s > 0 ? s : 1.0;
    }

    /// <summary>Device pixels per SOURCE pixel — what the zoom readout states. Falls back to the
    /// preview's own ratio when the source size is unknown (nothing decoded yet).</summary>
    private double SourcePixelRatio()
    {
        double onScreen = PreviewBitmap is { } bmp
            ? bmp.PixelSize.Width * _zoom * FitScale() * RenderScale()
            : 0;
        double source = DisplayedSourceWidth();
        return source > 0 && onScreen > 0 ? onScreen / source : _zoom * FitScale();
    }

    private double FitScale()
    {
        if (PreviewBitmap is not { } bmp) return 1;
        double iw = bmp.PixelSize.Width, ih = bmp.PixelSize.Height;
        if (PreviewImg.LogicalSize is { } print) ih = iw * print.Height / print.Width;
        double vw = ViewPort.Bounds.Width, vh = ViewPort.Bounds.Height;
        return iw <= 0 || ih <= 0 || vw <= 0 || vh <= 0 ? 1 : Math.Min(vw / iw, vh / ih);
    }

    /// <summary>
    /// The displayed bitmap's rect inside ZoomGrid BEFORE the render transform — the Uniform
    /// letterbox, i.e. the same centring <see cref="ToNormalisedRect"/> undoes.
    ///
    /// Measured in OVERLAY's box, not ViewPort's. The crop frame is drawn into Overlay with
    /// Canvas.SetLeft/SetTop and every pointer coordinate arrives as GetPosition(Overlay), so
    /// Overlay is the space this rect has to be expressed in. The two are the same box only while
    /// the Canvas fills ZoomGrid — a Canvas measures to its CONTENT, and relying on the Grid's
    /// default alignment to stretch it left the sizes free to disagree. On macOS they did: the
    /// frame drew at one scale, the pointer mapped at another, and the crop that came out had
    /// neither the ratio nor the position the frame showed. Overlay now declares Stretch, and
    /// reading its bounds here means the drawing and the hit-testing cannot drift apart even if
    /// the layout changes again.
    ///
    /// Falls back to ViewPort before the first layout pass, when Overlay still measures 0.
    /// </summary>
    private Rect? LetterboxRect()
    {
        if (PreviewBitmap is not { } bmp) return null;
        double iw = bmp.PixelSize.Width, ih = bmp.PixelSize.Height;
        if (PreviewImg.LogicalSize is { } print) (iw, ih) = (print.Width, print.Height);
        double vw = Overlay.Bounds.Width, vh = Overlay.Bounds.Height;
        if (vw <= 0 || vh <= 0) { vw = ViewPort.Bounds.Width; vh = ViewPort.Bounds.Height; }
        if (iw <= 0 || ih <= 0 || vw <= 0 || vh <= 0) return null;
        double s = Math.Min(vw / iw, vh / ih);
        return new Rect((vw - iw * s) / 2, (vh - ih * s) / 2, iw * s, ih * s);
    }

    /// <summary>Keep the photo glued to the viewport: zoomed in, it cannot be dragged past its own
    /// edges (no empty gutters); at or below fit it stays centred. Without this a drag could fling
    /// the image off-screen with no way back except F.</summary>
    private void ClampPan()
    {
        if (LetterboxRect() is not { } box) { _pan = default; return; }
        _pan = new Point(ClampAxis(_pan.X, box.X, box.Width, ViewPort.Bounds.Width),
                         ClampAxis(_pan.Y, box.Y, box.Height, ViewPort.Bounds.Height));

        double ClampAxis(double p, double off, double len, double view)
        {
            double scaled = len * _zoom;
            if (scaled <= view) return (view - scaled) / 2 - off * _zoom;      // fits to centre
            return Math.Clamp(p, view - (off + len) * _zoom, -off * _zoom);    // overflows to no gaps
        }
    }

    /// <summary>True when a drag would actually move something — at fit the image is fully
    /// visible, so panning is a no-op and the cursor should not promise otherwise.</summary>
    private bool CanPan() => Vm?.HasImage == true && _zoom > 1.0;

    /// <summary>Pan affordance. The gesture used to be right/middle-drag only with no cursor
    /// change at all, which is why it read as "dragging doesn't work".</summary>
    // Cached: UpdatePanCursor runs from ApplyTransform, i.e. on every pointer-move of a drag.
    private static readonly Cursor GrabCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private void UpdatePanCursor()
    {
        if (_mode != SampleMode.None) return;   // a sampling mode owns the cursor (cross-hair)
        Cursor want = _panning ? GrabCursor : CanPan() ? HandCursor : Cursor.Default;
        if (!ReferenceEquals(Overlay.Cursor, want)) Overlay.Cursor = want;
    }

    private void ApplyTransform()
    {
        double floor = MinZoom();
        if (_zoom < floor) _zoom = floor;
        ClampPan();
        _scale.ScaleX = _scale.ScaleY = _zoom;
        _translate.X = _pan.X; _translate.Y = _pan.Y;
        LayoutEasel();
        UpdateZoomReadout();
        UpdatePanCursor();
        UpdatePatchLayout();
        RenderCropFrame();
        QueueWindowsPresentation();
    }

    private void ResetZoom()
    {
        _zoom = 1.0;
        _pan = default;
        _patchDebounce?.Stop();
        Vm?.ClearSharpPatch();
        ApplyTransform();
    }

    // ── Crop frame: coordinate helpers ──────────────────────────────────────────
    /// <summary>Overlay point to normalised image coords (undoing the Uniform letterbox).</summary>
    private Point? NormFromOverlay(Point p)
    {
        if (LetterboxRect() is not { } b || b.Width <= 0 || b.Height <= 0) return null;
        return new Point((p.X - b.X) / b.Width, (p.Y - b.Y) / b.Height);
    }

    private void BeginCropDraft()
    {
        _cropDraft = CropDraftGeometry.CreateInitialDraft(_cropAspect, Vm?.CropFrameSize);
        RenderCropFrame();
    }

    private void ReseedCropDraftFromCurrent()
    {
        _cropDraft = CropDraftGeometry.ReseedFromCurrent(_cropDraft, ref _cropAspect, Vm?.CropFrameSize);
        RenderCropFrame();
    }

    /// <summary>Which handle the cursor is over. Tolerance is in SCREEN pixels, so grabbing is
    /// equally easy at any zoom — hence the division by the zoom factor.</summary>
    private string? CropHitHandle(Point p)
    {
        if (_cropDraft is not { } c || LetterboxRect() is not { } b) return null;
        double left = b.X + c.X * b.Width, right = b.X + (c.X + c.W) * b.Width;
        double top = b.Y + c.Y * b.Height, bottom = b.Y + (c.Y + c.H) * b.Height;
        double tol = HandleGrabTol / Math.Max(_zoom, 1e-6);
        bool nl = Math.Abs(p.X - left) <= tol, nr = Math.Abs(p.X - right) <= tol;
        bool nt = Math.Abs(p.Y - top) <= tol, nb = Math.Abs(p.Y - bottom) <= tol;
        bool inX = p.X >= left - tol && p.X <= right + tol;
        bool inY = p.Y >= top - tol && p.Y <= bottom + tol;
        if (nt && nl) return "tl";
        if (nt && nr) return "tr";
        if (nb && nl) return "bl";
        if (nb && nr) return "br";
        if (nt && inX) return "t";
        if (nb && inX) return "b";
        if (nl && inY) return "l";
        if (nr && inY) return "r";
        if (p.X > left && p.X < right && p.Y > top && p.Y < bottom) return "move";
        return null;
    }

    private static StandardCursorType CursorForHandle(string? h) => h switch
    {
        "tl" or "br" => StandardCursorType.TopLeftCorner,
        "tr" or "bl" => StandardCursorType.TopRightCorner,
        "t" or "b" => StandardCursorType.SizeNorthSouth,
        "l" or "r" => StandardCursorType.SizeWestEast,
        "move" => StandardCursorType.SizeAll,
        _ => StandardCursorType.Cross,
    };

    /// <summary>Cursors for the crop overlay, built once each.
    ///
    /// The hover branch of <see cref="OnOverlayMoved"/> runs on EVERY pointer-move, and a
    /// <c>new Cursor(...)</c> there allocated a platform cursor per event — hundreds per second
    /// of mouse travel. Each one wraps a platform cursor object whose native handle is released
    /// only when the finalizer eventually runs, and the GC — seeing a few managed bytes per
    /// instance — is in no hurry. They accumulate for as long as the tool is open, which is the
    /// shape of the macOS report: the crash comes from moving the mouse in crop mode, not from
    /// any particular click. Same reason <see cref="GrabCursor"/> is cached; this path just
    /// never got the same treatment.
    ///
    /// Six entries, so a dictionary earns nothing over a switch that the JIT turns into a jump
    /// table. They are shared, never disposed, and live for the process: that is the point.</summary>
    private static readonly Cursor CropCornerTlBr = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor CropCornerTrBl = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor CropSizeNs = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor CropSizeWe = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor CropSizeAll = new(StandardCursorType.SizeAll);
    private static readonly Cursor CropCross = new(StandardCursorType.Cross);

    private static Cursor CropCursorFor(string? h) => CursorForHandle(h) switch
    {
        StandardCursorType.TopLeftCorner => CropCornerTlBr,
        StandardCursorType.TopRightCorner => CropCornerTrBl,
        StandardCursorType.SizeNorthSouth => CropSizeNs,
        StandardCursorType.SizeWestEast => CropSizeWe,
        StandardCursorType.SizeAll => CropSizeAll,
        _ => CropCross,
    };

    private void ApplyCropDrag(Point m) =>
        _cropDraft = CropDraftGeometry.ApplyDrag(_cropHandle, _cropDragStart.StartRect,
            _cropDragStart.StartNorm, (m.X, m.Y), ref _cropAspect, _cropDragStart.FrameSize);

    /// <summary>Draw the frame, the dim outside it, the thirds and the handles. Stroke and
    /// handle size are divided by the zoom so they stay constant on screen — this all lives
    /// inside ZoomGrid and is scaled by the shared render transform.</summary>
    private void RenderCropFrame()
    {
        bool show = _mode == SampleMode.Crop && _cropDraft is not null && LetterboxRect() is not null;
        // A native crop frame costs a full viewport-sized FP16 compose + pack for every pointer
        // move (20–55 ms at only ~0.9 MP in the traced reproduction). While the crop tool is open
        // on Windows, expose the already-current managed preview underneath the airspace HWND and
        // let Avalonia move these lightweight shapes directly. The native presenter stays alive
        // and is revealed again only after the settled frame has actually been presented.
        bool drawWithAvalonia = _managedCropOverlay || ActivePreview?.IsPresenterAvailable != true;
        bool showAvalonia = show && drawWithAvalonia;
        // All overlay parts transition together. Once the native presenter has hidden them, the
        // hot drag path skips every Avalonia property write (and the temporary Control[] that the
        // old loop allocated for each pointer event).
        if (CropFrame.IsVisible != showAvalonia)
        {
            foreach (Control c in new Control[] { CropDimT, CropDimB, CropDimL, CropDimR, CropFrame,
                                                  CropV1, CropV2, CropH1, CropH2 })
                c.IsVisible = showAvalonia;
            foreach (Rectangle r in _cropHandleShapes) if (r is not null) r.IsVisible = showAvalonia;
        }
        if (!show || !drawWithAvalonia)
        {
            if (!_managedCropOverlay) QueueWindowsPresentation();
            return;
        }

        var b = LetterboxRect()!.Value;
        var (cx, cy, cw, ch) = _cropDraft!.Value;
        double L = b.X + cx * b.Width, T = b.Y + cy * b.Height;
        double W = cw * b.Width, H = ch * b.Height;
        double inv = 1.0 / Math.Max(_zoom, 1e-6);

        void Put(Rectangle r, double x, double y, double w, double h)
        {
            Canvas.SetLeft(r, x); Canvas.SetTop(r, y);
            r.Width = Math.Max(0, w); r.Height = Math.Max(0, h);
        }
        Put(CropDimT, b.X, b.Y, b.Width, T - b.Y);
        Put(CropDimB, b.X, T + H, b.Width, b.Y + b.Height - (T + H));
        Put(CropDimL, b.X, T, L - b.X, H);
        Put(CropDimR, L + W, T, b.X + b.Width - (L + W), H);
        Put(CropFrame, L, T, W, H);
        CropFrame.StrokeThickness = 1.5 * inv;

        void Line(Line ln, double x1, double y1, double x2, double y2)
        {
            ln.StartPoint = new Point(x1, y1); ln.EndPoint = new Point(x2, y2);
            ln.StrokeThickness = 1.0 * inv;
        }
        Line(CropV1, L + W / 3, T, L + W / 3, T + H);
        Line(CropV2, L + 2 * W / 3, T, L + 2 * W / 3, T + H);
        Line(CropH1, L, T + H / 3, L + W, T + H / 3);
        Line(CropH2, L, T + 2 * H / 3, L + W, T + 2 * H / 3);

        double hs = HandleScreenSize * inv, half = hs / 2;
        var pos = new (double X, double Y)[]
        {
            (L, T), (L + W / 2, T), (L + W, T), (L + W, T + H / 2),
            (L + W, T + H), (L + W / 2, T + H), (L, T + H), (L, T + H / 2),
        };
        for (int i = 0; i < 8; i++)
        {
            _cropHandleShapes[i].StrokeThickness = 1.0 * inv;
            Put(_cropHandleShapes[i], pos[i].X - half, pos[i].Y - half, hs, hs);
        }
        if (!_managedCropOverlay) QueueWindowsPresentation();
    }

    private void BeginManagedCropOverlay()
    {
        if (!OperatingSystem.IsWindows() || !WindowsPreview.IsPresenterAvailable) return;
        _restoreNativeAfterCropPresentation = false;
        _managedCropOverlay = true;
        UpdateManagedOverlay();
    }

    private void EndManagedCropOverlay()
    {
        if (!_managedCropOverlay) return;
        _restoreNativeAfterCropPresentation = true;
        QueueWindowsPresentation();
    }

    private void RestoreNativeAfterCropPresentation()
    {
        if (!_restoreNativeAfterCropPresentation || _mode == SampleMode.Crop) return;
        _restoreNativeAfterCropPresentation = false;
        _managedCropOverlay = false;
        UpdateManagedOverlay();
    }

    private void CommitCrop()
    {
        if (_cropDraft is { } c && Vm is not null && CropDraftGeometry.TryClampToUnit(c, minExtent: 0.005) is { } valid)
        {
            Vm.CommitCrop(valid);
            // Back to fit, for the same reason a FRAME SWITCH resets it: the zoom and pan describe
            // a picture that no longer exists. _zoom multiplies the fit scale and _pan is in
            // absolute viewport pixels, so a crop committed while zoomed in leaves the (now much
            // smaller) result magnified and shoved off-centre. ApplyTransform only ever RAISES
            // _zoom to MinZoom(), never lowers it back to fit, so nothing else would undo it.
            ResetZoom();
        }
        ExitMode();                      // drops the draft
    }

    private void CancelCropDraft() => ExitMode();   // ExitMode drops the draft and un-suppresses the crop

    // ── Sharp patch (local full-resolution zoom) ────────────────────────────────
    //
    // Past this much zoom the preview's own pixels are visibly the limit, so ask the VM to
    // re-render the visible slice from the original resolution. 1.5x matches the source's
    // _HIRES_THRESHOLD. The VM declines requests that would cost too much, so this threshold
    // only has to be "worth looking at", not "cheap".
    private const double SharpPatchThreshold = 1.5;
    private const double SharpPatchMargin = 0.10;   // pan buffer, as in visible_roi_norm

    /// <summary>The image region currently visible, normalised, expanded by a pan margin.
    /// Screen to ZoomGrid is (s - pan)/zoom; ZoomGrid to normalised divides out the letterbox.</summary>
    private RegionRender.Roi? VisibleRoiNorm(double margin = SharpPatchMargin)
    {
        if (LetterboxRect() is not { } box || box.Width <= 0 || box.Height <= 0) return null;
        // Viewport extent read from the same element the letterbox was measured in, so the two
        // cannot disagree — see LetterboxRect.
        double vw = Overlay.Bounds.Width > 0 ? Overlay.Bounds.Width : ViewPort.Bounds.Width;
        double vh = Overlay.Bounds.Height > 0 ? Overlay.Bounds.Height : ViewPort.Bounds.Height;
        double x0 = ((0 - _pan.X) / _zoom - box.X) / box.Width;
        double y0 = ((0 - _pan.Y) / _zoom - box.Y) / box.Height;
        double x1 = ((vw - _pan.X) / _zoom - box.X) / box.Width;
        double y1 = ((vh - _pan.Y) / _zoom - box.Y) / box.Height;
        double mw = (x1 - x0) * margin, mh = (y1 - y0) * margin;
        x0 = Math.Clamp(x0 - mw, 0, 1); y0 = Math.Clamp(y0 - mh, 0, 1);
        x1 = Math.Clamp(x1 + mw, 0, 1); y1 = Math.Clamp(y1 + mh, 0, 1);
        if (x1 - x0 <= 0 || y1 - y0 <= 0) return null;
        return new RegionRender.Roi(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// Ask for (or drop) the sharp patch for the current view.
    ///
    /// DEBOUNCED, because a patch is the most expensive thing the window can ask for and a zoom
    /// is not one event. Six wheel notches used to start a render at the first of them — a
    /// whole-file unpack, a second or more — for a zoom level the pointer had already left, and
    /// the request for where the user actually stopped could not start until that finished. The
    /// cost of arriving late is nothing (the soft preview stands in either way); the cost of
    /// starting early is that the right answer comes twice as slowly.
    ///
    /// Dropping the patch is NOT debounced: it is free, and leaving a stale sharp rectangle over
    /// a picture that has moved is a visible error rather than a delay.
    /// </summary>
    private void SyncSharpPatch()
    {
        if (Vm is not { HasImage: true } vm) return;
        if (_zoom <= SharpPatchThreshold)
        {
            _patchDebounce?.Stop();
            vm.ClearSharpPatch();
            return;
        }
        _patchDebounce ??= CreatePatchDebounce();
        _patchDebounce.Stop();
        _patchDebounce.Start();
    }

    private DispatcherTimer? _patchDebounce;

    private DispatcherTimer CreatePatchDebounce()
    {
        // Short enough to feel like a consequence of letting go, long enough to swallow a wheel
        // gesture: a notch every ~40 ms while spinning, so 140 ms coalesces the run and still
        // fires well inside the time the decode itself takes.
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (Vm is not { HasImage: true } vm || _zoom <= SharpPatchThreshold) return;
            if (VisibleRoiNorm() is { } roi) _ = vm.RequestSharpPatchAsync(roi);
        };
        return t;
    }

    /// <summary>Place the patch over the sub-rectangle of the letterbox it covers. Runs inside
    /// ZoomGrid, so the shared render transform then scales and pans it with the photo.</summary>
    private void UpdatePatchLayout()
    {
        if (DustToolbar.IsVisible) _manualDust.Layout(LetterboxRect(), _zoom);
        MainViewModel.SharpPatch? patch = Vm?.Patch;
        if (patch is null ||
            !MainViewModel.ShouldPresentSharpPatch(Vm?.ShowClipping == true, Vm?.ShowSprocketMask == true) ||
            LetterboxRect() is not { } box)
        {
            PatchImg.Source = null;
            PatchImg.IsVisible = false;
            RefreshLoupe();
            return;
        }
        PatchImg.Source = _manualDust.Patch.Bitmap ?? patch.Image;
        PatchImg.IsVisible = true;
        PatchImg.Width = patch.W * box.Width;
        PatchImg.Height = patch.H * box.Height;
        Canvas.SetLeft(PatchImg, box.X + patch.X * box.Width);
        Canvas.SetTop(PatchImg, box.Y + patch.Y * box.Height);
        RefreshLoupe();
    }

    /// <summary>
    /// Re-apply the transform when the rendered bitmap changes SIZE.
    ///
    /// Applying a crop swaps in a smaller bitmap, which moves the fit scale, the zoom floor and
    /// the pan bounds all at once — but nothing recomputed them, so the % readout kept showing
    /// the old frame's number and the pan clamp stayed sized for the uncropped image until the
    /// next wheel/resize nudged ApplyTransform.
    ///
    /// Gated on the SIZE, not on the reference: a render lands a fresh bitmap on every debounce
    /// tick and every drag step, and re-running the ZOOM part per drag frame would rebuild the
    /// label string a hundred times a second for a number that has not moved.
    ///
    /// The OVERLAY is deliberately outside that gate. The crop frame, the dim bands and the sharp
    /// patch are all positioned from the letterbox, which depends on the bitmap the VM is holding
    /// right now — and a crop can land a bitmap the same size as the one it replaces (a frame
    /// already cropped to that shape, a re-crop of equal extent, a split frame whose margin box
    /// happens to match). The size gate swallowed those, leaving the frame drawn against the
    /// previous picture. Re-laying it out costs a few Canvas.SetLeft calls; the readout is what
    /// was expensive, so only the readout stays gated.
    ///
    /// The size is read off the VIEW MODEL, and the recompute is posted rather than run inline,
    /// because this runs from PropertyChanged — the same event the Source binding listens to,
    /// with no defined ordering between the two subscribers. Posting lets the binding land first
    /// so the Image has re-measured; <see cref="PreviewBitmap"/> makes the math correct even when
    /// it has not.
    /// </summary>
    private PixelSize _lastPreviewSize;

    private void OnPreviewBitmapChanged()
    {
        if (_dustReviewDraft is not null)
            Dispatcher.UIThread.Post(CheckDustReviewGeometry, DispatcherPriority.Background);
        PixelSize size = Vm?.PreviewImage?.PixelSize ?? default;
        if (Vm is { IsDarkroomWorkflow: true } vm && (size != _lastPreviewSize ||
            _carrierSource is null || !_carrierSource.TryGetTarget(out var source) || source != vm.CarrierSource ||
            _carrierGeometry != vm.CarrierGeometry)) UpdateEasel();
        if (size != _lastPreviewSize)
        {
            _lastPreviewSize = size;
            Dispatcher.UIThread.Post(ApplyTransform, DispatcherPriority.Background);
        }
        else
        {
            // Same size, new pixels: the zoom/pan state is unchanged, but everything drawn from
            // the letterbox still has to be re-placed against the bitmap that just arrived.
            Dispatcher.UIThread.Post(() => { UpdatePatchLayout(); RenderCropFrame(); },
                                     DispatcherPriority.Background);
        }
        // Every render invalidates the patch (the VM drops it), so re-ask for the new
        // parameters if the view is still zoomed in far enough to want one.
        Dispatcher.UIThread.Post(SyncSharpPatch, DispatcherPriority.Background);
    }

    private void UpdateModeButtons()
    {
        CalBase.IsChecked = FilmBaseBtn.IsChecked = _mode == SampleMode.FilmBase;
        CalMax.IsChecked = DMaxBtn.IsChecked = _mode == SampleMode.DMax;
        CalGrey.IsChecked = GreyBtn.IsChecked = _mode == SampleMode.NeutralGrey;
        DarkroomGreyBtn.IsChecked = DiNeutralBtn.IsChecked = NeutralBtn.IsChecked = _mode == SampleMode.DisplayNeutral;
        BlackBtn.IsChecked = _mode == SampleMode.Black;
        WhiteBtn.IsChecked = _mode == SampleMode.White;
        if (!IsCropPanelOpen) _cropWindow?.Close();
        CalibrationCropBtn.IsChecked = QuickCropBtn.IsChecked = IsCropPanelOpen;
        UpdateInspectorPanels();
        DustAddBtn.IsChecked = _mode == SampleMode.DustAdd;
        DustEraseBtn.IsChecked = _mode == SampleMode.DustErase;
        StraightenHBtn.IsChecked = _mode == SampleMode.StraightenH;
        StraightenVBtn.IsChecked = _mode == SampleMode.StraightenV;
    }

    private void EnterMode(SampleMode mode, string banner, bool useNegative, bool manual = false)
    {
        EndOverlayGesture();
        if (mode is not (SampleMode.MeterGrey or SampleMode.MeterShadow)) Vm?.CancelMeter();
        if (mode is not (SampleMode.DustAdd or SampleMode.DustErase)) CloseDustToolbar();
        // Arming another tool straight from the crop tool goes through here WITHOUT passing
        // ExitMode, so the crop-editing state had nothing to tear it down: CropEditing stayed
        // true and the preview kept hiding the applied crop for the rest of the session, with a
        // draft rectangle left over to be re-shown later over a different picture.
        bool leavingCrop = _mode == SampleMode.Crop && mode != SampleMode.Crop;
        bool leavingDust = IsDustMode && mode is not SampleMode.DustAdd and not SampleMode.DustErase;
        if (_negativeShown) { Vm?.ShowPositiveView(); _negativeShown = false; }
        _mode = mode;
        SyncLoupe();
        UpdateModeButtons();
        if (IsDustMode)
        {
            if (!manual && !TryRestoreStashedDustDraft(DustView.Mask)) BeginAppliedDustReview();
            DustToolBtn.IsChecked = true;
            DustToolbar.IsVisible = true;
            if (_dustReviewDraft is null && mode == SampleMode.DustAdd)
            {
                _dustView = DustView.After;
                UpdateDustReviewDisplay();
            }
            else SetDustView(DustView.Mask);
        }
        if (leavingCrop) DiscardCropDraft();   // after _mode, so the frame actually hides
        else if (leavingDust)
        {
            DustBrushRing.IsVisible = false;
            QueueDustPresentation();
        }
        if (mode == SampleMode.DarkroomCrop)
        {
            // Keep the optical crop and easel gestures live. There is no rectangle to commit.
            Banner.IsVisible = BannerCloseBtn.IsVisible = false;
            UpdateNoticeStrip();
            ToolTip.SetTip(CropDoneBtn, null);
            Overlay.ClearValue(CursorProperty);
            return;
        }
        Overlay.Cursor = CropCross;
        BannerText.Text = banner;

        bool crop = mode == SampleMode.Crop;
        // A docked native notice would resize the viewer. Keep the crop hint with its action.
        if (crop) ToolTip.SetTip(CropDoneBtn, banner);
        _bannerHintDismissed = IsDustMode || crop;
        ApplyBannerVisibility(crop);
        if (IsDustMode)
        {
            bool restore = mode == SampleMode.DustErase;
            DustStrokePath.Stroke = DustStrokeStart.Fill = restore
                ? PreviewOverlayStyle.DustRestoreFillBrush : PreviewOverlayStyle.DustStrokeFillBrush;
            DustBrushRing.Stroke = restore ? PreviewOverlayStyle.DustRestoreBrush : PreviewOverlayStyle.DustBrushBrush;
        }
        if (useNegative)
        {
            Vm?.ShowNegativeView();
            _negativeShown = true;
            // The negative is now framed exactly like the positive, crop included — which is what
            // makes the toggle stop jumping, and which also means a crop has taken the film base
            // out of the picture, since removing the margins is what cropping IS. The banner just
            // told the user to aim at the frame's edges, so say where they went rather than
            // leaving them hunting for film base that is no longer on screen.
            if (Vm?.CurrentCrop is not null)
                BannerText.Text += Loc.T("（当前画面已裁切，片基可能已被裁掉——如找不到请先取消裁切。）");
        }
        if (crop)
        {
            // Show the whole frame while the crop is being placed, and start from the crop
            // already applied (so re-entering adjusts it) or a fresh centred draft.
            if (Vm is not null) Vm.CropEditing = true;
            BeginManagedCropOverlay();
            _cropDraft = Vm?.CurrentCrop;
            if (_cropDraft is null) BeginCropDraft(); else RenderCropFrame();
            // Take focus off whatever armed the mode (the preset combo swallows Enter), so the
            // keyboard shortcuts actually reach OnKeyDown.
            Overlay.Focusable = true;
            Overlay.Focus();
        }
        if (IsDustMode && OperatingSystem.IsWindows())
        {
            _lastDustCursorPosition = null;
            PollDustCursor();
            RequestDustAnimationFrame();
        }
        if (IsDustMode)
        {
            Overlay.Focusable = true;
            Overlay.Focus();
        }
    }

    private void OnCropApplyClick(object? sender, RoutedEventArgs e) => CommitCrop();
    private void OnCropCancelClick(object? sender, RoutedEventArgs e) => CancelCropDraft();

    private void OnDustAddClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.DustAdd,
            Loc.T("添加除尘：涂画需要修补的灰尘或漏检区域。[ 缩小、] 放大笔刷。"),
            useNegative: false);

    private void OnDustEraseClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.DustErase,
            Loc.T("恢复原图：从除尘蒙版中减去涂画部分，保留原有细节。"),
            useNegative: false);

    private void OnClearAllDustClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (vm.CurrentFrame is { } frame) _stashedDustDrafts.Discard(frame);
        vm.ClearAllDust();
    }

    private readonly StackPanel _overflowNotices = new() { Width = 500, Spacing = 8 };

    private void UpdateNoticeStrip()
    {
        // Move the actual controls so both locations share the same actions and dismissal state.
        _overflowNotices.DataContext = Vm;
        int count = 0;
        void Place(Control notice, bool active)
        {
            if (active) count++;
            Panel destination = active && count > 1 ? _overflowNotices : NoticeSlot;
            if (notice.Parent != destination)
            {
                (notice.Parent as Panel)?.Children.Remove(notice);
                if (destination == _overflowNotices) destination.Children.Insert(count - 2, notice);
                else destination.Children.Add(notice);
            }
            notice.IsVisible = active;
        }
        Place(DependencyNotice, Vm?.HasProjectDependencyWarning == true);
        Place(CropNotice, Banner.IsVisible);
        Place(TiffNotice, Vm?.ShowTiffInputNotice == true);
        Place(LegacyNotice, Vm?.ShowLegacyColorPipelineNotice == true);
        NoticeStrip.IsVisible = count > 0;
        MoreNoticesButton.IsVisible = count > 1;
        if (count > 1) MoreNoticesText.Text = Loc.F($"另有 {count - 1} 条提示");
        else MoreNoticesButton.Flyout?.Hide();
    }

    /// <summary>
    /// Dismiss only the hint during a crop transaction. Re-entering the mode restores help.
    /// </summary>
    private void ApplyBannerVisibility(bool crop)
    {
        bool show = !_bannerHintDismissed;
        BannerText.IsVisible = show;
        Banner.IsVisible = show;
        BannerCloseBtn.IsVisible = show;
        // Dismissing help must not dismiss the crop transaction's mouse actions (D07).
        // Unchanged rule: the banner itself is hit-testable only for crop, so the strip never eats
        // a sampling drag. The x is a sibling, not a child, so it stays clickable regardless.
        Banner.IsHitTestVisible = crop;
        UpdateNoticeStrip();
    }

    /// <summary>Dismiss the "整卷分析进行中" notice. The analysis itself keeps running — this only
    /// takes the card off the picture, and it comes back for the NEXT analysis.</summary>
    private void OnDismissRollAnalysisNoticeClick(object? sender, RoutedEventArgs e)
        => Vm?.DismissRollAnalysisNotice();

    private void OnDismissLegacyColorPipelineNoticeClick(object? sender, RoutedEventArgs e)
        => Vm?.DismissLegacyColorPipelineNotice();

    // Changing the roll's TIFF admission re-decodes everything, so both buttons go through the
    // same view-model path as the pipeline migration rather than poking at state from here.
    private async void OnTiffInputLinearClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await Vm.SetTiffInputAssumptionAsync(TiffInputAssumption.Linear);
    }

    private async void OnTiffInputSrgbClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await Vm.SetTiffInputAssumptionAsync(TiffInputAssumption.Srgb);
    }

    private void OnDismissTiffInputNoticeClick(object? sender, RoutedEventArgs e)
        => Vm?.DismissTiffInputNotice();

    private void OnBannerCloseClick(object? sender, RoutedEventArgs e)
    {
        _bannerHintDismissed = true;
        ApplyBannerVisibility(_mode == SampleMode.Crop);
        // Keep the active tool's keyboard focus after dismissing its explanation.
        if (_mode == SampleMode.Crop) Overlay.Focus();
    }

    /// <summary>Drop the in-progress crop frame and hand the preview back to the applied crop.
    /// The draft is deliberately NOT kept for a later re-entry: it is normalised against one
    /// frame's picture, and re-showing it on the next one is how the box ends up sitting over
    /// something the user never selected. Re-entering the tool starts from the crop that is
    /// actually stored (<see cref="MainViewModel.CurrentCrop"/>).</summary>
    private void DiscardCropDraft()
    {
        _cropDraft = null;
        _cropHandle = null;
        if (Vm is not null) Vm.CropEditing = false;
        EndManagedCropOverlay();
        RenderCropFrame();          // gated on _mode, which the caller has already moved on
    }

    private void ExitMode()
    {
        EndOverlayGesture();
        _mode = SampleMode.None;
        SyncLoupe();
        DiscardCropDraft();
        Banner.IsHitTestVisible = false;
        UpdatePanCursor();          // back to hand/arrow depending on zoom
        SelLine.IsVisible = false;
        DustBrushRing.IsVisible = false;
        QueueDustPresentation();
        Banner.IsVisible = false;
        UpdateNoticeStrip();
        BannerCloseBtn.IsVisible = false;   // sibling of the banner, so it needs hiding too
        UpdateModeButtons();
        if (_negativeShown) { Vm?.ShowPositiveView(); _negativeShown = false; }
    }

    private void ToggleSampling(object? sender, SampleMode mode, string banner, bool useNegative)
    {
        if (Vm?.HasImage != true || (Vm.IsFilmCalibrationOpen &&
            (!Vm.CanEditCalibration || mode is not (SampleMode.FilmBase or SampleMode.DMax or SampleMode.NeutralGrey
                or SampleMode.Crop or SampleMode.StraightenH or SampleMode.StraightenV or SampleMode.DustAdd or SampleMode.DustErase))))
        {
            UpdateModeButtons();
            return;
        }
        // ToggleButtons have already flipped. Menu commands toggle the active mode directly.
        bool arm = sender is ToggleButton tb ? tb.IsChecked == true : _mode != mode;
        if (!arm)
        {
            ExitMode();
            if (DustToolbar.IsVisible) UpdateDustReviewDisplay();
            return;
        }

        EnterMode(mode, banner, useNegative);
    }

    /// <summary>
    /// Keep the window alive until in-flight writes and the last edit have reached disk.
    /// A failed save must leave both the UI and session resources available for recovery.
    /// </summary>
    internal bool CloseApproved => _exitSave.CloseApproved;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!CloseApproved && Vm is { } vm)
        {
            e.Cancel = true;
            _ = _exitSave.TryBeginCloseAsync(
                () => PrepareAndSaveForExitAsync(),
                // Never re-enter Close from the initial synchronous Closing callback.
                () => Dispatcher.UIThread.Post(Close),
                async ex =>
                {
                    IsEnabled = true;
                    await new InfoDialog(Loc.T("暂时无法关闭"), ex.Message).ShowDialog(this);
                },
                vm.ResumeAfterCancelledClose);
            base.OnClosing(e);
            return;
        }
        StopWindowsPresentation();
        // Loc.Changed 是静态事件，订阅方却是这个窗口：不摘掉就会把窗口钉在进程生命周期上。
        // 实际只有一个主窗口，但配对的 -= 是这个项目里其余订阅一贯的写法。
        TearDownNativeMenu();
        Loc.Changed -= SyncAutoCalibrationModeUi;
        Loc.Changed -= UpdateWorkbench;
        Loc.Changed -= UpdateNoticeStrip;
        base.OnClosing(e);
    }

    private async Task<bool> PrepareAndSaveForExitAsync(Window? dialogOwner = null)
    {
        if (Vm is not { } vm) return true;
        var owner = dialogOwner ?? this;
        bool wasEnabled = IsEnabled;
        // Keep the selected storage item alive through the recovery write.
        IStorageFile? recoveryFile = null;
        try
        {
            return await _exitSave.PrepareForExitAsync(
                allowDiscard: dialogOwner is null,
                tryPrepareAndSaveAsync: () =>
                {
                    var previousRecoveryFile = recoveryFile;
                    recoveryFile = null;
                    previousRecoveryFile?.Dispose();
                    wasEnabled = IsEnabled;
                    return RunWithUiDisabledAsync(async () =>
                    {
                        await _dustTraining.WaitForPendingWorkAsync();
                        return await vm.PrepareCloseAsync();
                    });
                },
                promptSaveFailureAsync: async allowDiscard =>
                {
                    var choice = await new SaveFailureDialog(vm.SaveStatusDetail, allowDiscard)
                        .ShowDialog<SaveFailureChoice>(owner);
                    return choice switch
                    {
                        SaveFailureChoice.Retry => ExitSaveDecision.Retry,
                        SaveFailureChoice.Discard => ExitSaveDecision.Discard,
                        SaveFailureChoice.Recovery => ExitSaveDecision.SaveRecovery,
                        _ => ExitSaveDecision.Cancel,
                    };
                },
                pickRecoveryPathAsync: async () =>
                {
                    recoveryFile = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = Loc.T("另存恢复副本"), DefaultExtension = "ncproj",
                        SuggestedFileName = (vm.CurrentRoll?.Title ?? "project") + "-recovery",
                        FileTypeChoices = new[] { NcProjType },
                    });
                    return recoveryFile?.TryGetLocalPath();
                },
                saveRecoveryCopyAsync: path => RunWithUiDisabledAsync(() => vm.SaveProjectAsync(path)));
        }
        finally
        {
            recoveryFile?.Dispose();
        }

        async Task<bool> RunWithUiDisabledAsync(Func<Task<bool>> saveAsync)
        {
            IsEnabled = false;
            try { return await saveAsync(); }
            finally { IsEnabled = wasEnabled; }
        }
    }

    private async void OnRetrySaveClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.FlushRollAsync();
    }

    private async void OnRestoreProjectReferencesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("选择原片或校正参考所在的目录"), AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        IsEnabled = false;
        try { await vm.RestoreProjectReferencesAsync(folder); }
        catch (Exception ex) { vm.StatusText = Loc.T("参考恢复失败：") + ex.Message; }
        finally { IsEnabled = true; }
    }

    /// <summary>
    /// The platform's shortcut modifier: ⌘ on macOS, Ctrl everywhere else.
    ///
    /// Avalonia reports ⌘ as <see cref="KeyModifiers.Meta"/> and keeps
    /// <see cref="KeyModifiers.Control"/> for the physical Ctrl key, so testing Control alone
    /// meant every accelerator below was dead on macOS unless the user reached for a key mac
    /// software never uses for these. ⌘Z among them — on an editor, an undo that silently does
    /// nothing reads as lost work.
    ///
    /// The two places that SHOW a shortcut follow the same rule from their own side:
    /// <see cref="Markup.AccelExtension"/> builds the menu gestures, and <c>Loc.Keys</c>
    /// rewrites the modifier in prose. Change one, change all three, or a menu goes back to
    /// advertising a chord that is not the one wired here.
    /// </summary>
    private static KeyModifiers Accel =>
        OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private void OnHoveredSliderArrow(object? sender, KeyEventArgs e)
    {
        if (Vm is not { HasImage: true, IsLibraryMode: false, IsOnboardingActive: false }) return;
        TryHandleHoveredSliderArrow(e, FocusManager?.GetFocusedElement(), _mode,
            ((IInputRoot)this).PointerOverElement);
    }

    internal static bool TryHandleHoveredSliderArrow(KeyEventArgs e, IInputElement? focused,
        SampleMode mode, IInputElement? pointerOver, Func<SliderRow, bool>? isSliderHovered = null)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right) ||
            focused is Border grip && grip.Classes.Contains("diGrip") || IsTextEditing(focused) ||
            mode != SampleMode.None || pointerOver is not Visual hovered) return false;

        // Key events are routed from the focused control. A tunnel handler gives the hovered
        // slider the arrow without moving focus or letting a focused film strip change frames.
        if (hovered.FindAncestorOfType<SliderRow>(includeSelf: true) is not { } row ||
            !(isSliderHovered?.Invoke(row) ?? row.IsSliderPointerOver) ||
            !row.TryNudgeWithArrow(e.Key)) return false;

        e.Handled = true;
        return true;
    }

    private static bool IsTextEditing(IInputElement? focused) =>
        focused is Visual visual && visual.FindAncestorOfType<TextBox>(includeSelf: true) is not null;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is not (Key.LeftAlt or Key.RightAlt) && e.KeyModifiers.HasFlag(KeyModifiers.Alt)) ReleaseAltLoupe();
        if (AppMenuButton.IsVisible && ((e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.None) || (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Alt)))
        {
            AppMenuButton.Focus();
            AppMenuButton.Flyout?.ShowAt(AppMenuButton);
            e.Handled = true;
            return;
        }
        if (HandleDarkroomKey(e)) return;
        bool ctrl = e.KeyModifiers.HasFlag(Accel);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool bare = e.KeyModifiers == KeyModifiers.None;
        bool img = Vm?.HasImage == true;

        // A bare letter must not fire while the user is typing in 卷注释 / a numeric field.
        var owner = (e.Source as Visual)?.GetVisualRoot() as Window ?? this;
        bool typing = IsTextEditing(owner.FocusManager?.GetFocusedElement()) || IsTextEditing(e.Source as IInputElement);
        if (!typing && CanInspect && e.Key is Key.LeftAlt or Key.RightAlt &&
            e.KeyModifiers is KeyModifiers.None or KeyModifiers.Alt)
        {
            _loupeAltHeld = true;
            SyncLoupe();
        }
        if (!typing && bare && e.Key == Key.Space) _spaceHeld = true;
        if (bare && !typing && IsCompareKey(e) && !IsTextEditing(e.Source as IInputElement) &&
            Vm is { IsDevelopOpen: true, HasImage: true, IsFilmCalibrationOpen: false } vm && !DustToolbar.IsVisible)
        {
            e.Handled = true;
            if (_comparePressedAt != null) return; // Ignore OS key repeat.
            _comparePressedAt = Stopwatch.GetTimestamp();
            _compareKey = e.Key;
            _compareWasBefore = vm.ObservationMode == PreviewObservationMode.BeforeEdits;
            if (!_compareWasBefore) ShowBefore(vm);
            return;
        }

        if (e.Key == Key.Escape)
        {
            var flyout = owner.GetVisualDescendants().OfType<Button>().Select(b => b.Flyout).FirstOrDefault(f => f?.IsOpen == true);
            var action = ResolveEscape(Vm?.IsOnboardingActive == true, flyout != null,
                _mode != SampleMode.None && !IsCropPanelOpen && !IsDustMode,
                IsCropPanelOpen || DustToolbar.IsVisible || IsDustMode || _panning, Vm?.IsFilmCalibrationOpen == true, IsLoupeActive);
            if (action == EscapeAction.Tour) { Vm?.CompleteOnboarding(); e.Handled = true; return; }
            if (action == EscapeAction.Flyout) { flyout?.Hide(); e.Handled = true; return; }
            if (action == EscapeAction.Loupe) { IsLoupeActive = false; e.Handled = true; return; }
            if (Vm?.IsMeterActive == true)
            {
                OnMeterCancel(null, e);
                e.Handled = true;
                return;
            }
            if (action == EscapeAction.Sample) { ExitMode(); e.Handled = true; return; }
            if (action == EscapeAction.Calibration) { Vm?.ExitFilmCalibration(false); e.Handled = true; return; }
        }
        if (!typing && img && DustToolbar.IsVisible && _manualDust.KeyDown(e)) { e.Handled = true; return; }
        if (e.Key == Key.Escape && IsDustComparing) { EndDustComparison(); e.Handled = true; }
        else if (e.Key == Key.Escape && _mode == SampleMode.Crop) { CancelCropDraft(); e.Handled = true; }
        else if (e.Key == Key.Escape && IsDustMode)
        { ExitMode(); UpdateDustReviewDisplay(); e.Handled = true; }
        else if (e.Key == Key.Escape && (_panning || _composition != null))
        { EndOverlayGesture(); UpdatePanCursor(); e.Handled = true; }
        else if (e.Key == Key.Escape && DustToolbar.IsVisible) { CloseDustToolbar(); e.Handled = true; }
        else if (e.Key == Key.Escape && _mode != SampleMode.None) { ExitMode(); e.Handled = true; }
        else if (!typing && (e.Key == Key.Enter || e.Key == Key.Return) && IsCropPanelOpen)
        { CommitCrop(); e.Handled = true; }
        else if (bare && !typing && e.Key == Key.G) { OnLibraryModeClick(this, e); e.Handled = true; }
        else if (bare && !typing && e.Key == Key.D && img) { Vm?.EnterDevelop(); e.Handled = true; }
        else if (bare && !typing && e.Key == Key.F && img) { ResetZoom(); e.Handled = true; }
        else if (bare && !typing && e.Key == Key.K && img && DustToolbar.IsVisible)
        {
            if (CanCompareDust && !_dustComparisonKeyDown)
            {
                _dustComparisonKeyDown = true;
                ShowDustComparison();
            }
            e.Handled = true;
        }
        else if (bare && !typing && e.Key == Key.B && GradingConsole.IsVisible && Vm is { } di)
        {
            di.ToggleDiBypass(di.SelectedDiNode);
            e.Handled = true;
        }
        else if (bare && !typing && e.Key == Key.L && img && ViewLogBtn.IsEnabled
            && (ViewLogBtn.IsVisible || CalibrationPreviewOverflowBtn.IsVisible) && Vm is { CanToggleLogView: true } logVm)
        {
            ViewNegBtn.IsChecked = false;
            _negativeShown = false;
            logVm.ToggleLogView();
            e.Handled = true;
        }
        else if (bare && !typing && e.Key == Key.N && img) { ToggleNegative(); e.Handled = true; }
        else if (bare && !typing && e.Key == Key.J && img) { if (Vm is { } v) v.ShowClipping = !v.ShowClipping; e.Handled = true; }
        else if (bare && !typing && (IsDustMode || (DustToolbar.IsVisible && _dustReviewOperation is null)) &&
                 Vm is { } dustVm && e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets)
        {
            int step = e.Key == Key.OemOpenBrackets ? -1 : 1;
            dustVm.DustBrushSize = Math.Clamp(
                Math.Round(dustVm.DustBrushSize + step * 0.001, 4),
                MainViewModel.DustBrushSizeMin, MainViewModel.DustBrushSizeMax);
            if (DustBrushRing.IsVisible)
                UpdateDustBrushRing(new Point(
                    Canvas.GetLeft(DustBrushRing) + DustBrushRing.Width / 2,
                    Canvas.GetTop(DustBrushRing) + DustBrushRing.Height / 2));
            e.Handled = true;
        }
        // Not while typing: Ctrl+C in a text field still has to copy the text.
        else if (ctrl && !typing && !shift && e.Key == Key.C && img && Vm?.IsLibraryMode == false)
        { OnCopyActiveClick(this, e); e.Handled = true; }
        else if (ctrl && !typing && !shift && e.Key == Key.V && img && Vm?.IsLibraryMode == false)
        { OnPasteActiveClick(this, e); e.Handled = true; }
        else if (bare && !typing && img && Vm?.IsLibraryMode == false && e.Key == Key.Z)
        { ToggleInspection(ViewerAnchor); e.Handled = true; }
        else if (ctrl && !typing && img && Vm?.IsLibraryMode == false && e.Key is Key.D1 or Key.D2)
        { InspectAt(ViewerCenter, e.Key == Key.D1 ? 1 : 2); e.Handled = true; }
        else if (ctrl && !typing && e.Key == Key.Z && !shift) { OnUndoClick(this, e); e.Handled = true; }
        else if (ctrl && !typing && (e.Key == Key.Y || (e.Key == Key.Z && shift))) { OnRedoClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.N) { OnOpenClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.O && img) { OnAddImagesClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.E && img) { OnExportClick(this, e); e.Handled = true; }
        else if (e.KeyModifiers == (Accel | KeyModifiers.Shift) && e.Key == Key.H)
        { e.Handled = ToggleWorkspaceHdr(); }
        else if (ctrl && shift && e.Key == Key.T) { OnToggleThemeClick(this, e); e.Handled = true; }
        else if (ctrl && e.Key == Key.OemComma) { OnPreferencesClick(this, e); e.Handled = true; }
        base.OnKeyDown(e);
    }

    private void OnViewHdrClick(object? sender, RoutedEventArgs e) => ToggleWorkspaceHdr();

    private void OnOpenTopHdrSettings(object? sender, RoutedEventArgs e)
    {
        RenderSummaryButton.Flyout?.Hide();
        HdrQuickSettingsButton.Flyout?.ShowAt(HdrQuickSettingsButton);
    }

    private bool ToggleWorkspaceHdr()
    {
        if (Vm is not { CanToggleHdrInWorkspace: true } vm) return false;
        vm.IsEffectiveHdrEnabled = !vm.IsEffectiveHdrEnabled;
        return true;
    }

    // ── Copy / paste of a frame's parameters ────────────────────────────────────
    //
    // Ctrl+C / Ctrl+V follow the OPEN panel: with 整卷校准 showing they carry Stage-1 calibration,
    // with 帧编辑 showing they carry Stage-2 scene adjustments. Which set you are looking at is
    // what you mean by "copy this" — having one pair of keys for both beats two more chords to
    // remember. The context menus name both explicitly, for when the intent is not the open tab.

    private static bool HasMoreBelow(ScrollViewer sv) =>
        sv.IsEffectivelyVisible && sv.Offset.Y + sv.Viewport.Height < sv.Extent.Height - 0.5;

    private static void WireMoreBelowHint(ScrollViewer sv, Control hint)
    {
        // ScrollChanged also fires on extent/viewport changes, so it covers expanders opening,
        // the window resizing and the user scrolling; Loaded covers the first layout.
        void Update() { if (sv.IsEffectivelyVisible) hint.IsVisible = HasMoreBelow(sv); }
        sv.ScrollChanged += (_, _) => Update();
        sv.Loaded += (_, _) => Update();
    }

    private void OnPreviewContextMenuOpened(object? sender, RoutedEventArgs e)
    {
        bool calibration = Vm?.IsFilmCalibrationOpen == true;
        var copy = new KeyGesture(Key.C, Accel);
        var paste = new KeyGesture(Key.V, Accel);
        ViewportCopyCalibration.InputGesture = calibration ? copy : null;
        ViewportPasteCalibration.InputGesture = calibration ? paste : null;
        ViewportCopyScene.InputGesture = calibration ? null : copy;
        ViewportPasteScene.InputGesture = calibration ? null : paste;
    }

    private void OnCopyActiveClick(object? sender, RoutedEventArgs e)
    {
        if (ClipboardUsesCalibration) Vm?.CopyCalibration(); else Vm?.CopyScene();
    }

    private void OnPasteActiveClick(object? sender, RoutedEventArgs e)
    {
        if (ClipboardUsesCalibration) Vm?.PasteCalibrationToCurrent(); else Vm?.PasteSceneToCurrent();
    }

    private void OnPasteCalToCurrentClick(object? sender, RoutedEventArgs e) =>
        Vm?.PasteCalibrationToCurrent();

    private void OnPasteSceneToCurrentClick(object? sender, RoutedEventArgs e) =>
        Vm?.PasteSceneToCurrent();

    private void OnHorizontalToolsWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not ScrollViewer tools || tools.Extent.Width <= tools.Viewport.Width || e.Delta.Y == 0) return;
        tools.Offset = new Vector(tools.Offset.X - e.Delta.Y * 48, 0);
        e.Handled = true;
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null) return;
        if (_dustReviewDraft is not null) OnUndoDustMaskClick(sender, e);
        else Vm?.Undo();
    }

    private void OnRedoClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null) return;
        if (_dustReviewDraft is not null) OnRedoDustMaskClick(sender, e);
        else Vm?.Redo();
    }

    // ── Sampling button handlers ────────────────────────────────────────────────
    private void OnSampleFilmBaseClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.FilmBase,
            Vm?.IsPositiveFilm == true
                ? Loc.T("框选光源透光区；Esc 取消。")
                : Loc.T("框选未曝光的裸片基。Esc 取消。"),
            useNegative: true);

    private void OnSampleDMaxClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.DMax,
            Vm?.IsPositiveFilm == true
                ? Loc.T("框选未曝光黑片基；Esc 取消。")
                : Loc.T("框选负片最暗处作为高光白点。Esc 取消。"),
            useNegative: true);

    private void OnSampleNeutralGreyClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.NeutralGrey,
            Vm?.IsPositiveFilm == true
                ? Loc.T("中性灰采样：预览已切到原始正片。对准画面里的【灰卡 / 中性物】拖框，松开即采样。按 Esc 取消。")
                : Loc.T("框选灰卡或中性区域。Esc 取消。"),
            useNegative: true);

    private void OnSampleDisplayNeutralClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.DisplayNeutral,
            Vm?.IsCinemaDiWorkflow == true ? Loc.T("框选中性区域以平衡印片光。Esc 取消。")
                : Loc.T("框选中性区域以设置白平衡。Esc 取消。"),
            useNegative: false);

    private void OnSampleBlackClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.Black,
            Loc.T("采样黑场：在正片【最暗有效区】拖框，松开即把该处设为黑场端点。按 Esc 取消。"),
            useNegative: false);

    private void OnSampleWhiteClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.White,
            Loc.T("采样白场：在正片【最亮有效区】拖框，松开即把该处设为白场端点。按 Esc 取消。"),
            useNegative: false);

    private void OnCropClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, IsDarkroomCropLayout ? SampleMode.DarkroomCrop : SampleMode.Crop, Loc.T("裁切：拖动框内移动位置，拖角/拖边改变大小（选了预设则锁定比例）。回车应用，Esc 取消。"),
            useNegative: false);

    private void OnStraightenHClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.StraightenH,
            Loc.T("取水平：沿画面中【应当水平】的边（地平线、水面、桌沿）拖一条线，松开即转正。按 Esc 取消。"),
            useNegative: false);

    private void OnStraightenVClick(object? sender, RoutedEventArgs e) =>
        ToggleSampling(sender, SampleMode.StraightenV,
            Loc.T("取垂直：沿画面中【应当垂直】的边（门框、旗杆、墙角）拖一条线，松开即转正。按 Esc 取消。"),
            useNegative: false);

    private void SyncAutoCalibrationModeUi()
    {
        var label = _autoCalibrationMode switch
        {
            AutoCalibrationMode.CurrentFrame => "自动校准 · 单张",
            AutoCalibrationMode.RollPerFrame => "自动校准 · 逐帧",
            _ => "自动校准 · 整卷",
        };
        var localizedLabel = Loc.T(label);
        AutoCalPrimaryLabel.Text = localizedLabel;
        ToolTip.SetTip(AutoCalPrimaryBtn, Loc.F($"点击运行「{localizedLabel}」。"));
        AutoCalRollMenuItem.IsChecked = _autoCalibrationMode == AutoCalibrationMode.RollShared;
        AutoCalFrameMenuItem.IsChecked = _autoCalibrationMode == AutoCalibrationMode.CurrentFrame;
        AutoCalRollPerFrameMenuItem.IsChecked = _autoCalibrationMode == AutoCalibrationMode.RollPerFrame;
    }

    private void OnAutoCalPrimaryClick(object? sender, RoutedEventArgs e)
    {
        switch (_autoCalibrationMode)
        {
            case AutoCalibrationMode.RollShared:
                OnAutoInvertRollClick(sender, e);
                break;
            case AutoCalibrationMode.CurrentFrame:
                OnAutoInvertFrameClick(sender, e);
                break;
            case AutoCalibrationMode.RollPerFrame:
                OnAutoInvertFramesInRollClick(sender, e);
                break;
        }
    }

    private void SelectAutoCalibrationMode(AutoCalibrationMode mode)
    {
        _autoCalibrationMode = mode;
        SyncAutoCalibrationModeUi();
    }

    private void OnAutoCalRollMenuClick(object? sender, RoutedEventArgs e)
        => SelectAutoCalibrationMode(AutoCalibrationMode.RollShared);

    private void OnAutoCalFrameMenuClick(object? sender, RoutedEventArgs e)
        => SelectAutoCalibrationMode(AutoCalibrationMode.CurrentFrame);

    private void OnAutoCalRollPerFrameMenuClick(object? sender, RoutedEventArgs e)
        => SelectAutoCalibrationMode(AutoCalibrationMode.RollPerFrame);

    private async void OnAutoInvertRollClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.AutoInvertRollCommandAsync();
    }

    private void OnAutoInvertFrameClick(object? sender, RoutedEventArgs e) => Vm?.AutoInvertCurrentFrame();

    private async void OnAutoInvertFramesInRollClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.AutoInvertFramesInRollAsync();
    }

    private void OnAutoLevelsClick(object? sender, RoutedEventArgs e) => Vm?.AutoLevels();

    private void OnAutoFilmBaseClick(object? sender, RoutedEventArgs e) => Vm?.AutoFilmBase();
    private void OnAutoWbHighClick(object? sender, RoutedEventArgs e) => Vm?.AutoWbHigh();
    private async void OnInstallDeepWbClick(object? sender, RoutedEventArgs e) { if (Vm != null) await Vm.InstallDeepWbAsync(); }

    private async void OnAutoWbAiClick(object? sender, RoutedEventArgs e) { if (Vm != null) await Vm.AutoWbAiAsync(); }
    private void OnApplyCalToRollClick(object? sender, RoutedEventArgs e) => Vm?.ApplyCalibrationToRoll();
    private void OnApplySceneToRollClick(object? sender, RoutedEventArgs e) => Vm?.ApplySceneToRoll();
    private void OnApplyCalToTargetsClick(object? sender, RoutedEventArgs e) => Vm?.ApplyCalibrationToTargets();
    private void OnApplySceneToTargetsClick(object? sender, RoutedEventArgs e) => Vm?.ApplySceneToTargets();
    private void OnApplySprocketClick(object? sender, RoutedEventArgs e) => Vm?.ApplySprocketToFrames();
    private void OnSelectAllFramesClick(object? sender, RoutedEventArgs e) => Vm?.SelectAllFrames();
    private void OnClearFrameSelectionClick(object? sender, RoutedEventArgs e) => Vm?.ClearFrameSelection();
    private void OnCopyCalClick(object? sender, RoutedEventArgs e) => Vm?.CopyCalibration();
    private void OnPasteCalClick(object? sender, RoutedEventArgs e) => Vm?.PasteCalibrationToSelected();
    private void OnCopySceneClick(object? sender, RoutedEventArgs e) => Vm?.CopyScene();
    private void OnPasteSceneClick(object? sender, RoutedEventArgs e) => Vm?.PasteSceneToSelected();

    private async void OnSyncOptionsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        await new SyncDialog(Vm.Sync, Vm.HasDiPreLutControls, Vm.IsDarkroomWorkflow).ShowDialog(this);
    }

    /// <summary>Seed the optional mask threshold and start the requested import calibration.</summary>
    private async void OnRollImported()
    {
        CompleteOnboarding();
        if (Vm is { } vm) await vm.PrepareImportedRollAsync();
    }

    private long? _comparePressedAt;
    private bool _compareWasBefore;
    private Key _compareKey;

    // Prefer the layout's character. Some backends only supply the OEM key code.
    private static bool IsCompareKey(KeyEventArgs e) => e.KeySymbol is { Length: > 0 } symbol
        ? symbol == "\\" : e.Key is Key.OemBackslash or Key.OemPipe;

    private void ShowBefore(MainViewModel vm)
    {
        StopShutter();
        _negativeShown = false;
        vm.ShowBeforeEdits();
        CompareBeforeBtn.IsChecked = vm.ObservationMode == PreviewObservationMode.BeforeEdits;
    }

    private void OnCompareBeforeClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { HasImage: true, IsFilmCalibrationOpen: false } vm) return;
        if (vm.ObservationMode == PreviewObservationMode.BeforeEdits) vm.ShowAfterEdits();
        else ShowBefore(vm);
    }

    private void OnCompareKeyUp(object? sender, KeyEventArgs e)
    {
        if (_comparePressedAt == null || e.Key != _compareKey) return;
        e.Handled = true;
        EndCompareKey(cancel: false);
    }

    private void EndCompareKey(bool cancel)
    {
        if (_comparePressedAt is not { } start) return;
        _comparePressedAt = null;
        if (cancel || _compareWasBefore || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 220)
            Vm?.ShowAfterEdits();
    }

    private void OnViewNegToggle(object? sender, RoutedEventArgs e)
    {
        if (DarkroomWorkspace.IsVisible && !DustToolbar.IsVisible && _mode == SampleMode.None)
        {
            Shutter(sender is ToggleButton { IsChecked: true });
            return;
        }
        if (sender is ToggleButton { IsChecked: true })
        {
            CloseDustToolbar();
            Vm?.ShowNegativeView();
        }
        else Vm?.ShowPositiveView();
    }

    // ── View state, driven from three places (button / menu / key) ──────────────
    // The two preview ToggleButtons stay the single source of truth for these states —
    // menu items and shortcuts flip the button so its lit/unlit face never desyncs.
    private void ToggleNegative()
    {
        ViewNegBtn.IsChecked = !(_shutterTarget ?? ViewNegBtn.IsChecked ?? false);
        OnViewNegToggle(ViewNegBtn, new RoutedEventArgs());
    }

    private void OnMenuViewNegClick(object? sender, RoutedEventArgs e) { if (Vm?.HasImage == true) ToggleNegative(); }

    private void OnQuitClick(object? sender, RoutedEventArgs e) => Close();

    private void OnToggleThemeClick(object? sender, RoutedEventArgs e)
    {
        Services.Settings.Model s = Services.Settings.Current;
        s.Theme = s.Theme == "light" ? "dark" : "light";
        Services.Settings.Save();
        App.ApplyTheme(s.Theme);
    }

    private void OnQuickLanguageClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string language }) ApplyQuickLanguage(language);
    }

    private void ApplyQuickLanguage(string language)
    {
        Settings.Current.Language = language;
        Settings.Save();
        Loc.Apply(language);
        SyncQuickPreferenceControls();
    }

    private void SyncQuickPreferenceControls()
    {
        string language = Settings.Current.Language switch
        {
            "zh" or "zh-CN" => "zh",
            "en" => "en",
            _ => "auto",
        };
        QuickLanguageAuto.IsChecked = language == "auto";
        QuickLanguageZh.IsChecked = language == "zh";
        QuickLanguageEn.IsChecked = language == "en";

        foreach (var (tag, item) in _nativeLanguageItems)
            item.IsChecked = tag == language;
    }

    // ── Photo backdrop (预览区右键 / 视图 to 背景色) ──────────────────────────────
    private void OnViewerBgClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string hex }) return;
        Services.Settings.Current.ViewerBackground = hex;
        Services.Settings.Save();
        App.ApplyViewerBackground(hex);
        UpdateBenchMat();
        SyncViewerBgChecks();
        QueueWindowsPresentation();
    }

    /// <summary>Tick the swatch that matches the saved backdrop, in every copy of the menu
    /// (视图 菜单 and — on macOS — the native menu bar share the item list but not the
    /// instances).</summary>
    private void SyncViewerBgChecks()
    {
        string cur = App.ViewerSelection(Services.Settings.Current.ViewerBackground);
        foreach (object? child in BgMenu.Items)
            if (child is MenuItem { Tag: string hex } mi)
                mi.IsChecked = string.Equals(hex, cur, StringComparison.OrdinalIgnoreCase);

        // 第三份：mac 顶端菜单栏那组。空 dictionary 时（非 mac）这一圈什么也不做。
        foreach ((string hex, NativeMenuItem item) in _bgNativeItems)
            item.IsChecked = string.Equals(hex, cur, StringComparison.OrdinalIgnoreCase);
    }

    // ── Film strip: right-click selection + drag-to-reorder ─────────────────────
    // A press arms the drag but does not start it: the strip's primary job is still selecting a
    // frame, and a click that wanders a pixel must stay a click. The drag begins only once the
    // pointer has moved past the threshold, so a plain click never reorders anything.
    private int _dragFrom = -1;        // index the drag started on, -1 when nothing is armed
    private Point _dragOrigin;
    private Point _dragPos;            // latest pointer position, for the auto-scroll timer
    private bool _frameDragActive;     // past the threshold — the drop line is showing
    private DispatcherTimer? _dragScroll;
    private Models.RollFrame? _stripSelectionAnchor;
    private const double FrameDragThreshold = 5;

    private bool _horizontalDrag;
    private ListBox DragList => _horizontalDrag ? DiTimelineList : FilmStrip;
    private Rectangle DragLine => _horizontalDrag ? TimelineDropLine : DropLine;
    private double Axis(Point p) => _horizontalDrag ? p.X : p.Y;
    private double Span(Size size) => _horizontalDrag ? size.Width : size.Height;

    private void OnFilmStripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _horizontalDrag = sender == DiTimelineList;
        var props = e.GetCurrentPoint(DragList).Properties;
        if (e.Source is not Visual v) return;
        ListBoxItem? item = v.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if (item?.DataContext is not Models.RollFrame frame) return;

        if (props.IsRightButtonPressed) { DragList.SelectedItem = frame; return; }
        if (!props.IsLeftButtonPressed) return;

        bool ctrl = e.KeyModifiers.HasFlag(Accel);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (ctrl || shift)
        {
            // Ctrl/Command toggles one batch target. Shift replaces the batch selection with the
            // inclusive range from the last ordinary/Ctrl click; Ctrl+Shift adds that range.
            // Keep CurrentFrame in step with the clicked thumbnail, as native multi-selection
            // controls do, while IsSelected remains the batch-action state shown by the ticks.
            Models.RollFrame anchor = _stripSelectionAnchor is { } saved && Vm?.Frames.Contains(saved) == true
                ? saved
                : Vm?.CurrentFrame ?? frame;
            if (Vm is { } vm)
                ApplyFilmStripMultiSelection(vm.Frames, anchor, frame, range: shift, additive: ctrl);
            if (!shift) _stripSelectionAnchor = frame;
            DragList.SelectedItem = frame;
            e.Handled = true;
            return;
        }

        _stripSelectionAnchor = frame;
        // The per-thumbnail tick box is a control in its own right; dragging from it would make
        // the checkbox impossible to hit without also nudging the roll's order.
        if (v.GetSelfAndVisualAncestors().OfType<CheckBox>().Any()) return;

        _dragFrom = Vm?.Frames.IndexOf(frame) ?? -1;
        _dragOrigin = _dragPos = e.GetPosition(DragList);
    }

    /// <summary>Apply the file-manager-style modifier gesture to the strip's batch ticks.</summary>
    internal static void ApplyFilmStripMultiSelection(IList<Models.RollFrame> frames,
                                                       Models.RollFrame anchor,
                                                       Models.RollFrame frame,
                                                       bool range,
                                                       bool additive)
    {
        if (!range)
        {
            frame.IsSelected = !frame.IsSelected;
            return;
        }

        int first = frames.IndexOf(anchor);
        int last = frames.IndexOf(frame);
        if (first < 0 || last < 0) return;
        if (!additive)
            foreach (Models.RollFrame candidate in frames) candidate.IsSelected = false;
        for (int i = Math.Min(first, last); i <= Math.Max(first, last); i++)
            frames[i].IsSelected = true;
    }

    private void OnFilmStripPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragFrom < 0) return;
        if (!e.GetCurrentPoint(DragList).Properties.IsLeftButtonPressed)
        {
            EndFrameDrag(commit: false);   // the button went up somewhere we never saw
            return;
        }

        Point p = e.GetPosition(DragList);
        if (!_frameDragActive)
        {
            if (Math.Abs(p.Y - _dragOrigin.Y) < FrameDragThreshold &&
                Math.Abs(p.X - _dragOrigin.X) < FrameDragThreshold) return;
            _frameDragActive = true;
            e.Pointer.Capture(DragList);   // keep the gesture even when it leaves the strip
            _dragScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40),
                                                DispatcherPriority.Normal, (_, _) => AutoScrollStrip());
            _dragScroll.Start();
        }
        _dragPos = p;
        ShowDropLine(p);
        e.Handled = true;
    }

    /// <summary>
    /// Scroll the strip while a drag rests near its top or bottom edge, on a timer rather than on
    /// pointer movement — the pointer is usually held STILL at the edge while waiting for the roll
    /// to come round, which produces no move events to scroll from.
    ///
    /// The ListBox virtualises, so only the visible thumbnails exist as controls and a drop can
    /// only ever be aimed at one of them. Without this, a 36-frame roll could not have frame 30
    /// dragged to the front at all — the target is simply not realised.
    /// </summary>
    private void AutoScrollStrip()
    {
        if (!_frameDragActive || DragList.Scroll is not { } scroll) return;
        const double Edge = 28, Step = 16;
        double pos = Axis(_dragPos);
        double step = pos < Edge ? -Step : pos > Span(DragList.Bounds.Size) - Edge ? Step : 0;
        if (step == 0) return;
        var offset = scroll.Offset;
        double max = Math.Max(0, Span(scroll.Extent) - Span(scroll.Viewport));
        double next = Math.Clamp((_horizontalDrag ? offset.X : offset.Y) + step, 0, max);
        scroll.Offset = _horizontalDrag ? offset.WithX(next) : offset.WithY(next);
        ShowDropLine(_dragPos);   // the item under the pointer changed without the pointer moving
    }

    private void OnFilmStripPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_frameDragActive) e.Handled = true;   // this release finished a drag, not a click
        EndFrameDrag(commit: true, drop: e.GetPosition(DragList));
    }

    /// <summary>
    /// Finish (or abandon) a reorder. <paramref name="commit"/> is false when the gesture was
    /// interrupted — a lost capture or a button we never saw released — in which case the roll is
    /// left exactly as it was rather than reordered from a stale pointer position.
    /// </summary>
    private void EndFrameDrag(bool commit, Point? drop = null)
    {
        bool wasDragging = _frameDragActive;
        int from = _dragFrom;
        _dragFrom = -1;
        _frameDragActive = false;
        _dragScroll?.Stop();
        DragLine.IsVisible = false;
        if (!wasDragging || !commit || drop is not { } pos || from < 0) return;
        if (DropTarget(pos) is { } to) Vm?.MoveFrame(from, to);
    }

    /// <summary>Position the insertion line for a pointer at <paramref name="p"/>.</summary>
    private void ShowDropLine(Point p)
    {
        if (NearestItem(p) is not { } hit) { DragLine.IsVisible = false; return; }
        (ListBoxItem item, bool after) = hit;
        Point origin = item.TranslatePoint(default, DragList) ?? default;
        double edge = Axis(origin) + (after ? Span(item.Bounds.Size) : 0) - 1;
        DragLine.Margin = _horizontalDrag ? new Thickness(edge, 2, 0, 2) : new Thickness(6, edge, 6, 0);
        DragLine.IsVisible = true;
    }

    /// <summary>The insertion point (a gap between frames, 0..Count) a drop at <paramref name="p"/>
    /// means, or null if the pointer is not over the strip's items at all. This is the same gap the
    /// drop line was drawn in, so what the user saw is what they get.</summary>
    private int? DropTarget(Point p)
    {
        if (NearestItem(p) is not { } hit) return null;
        if (hit.Item.DataContext is not Models.RollFrame frame || Vm is null) return null;
        int idx = Vm.Frames.IndexOf(frame);
        return idx < 0 ? null : Vm.FilmstripSelection.ComputeInsertionGap(idx, hit.After);
    }

    /// <summary>
    /// The strip item nearest <paramref name="p"/>, and whether the pointer sits in its lower half
    /// (so the frame belongs after it). Falls back to the closest item vertically when the pointer
    /// is in the padding between two, which is where a slow drag spends much of its time.
    /// </summary>
    private (ListBoxItem Item, bool After)? NearestItem(Point p)
    {
        ListBoxItem? best = null;
        double bestDist = double.MaxValue;
        bool after = false;
        foreach (ListBoxItem item in DragList.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (!item.IsVisible || item.Bounds.Height <= 0) continue;
            Point origin = item.TranslatePoint(default, DragList) ?? default;
            double start = Axis(origin), end = start + Span(item.Bounds.Size);
            double dist = Math.Abs(Axis(p) - Math.Clamp(Axis(p), start, end));
            if (dist >= bestDist) continue;
            bestDist = dist;
            best = item;
            after = InsertAfter(p, new Rect(origin, item.Bounds.Size), _horizontalDrag);
        }
        return best is null ? null : (best, after);
    }

    private async void OnHelpClick(object? sender, RoutedEventArgs e) => await InfoDialog.Help().ShowDialog(this);
    private async void OnAboutClick(object? sender, RoutedEventArgs e) => await InfoDialog.About().ShowDialog(this);

    // ── Geometry button handlers ────────────────────────────────────────────────
    // Orientation buttons. The ViewModel turns the STORED crop with the frame; these also turn
    // the in-progress draft and the locked ratio, so an edit in flight survives a 90° turn
    // instead of snapping back to the pre-turn shape.
    private void OnApplyGeometryClick(object? sender, RoutedEventArgs e) => Vm?.ApplyGeometryToFrames();
    private void OnRestoreAutoCropRecoveryClick(object? sender, RoutedEventArgs e)
    {
        ExitMode(); Vm?.RestoreAutoCropRecovery();
    }
    private async void OnAutoCropCurrentClick(object? sender, RoutedEventArgs e) => await AutoCrop135Async(false);
    private async void OnAutoCropRollClick(object? sender, RoutedEventArgs e) => await AutoCrop135Async(true);
    private void OnCancelAutoCropClick(object? sender, RoutedEventArgs e) => Vm?.CancelAutoCrop();
    private async Task AutoCrop135Async(bool wholeRoll)
    {
        if (Vm is null) return;
        var mode = Vm.AutoCropIncludeSprockets ? FilmCropMode.WithSprockets : FilmCropMode.ImageArea;
        ExitMode();
        Vm.AllowAutoCropSuggestions = false;
        await Vm.AutoCrop135Async(mode, wholeRoll);
        SyncCropPreset(Vm);
    }

    private void OnApplyCropClick(object? sender, RoutedEventArgs e)
    {
        if (_mode == SampleMode.Crop) CommitCrop();
        Vm?.ApplyCropToFrames();
    }

    private void CancelActiveCropDrag()
    {
        if (!_dragging || _mode != SampleMode.Crop) return;
        _dragging = false;
        _cropHandle = null;
        _cropDragStart = default;
        ReleaseOverlayPointer();
    }

    private void OnRotateCwClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { IsFilmCalibrationOpen: true } calibration)
        {
            calibration.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Right);
            return;
        }
        CancelActiveCropDrag();
        if (Vm is { } vm) _cropDraft = vm.RotateCw(_cropDraft);
        InvertCropAspect();
        RenderCropFrame();
    }

    private void OnRotateCcwClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { IsFilmCalibrationOpen: true } calibration)
        {
            calibration.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Left);
            return;
        }
        CancelActiveCropDrag();
        if (Vm is { } vm) _cropDraft = vm.RotateCcw(_cropDraft);
        InvertCropAspect();
        RenderCropFrame();
    }

    private void OnFlipHClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { IsFilmCalibrationOpen: true } calibration)
        {
            calibration.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Horizontal);
            return;
        }
        CancelActiveCropDrag();
        if (Vm is { } vm) _cropDraft = vm.FlipHorizontal(_cropDraft);
        RenderCropFrame();
    }

    private void OnFlipVClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { IsFilmCalibrationOpen: true } calibration)
        {
            calibration.ApplyOrientationActionToScope(MainViewModel.OrientationAction.Vertical);
            return;
        }
        CancelActiveCropDrag();
        if (Vm is { } vm) _cropDraft = vm.FlipVertical(_cropDraft);
        RenderCropFrame();
    }

    /// <summary>A quarter turn puts a 4:3 format on its side, so the lock becomes 3:4. Without
    /// this the next handle drag would snap the just-turned frame back to landscape.</summary>
    private void InvertCropAspect()
    {
        if (_cropAspect is double a && a > 0) _cropAspect = 1.0 / a;
    }
    private void OnClearCropClick(object? sender, RoutedEventArgs e)
    {
        if (IsCropPanelOpen) ExitMode();
        Vm?.ClearCrop();
        // Reset the preset too. Leaving it showing "6x6" with no crop applied means the next
        // free-hand drag is still locked to 1:1 for a ratio the user can no longer see.
        // Index 0 is 自由, whose handler only clears _cropAspect — it applies no crop.
        CropPresetCombo.SelectedIndex = 0;
        // The frame just got BIGGER under a zoom and pan measured against the cropped one — the
        // mirror of the CommitCrop case.
        ResetZoom();
    }

    private void OnResetCropToSplitCellClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CanResetCropToSplitCell: true } vm) return;
        if (IsCropPanelOpen) ExitMode();
        vm.ResetCropToSplitCell();
        CropPresetCombo.SelectedIndex = 0;
        ResetZoom();
    }

    /// <summary>Pick an aspect preset: lock the crop drag ratio and drop a centred crop of that ratio.</summary>
    private void OnCropPresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingCropPreset) return;
        // Fires during XAML init before named fields exist — read the index off the sender.
        if (sender is not ComboBox combo) return;
        int idx = combo.SelectedIndex;
        if (idx < 0 || idx >= CropAspects.Length) return;
        CancelActiveCropDrag();
        _cropAspect = CropAspects[idx];
        if (Vm?.HasImage != true) return;
        if (_cropAspect is null)
        {
            // 自由: keep whatever frame is on screen, just stop locking the ratio.
            if (_mode == SampleMode.Crop) RenderCropFrame();
            return;
        }
        // Picking a format ARMS the crop tool and puts a frame up — it no longer commits a crop
        // outright. The user then drags it over the picture and confirms.
        if (_mode != SampleMode.Crop)
        {
            // Seeds _cropDraft from the applied crop when there is one, which is what
            // ReseedCropDraftFromCurrent then re-shapes to the chosen ratio.
            EnterMode(SampleMode.Crop, Loc.T("裁切：拖动框内移动位置，拖角/拖边改变大小（选了预设则锁定比例）。回车应用，Esc 取消。"), useNegative: false);
        }
        // Re-shape whatever frame is up to the new ratio, keeping its longest edge and its
        // centre, instead of discarding the user's placement for a fresh centred box.
        ReseedCropDraftFromCurrent();
    }

    private bool IsDustMode => _mode is SampleMode.DustAdd or SampleMode.DustErase;

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", EntryPoint = "GetCursorPos", ExactSpelling = true)]
    private static extern bool GetCursorPos(out CursorPoint point);

    private void PollDustCursor()
    {
        if (!IsDustMode || !IsActive || !WindowsPreview.IsPresenterAvailable ||
            !GetCursorPos(out CursorPoint cursor)) return;
        PixelPoint origin = Overlay.PointToScreen(new Point(0, 0));
        double scale = RenderScaling * _zoom;
        Point position = new((cursor.X - origin.X) / scale, (cursor.Y - origin.Y) / scale);
        if (_lastDustCursorPosition == position && DustBrushRing.IsVisible) return;
        _lastDustCursorPosition = position;
        UpdateDustBrushRing(position);
        if (_dragging && NormFromOverlay(position) is { } normal &&
            normal.X is >= 0 and <= 1 && normal.Y is >= 0 and <= 1)
            PaintDustSegment(normal);
    }

    private void QueueDustPresentation()
    {
        if (ActivePreview?.IsPresenterAvailable != true || _windowsPresentationClosed) return;
        _dustPresentationDirty = true;
        RequestDustAnimationFrame();
    }

    private void RequestDustAnimationFrame()
    {
        if (_dustAnimationFramePending || _windowsPresentationClosed ||
            (!_dustPresentationDirty && (!IsDustMode || !IsActive))) return;
        _dustAnimationFramePending = true;
        RequestAnimationFrame(OnDustAnimationFrame);
    }

    private void OnDustAnimationFrame(TimeSpan timestamp)
    {
        _dustAnimationFramePending = false;
        if (_windowsPresentationClosed) return;
        PollDustCursor();
        if (_dustPresentationDirty)
        {
            _dustPresentationDirty = false;
            QueueWindowsPresentation();
        }
        if (IsDustMode && IsActive && WindowsPreview.IsPresenterAvailable)
            RequestDustAnimationFrame();
    }

    private void OnNativePreviewPointerMoved(WindowsPreviewInputPoint point)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnNativePreviewPointerMoved(point));
            return;
        }
        double scale = RenderScaling;
        TrackPointer(new Point(point.X / scale, point.Y / scale));
        if (!IsDustMode) return;
        Point? overlayPoint = WindowsPreview.TranslatePoint(
            new Point(point.X / scale, point.Y / scale), Overlay);
        if (overlayPoint is not { } position) return;
        UpdateDustBrushRing(position);
        if (_dragging && NormFromOverlay(position) is { } normal &&
            normal.X is >= 0 and <= 1 && normal.Y is >= 0 and <= 1)
            PaintDustSegment(normal);
    }

    private void UpdateDustBrushRing(Point overlayPoint)
    {
        Point? normal = IsDustMode && !IsDustComparing ? NormFromOverlay(overlayPoint) : null;
        if (normal is not { } n || n.X < 0 || n.X > 1 || n.Y < 0 || n.Y > 1 ||
            LetterboxRect() is not { } box || Vm is not { } vm)
        {
            if (DustBrushRing.IsVisible)
            {
                DustBrushRing.IsVisible = false;
                QueueDustPresentation();
            }
            return;
        }

        double radius = vm.DustBrushRadiusOnDisplay(n.X, n.Y, box.Width, box.Height);
        if (radius <= 0) return;
        _manualDust.Cursor(n);
        Canvas.SetLeft(DustBrushRing, overlayPoint.X - radius);
        Canvas.SetTop(DustBrushRing, overlayPoint.Y - radius);
        DustBrushRing.Width = radius * 2;
        DustBrushRing.Height = radius * 2;
        DustBrushRing.StrokeThickness = 1.5 / Math.Max(_zoom, 1e-6);
        DustBrushRing.IsVisible = true;
        QueueDustPresentation();
    }

    private void PaintDustSegment(Point normal)
    {
        if (Vm is not { } vm || LetterboxRect() is not { } box) return;
        Point start = _dustStrokeLast ?? normal;
        double dx = (normal.X - start.X) * box.Width;
        double dy = (normal.Y - start.Y) * box.Height;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        if (_dustStrokeLast is not null && distance * _zoom < 0.5) return;
        double radius = vm.DustBrushRadiusOnDisplay(normal.X, normal.Y, box.Width, box.Height);
        int samples = Math.Max(1, (int)Math.Ceiling(distance / Math.Max(1.0, radius * 0.55)));
        for (int i = 1; i <= samples; i++)
        {
            double t = i / (double)samples;
            double x = start.X + (normal.X - start.X) * t;
            double y = start.Y + (normal.Y - start.Y) * t;
            _dustStrokeSamples.Add(new Point(x, y));
            Point position = new(box.X + x * box.Width, box.Y + y * box.Height);
            if (_dustStrokeTrail.Count == 0 ||
                Point.Distance(_dustStrokeTrail[^1].Centre, position) * _zoom >= 3.0)
            {
                _dustStrokeTrail.Add((position, radius));
                DustStrokePath.Points.Add(position);
                DustStrokePath.StrokeThickness = radius * 2 / Math.Max(_zoom, 1e-6);
                DustStrokePath.IsVisible = _dustStrokeTrail.Count > 1;
                if (_dustStrokeTrail.Count > 1) DustStrokeStart.IsVisible = false;
                if (_dustStrokeTrail.Count == 1)
                {
                    Canvas.SetLeft(DustStrokeStart, position.X - radius);
                    Canvas.SetTop(DustStrokeStart, position.Y - radius);
                    DustStrokeStart.Width = radius * 2;
                    DustStrokeStart.Height = radius * 2;
                    DustStrokeStart.IsVisible = true;
                }
            }
        }
        _manualDust.Append(normal);
        _dustStrokeLast = normal;
        QueueDustPresentation();
    }

    private void EndDustStroke()
    {
        if (_dustReviewDraft is not null && _dustStrokeSamples.Count > 0)
            EditDustReviewStroke(_dustStrokeSamples, restore: _mode == SampleMode.DustErase);
        else _manualDust.Finish(_dustStrokeSamples, _mode == SampleMode.DustErase);
        _dustStrokeLast = null;
        _dustStrokeSamples.Clear();
        _dustStrokeTrail.Clear();
        DustStrokePath.Points.Clear();
        DustStrokePath.IsVisible = false;
        DustStrokeStart.IsVisible = false;
        QueueDustPresentation();
    }

    private void OnOverlayExited(object? sender, PointerEventArgs e)
    {
        if (!_dragging)
        {
            _manualDust.Cursor(null);
            DustBrushRing.IsVisible = false;
            QueueDustPresentation();
        }
    }

    // ── Rubber-band drag on the overlay ─────────────────────────────────────────
    private void CaptureOverlayPointer(IPointer pointer)
    {
        _overlayPointer = pointer;
        pointer.Capture(Overlay);
    }

    private void ReleaseOverlayPointer()
    {
        var pointer = _overlayPointer;
        _overlayPointer = null;
        if (ReferenceEquals(pointer?.Captured, Overlay)) pointer.Capture(null);
    }

    private void EndOverlayGesture()
    {
        FinishComposition(false);
        _panning = false;
        _dragging = false;
        EndDustStroke();
        ReleaseOverlayPointer();
        SelRect.IsVisible = SelLine.IsVisible = false;
        UpdatePanCursor();
    }

    private void OnOverlayPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsDustComparing) return;
        var props = e.GetCurrentPoint(Overlay).Properties;
        if (props.IsLeftButtonPressed && e.ClickCount == 2 && CanInspect && !IsLoupeActive)
        {
            EndOverlayGesture();
            ToggleInspection(e.GetPosition(ViewPort));
            e.Handled = true;
            return;
        }
        // Pan on middle drag from any mode, and on LEFT drag while browsing — left-drag is what
        // people actually reach for, and with no sampling tool armed it had no other job.
        // Right-drag used to pan too; that is now the preview's context menu (适合窗口 / 负片 /
        // 裁切 / 背景色 …) and left-drag already covers the gesture.
        bool panGesture = props.IsMiddleButtonPressed
                          || (props.IsLeftButtonPressed && (_mode is SampleMode.None or SampleMode.DarkroomCrop || (_spaceHeld && CanPan())));
        if (panGesture)
        {
            if (_panning || _dragging) EndOverlayGesture();
            Overlay.Focusable = true;
            Overlay.Focus();
            if (CanPan())
            {
                _panning = true;
                _panLast = e.GetPosition(ViewPort);
                CaptureOverlayPointer(e.Pointer);
                UpdatePanCursor();
            }
            e.Handled = true;
            return;
        }
        if (_mode is SampleMode.None or SampleMode.DarkroomCrop || Vm is null || PreviewBitmap is null) return;
        _dragStart = e.GetPosition(Overlay);

        if (_mode == SampleMode.Crop)
        {
            // Grab a handle, the interior, or start a fresh rectangle. No rubber band here —
            // the frame itself is the thing being edited and it survives the release.
            if (NormFromOverlay(_dragStart) is not { } n) return;
            _cropHandle = CropHitHandle(_dragStart) ?? "new";
            if (!double.IsFinite(n.X) || !double.IsFinite(n.Y)) return;
            (double X, double Y, double W, double H) startRect = default;
            if (_cropHandle == "new")
            {
                n = new Point(Math.Clamp(n.X, 0, 1), Math.Clamp(n.Y, 0, 1));
                _cropDraft = startRect = (n.X, n.Y, 0, 0);
            }
            else if (_cropDraft is { } existing)
                startRect = CropDraftGeometry.TryClampToUnit(existing) ?? default;
            // Capture the oriented frame size once at pointer-down (only for aspect-locked drags)
            // so pointer-move never probes source file metadata on the UI thread.
            (int W, int H)? frameSize = CropDraftGeometry.NeedsFrameSize(_cropHandle, _cropAspect)
                ? Vm?.CropFrameSize
                : null;
            _cropDragStart = new((n.X, n.Y), startRect, frameSize);
            _dragging = true;
            CaptureOverlayPointer(e.Pointer);
            return;
        }

        if (_mode is SampleMode.DustAdd or SampleMode.DustErase)
        {
            if (!props.IsLeftButtonPressed || _dustReviewOperation is not null) return;
            if (_dustReviewDraft is not null && _dustView != DustView.Mask) SetDustView(DustView.Mask);
            if (NormFromOverlay(_dragStart) is not { } normal ||
                normal.X < 0 || normal.X > 1 || normal.Y < 0 || normal.Y > 1) return;
            if (_dustReviewDraft is null && _mode == SampleMode.DustAdd && _manualDust.Press(normal, e.KeyModifiers))
            { e.Handled = true; return; }
            _dragging = true;
            _dustStrokeLast = null;
            PaintDustSegment(normal);
            UpdateDustBrushRing(_dragStart);
            CaptureOverlayPointer(e.Pointer);
            return;
        }

        _dragging = true;
        if (IsLineMode(_mode))
        {
            SelLine.StartPoint = _dragStart;
            SelLine.EndPoint = _dragStart;
            SelLine.IsVisible = true;
        }
        else
        {
            Canvas.SetLeft(SelRect, _dragStart.X);
            Canvas.SetTop(SelRect, _dragStart.Y);
            SelRect.Width = 0;
            SelRect.Height = 0;
            SelRect.IsVisible = true;
        }
        CaptureOverlayPointer(e.Pointer);
    }

    private void OnOverlayMoved(object? sender, PointerEventArgs e)
    {
        Point pointer = e.GetPosition(Overlay);
        if (_composition is { } drag && e.Pointer == _overlayPointer)
        {
            if (!CanEdgeRotate) { FinishComposition(false); return; }
            var delta = pointer - drag.Start;
            if (drag.Angle is double angle)
            {
                if (delta.X * delta.X + delta.Y * delta.Y > 4 || Vm?.Rotation != angle)
                    Vm?.SetDarkroomRotationLive(DarkroomOpticalCropMath.ComputeEdgeRotation(angle, drag.Box.Center,
                        drag.Start, pointer, e.KeyModifiers.HasFlag(KeyModifiers.Shift), MainViewModel.StraightenLimit));
                return;
            }
            if (!CanCompose) { FinishComposition(false); return; }
            Vm?.PanDarkroomOpticalCrop(delta.X / drag.Box.Width, delta.Y / drag.Box.Height);
            return;
        }
        if (_panning)
        {
            Point cur = e.GetPosition(ViewPort);
            _pan = new Point(_pan.X + (cur.X - _panLast.X), _pan.Y + (cur.Y - _panLast.Y));
            _panLast = cur;
            ApplyTransform();
            return;
        }
        if (IsDustMode)
        {
            UpdateDustBrushRing(pointer);
            if (_dragging)
            {
                if (NormFromOverlay(pointer) is { } dust &&
                    dust.X >= 0 && dust.X <= 1 && dust.Y >= 0 && dust.Y <= 1)
                    PaintDustSegment(dust);
                else
                    _dustStrokeLast = null;
            }
            return;
        }
        // Crop mode: hovering shows which handle is under the cursor; dragging edits the frame.
        if (_mode == SampleMode.Crop)
        {
            Point pc = e.GetPosition(Overlay);
            if (!_dragging || _cropHandle is null)
            {
                // Reference-compared before assigning, exactly as UpdatePanCursor does: setting
                // the property re-runs Avalonia's cursor plumbing even when nothing changed.
                Cursor want = CropCursorFor(CropHitHandle(pc));
                if (!ReferenceEquals(Overlay.Cursor, want)) Overlay.Cursor = want;
                return;
            }
            if (NormFromOverlay(pc) is { } nm) { ApplyCropDrag(nm); RenderCropFrame(); }
            return;
        }

        if (!_dragging) return;
        Point p = e.GetPosition(Overlay);
        if (IsLineMode(_mode))
        {
            SelLine.EndPoint = p;
            QueueWindowsPresentation();
            return;
        }
        Canvas.SetLeft(SelRect, Math.Min(p.X, _dragStart.X));
        Canvas.SetTop(SelRect, Math.Min(p.Y, _dragStart.Y));
        SelRect.Width = Math.Abs(p.X - _dragStart.X);
        SelRect.Height = Math.Abs(p.Y - _dragStart.Y);
        QueueWindowsPresentation();
    }

    private void OnOverlayReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_composition != null && e.Pointer == _overlayPointer) { FinishComposition(true); return; }
        // Panning moved the visible region, so the patch no longer covers what is on screen —
        // re-ask on RELEASE, not per move: a pan is hundreds of events and each one would
        // cancel and restart a render that never finishes.
        if (_panning)
        {
            _panning = false; ReleaseOverlayPointer(); UpdatePanCursor();
            SyncSharpPatch();
            return;
        }
        if (!_dragging) return;
        Point end = e.GetPosition(Overlay);
        SampleMode mode = _mode;

        // Finish a dust gesture before releasing capture. PointerCaptureLost also finalises an
        // interrupted stroke; releasing first would make a normal stroke commit there and then
        // treat the release position as a second edit.
        if (mode is SampleMode.DustAdd or SampleMode.DustErase)
        {
            if (NormFromOverlay(end) is { } point && point.X >= 0 && point.X <= 1 && point.Y >= 0 && point.Y <= 1)
                PaintDustSegment(point);
            EndDustStroke();
            _dragging = false;
            ReleaseOverlayPointer();
            return;
        }

        _dragging = false;
        ReleaseOverlayPointer();
        SelRect.IsVisible = false;
        SelLine.IsVisible = false;

        if (mode == SampleMode.Crop)
        {
            // A drag that produced nothing (a stray click on the background) leaves no frame,
            // rather than a degenerate sliver that cannot be grabbed again.
            if (_cropHandle == "new" && _cropDraft is { } d && (d.W < CropDraftGeometry.MinDragExtent || d.H < CropDraftGeometry.MinDragExtent))
                _cropDraft = null;
            _cropHandle = null;
            RenderCropFrame();
            return;
        }

        if (IsLineMode(mode))
        {
            ExitMode();
            double? deg = StraightenAngle(_dragStart, end, vertical: mode == SampleMode.StraightenV);
            if (deg is double d && Vm is not null) Vm.ApplyStraightenAngle(d);
            else if (Vm is not null) Vm.StatusText = Loc.T("拉线太短，未取到角度——请沿参考边拉长一些。");
            return;
        }

        var rect = ToNormalisedRect(_dragStart, end);
        // BEFORE ExitMode, which restores the positive view and with it clears the negative flag.
        // The rect was drawn on the ORIENTED negative, so it has to come back into the raw
        // buffer's axes while the view that produced it is still the one on screen — mapping it
        // after the teardown asks a positive-view question about a negative-view drag and the
        // turn is silently skipped.
        if (rect is { } r && Vm is not null) rect = Vm.UnorientNegativeSampleRect(r);
        ExitMode();
        if (rect is null || Vm is null)
        {
            if (mode is SampleMode.MeterGrey or SampleMode.MeterShadow && Vm?.IsMeterActive == true)
                EnterMode(mode, Vm.MeterReport, false);
            return;
        }

        // Backstop. This runs inside Avalonia's pointer dispatch: anything that escapes here
        // unwinds past the message loop and kills the process, taking every unsaved edit in the
        // roll with it. The samplers guard themselves too; this is the guarantee that no future
        // one can regress that. A rejected sample is a status line, never a lost session.
        try
        {
            switch (mode)
            {
                case SampleMode.FilmBase: Vm.SampleFilmBase(rect.Value); break;
                case SampleMode.DMax: Vm.SampleDMax(rect.Value); break;
                case SampleMode.NeutralGrey: Vm.SampleNeutralGrey(rect.Value); break;
                case SampleMode.MeterGrey:
                case SampleMode.MeterShadow:
                    Vm.SampleMeter(rect.Value, mode == SampleMode.MeterShadow);
                    if (Vm.MeterState is MainViewModel.MeterStep.Shadow or MainViewModel.MeterStep.Grey)
                        EnterMode(Vm.MeterState == MainViewModel.MeterStep.Shadow ? SampleMode.MeterShadow : SampleMode.MeterGrey,
                            Vm.MeterReport, false);
                    break;
                case SampleMode.Place470:
                case SampleMode.Place445:
                case SampleMode.MatchPrint:
                    Vm.PlaceCinemaPatch(rect.Value, mode == SampleMode.Place470 ? 470 : mode == SampleMode.Place445 ? 445 : 0);
                    break;
                case SampleMode.DisplayNeutral:
                    if (Vm.IsCinemaDiWorkflow) Vm.SampleDiNeutral(rect.Value);
                    else Vm.SampleDisplayNeutral(rect.Value);
                    break;
                case SampleMode.Black: Vm.SampleBlack(rect.Value); break;
                case SampleMode.White: Vm.SampleWhite(rect.Value); break;
            }
        }
        catch (Exception ex) { Vm.StatusText = Loc.T("采样失败：") + ex.Message; }
    }

    /// <summary>
    /// The rotation (clockwise degrees) that lands the drawn line on the horizontal or vertical
    /// axis. Port of preview_widget.py::_straighten_angle.
    ///
    /// The line's screen angle is θ = atan2(dy, dx); screen y points DOWN, so a positive θ is
    /// clockwise — the same sense <see cref="OpenRevelare.Core.Geometry.ApplyRotation"/> uses, so the
    /// result drops straight into 拉直 with no sign juggling. Rotating the image by φ adds φ to the
    /// line's angle, so landing on a target axis needs φ = target − θ.
    ///
    /// Horizontal target is 0°, but θ is first folded into (−90, 90] so a line drawn right-to-left
    /// is the same line as left-to-right. Vertical picks whichever of ±90° is nearer, then folds
    /// the same way — both keep the correction the SHORT way round, so dragging along a doorframe
    /// never asks for a 178° spin.
    ///
    /// No conversion from screen to image space is needed: the preview is letterboxed with a
    /// uniform scale and zoomed with another, and neither changes an angle.
    /// </summary>
    /// <returns>Degrees, or null when the drag was too short to have a meaningful direction.</returns>
    private static double? StraightenAngle(Point a, Point b, bool vertical)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        if (Math.Abs(dx) < 2 && Math.Abs(dy) < 2) return null;

        double theta = Math.Atan2(dy, dx) * 180.0 / Math.PI;
        double phi;
        if (!vertical)
        {
            if (theta > 90.0) theta -= 180.0;
            else if (theta <= -90.0) theta += 180.0;
            phi = -theta;
        }
        else
        {
            double target = Math.Abs(theta - 90.0) <= Math.Abs(theta + 90.0) ? 90.0 : -90.0;
            phi = target - theta;
            if (phi > 90.0) phi -= 180.0;
            else if (phi <= -90.0) phi += 180.0;
        }
        return Math.Clamp(phi, -45.0, 45.0);
    }

    /// <summary>Map two overlay points to a normalised (x,y,w,h) rect in image space,
    /// undoing the Uniform letterbox (the bitmap is centred and scaled to fit).</summary>
    private (double X, double Y, double W, double H)? ToNormalisedRect(Point a, Point b)
    {
        if (PreviewBitmap is not { } bmp) return null;
        double iw = bmp.PixelSize.Width, ih = bmp.PixelSize.Height;
        double cw = Overlay.Bounds.Width, ch = Overlay.Bounds.Height;
        if (iw <= 0 || ih <= 0 || cw <= 0 || ch <= 0) return null;

        double scale = Math.Min(cw / iw, ch / ih);
        double dispW = iw * scale, dispH = ih * scale;
        double offX = (cw - dispW) / 2, offY = (ch - dispH) / 2;

        double x0 = (Math.Min(a.X, b.X) - offX) / dispW;
        double y0 = (Math.Min(a.Y, b.Y) - offY) / dispH;
        double w = Math.Abs(b.X - a.X) / dispW;
        double h = Math.Abs(b.Y - a.Y) / dispH;

        double x1 = Math.Clamp(x0 + w, 0, 1), y1 = Math.Clamp(y0 + h, 0, 1);
        x0 = Math.Clamp(x0, 0, 1); y0 = Math.Clamp(y0, 0, 1);
        w = x1 - x0; h = y1 - y0;
        if (w < 0.005 || h < 0.005) return null;
        return (x0, y0, w, h);
    }

    // ── Import / export (file pickers need the window's StorageProvider) ─────────
    private async void OnOpenClick(object? sender, RoutedEventArgs e) => await ImportNewRollAsync();

    /// <summary>The single 新建卷 path — 文件 菜单, Ctrl+N, and the 图库's leading tile all land
    /// here. Ends in 修片, because importing a roll is a request to start working on it.</summary>
    private Task ImportNewRollAsync() => ImportNewRollAsync(initialPaths: null);

    internal async Task ImportNewRollAsync(IEnumerable<string>? initialPaths)
    {
        if (Vm is null) return;
        var dlg = new ImportDialog();
        if (initialPaths is not null)
            foreach (string path in initialPaths)
                if (!dlg.Files.Contains(path)) dlg.Files.Add(path);
        bool ok = await dlg.ShowDialog<bool>(this);
        if (!ok || dlg.Result is not { } cfg) return;

        await ImportConfigurationAsync(cfg);
    }

    private async Task ImportConfigurationAsync(Models.ImportConfig cfg)
    {
        if (Vm is not { } vm) return;

        bool loaded = await _importWorkflow.RunImportConfigurationAsync<Models.ImportConfig, Catalog.Roll>(cfg,
            config => config.Paths.Count > 0
                && System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(config.Paths[0])) is { } dir
                && Catalog.InFolder(dir).FirstOrDefault() is { Missing: false } existing ? existing : null,
            async existing =>
            {
                bool makeNew = false;
                await new InfoDialog(Loc.T("这个文件夹已经有一卷了"),
                        Loc.F($"「{existing.Title}」（{existing.FrameCount} 帧）的工程就在这个文件夹里。\n\n打开它可以接着上次的调整继续；仍然新建会得到一卷全新的、参数从头开始的卷，两者互不影响。"))
                    .WithAction(Loc.T("仍然新建"), Loc.T("打开已有的卷"), () => makeNew = true)
                    .ShowDialog(this);
                return makeNew;
            },
            async existing =>
            {
                await vm.OpenRollAsync(existing);
                vm.EnterDevelop();
            },
            PrepareCaptureWorkflowAsync,
            RunSplitPrePassAsync,
            vm.LoadRollWithConfigAsync,
            onRollbackCapture: RollbackCapture);
        if (!loaded) return;
        // LoadRollWithConfigAsync can return early, e.g. if the outgoing roll cannot be saved.
        if (cfg.CaptureWorkflow is { } run && !ReferenceEquals(vm.ActiveCaptureWorkflow, run))
        {
            RollbackCapture(cfg);
            return;
        }
        vm.EnterAfterNewImport();
    }

    private Task<bool> RunSplitPrePassAsync(ImportConfig cfg) =>
        Vm is { } vm ? StripWorkflowCoordinator.PrepareImportAsync(this, vm, cfg) : Task.FromResult(true);

    private void OnStripMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var frame = Vm?.CurrentFrame;
        SplitItem.IsEnabled = frame is { IsSourceMissing: false };
        bool isSplit = frame is not null && Vm!.SourceFrames(frame.Path).Any(f => f.Params.IsSplitFrame);
        RestoreStripItem.IsEnabled = isSplit;
        RestoreStripItem.IsVisible = isSplit;
    }

    private async void OnSplitStripClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { CurrentFrame: { } frame } vm) await StripWorkflowCoordinator.EditAsync(this, vm, frame);
    }

    private void OnRestoreStripClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { CurrentFrame: { } frame } vm) vm.ReplaceStrip(frame.Path, null, vm.SplitMargin);
    }

    // ── Module switch: 图库 ↔ 修片 ──────────────────────────────────────────────

    private async void OnLibraryModeClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.EnterLibraryAsync();
    }

    private void OnDevelopModeClick(object? sender, RoutedEventArgs e) => Vm?.EnterDevelop();

    private async void OnToggleModuleClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        if (Vm.IsLibraryMode) Vm.EnterDevelop();
        else await Vm.EnterLibraryAsync();
    }

    /// <summary>Open a roll picked on the wall, then switch to 修片 — the reason you clicked it.</summary>
    private async Task OnLibraryOpenRequested(ViewModels.RollCard card)
    {
        if (Vm is null || card.Roll is not { } roll) return;
        await Vm.OpenRollAsync(roll);
        Vm.EnterDevelop();
    }

    // ── Catalog: 重定位 / 扫盘 / 最近的卷 ───────────────────────────────────────

    /// <summary>A roll's negatives are missing. Offer to point it at their new folder.</summary>
    private async Task<string?> AskRelinkFolderAsync(int missing, string firstName)
    {
        bool go = false;
        await new InfoDialog(Loc.T("底片不在原来的位置"),
                Loc.F($"这一卷有 {missing} 个源文件找不到了，例如「{firstName}」。\n\n如果只是整体移动了文件夹，选中新位置即可按文件名重新对上；调整不会丢失。也可以先跳过，稍后再处理。"))
            .WithAction(Loc.T("选择文件夹…"), Loc.T("跳过"), () => go = true)
            .ShowDialog(this);
        if (!go) return null;

        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("底片现在在哪个文件夹"), AllowMultiple = false,
        });
        return dirs.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>Rebuild / extend the catalog from .ncproj files on disk.</summary>
    private async void OnScanFolderClick(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("扫描此文件夹下的工程（含子文件夹）"), AllowMultiple = false,
        });
        if (dirs.FirstOrDefault()?.TryGetLocalPath() is not { } root) return;

        int added = await Task.Run(() => Services.Catalog.Scan(root));
        if (Vm is not null && Vm.IsLibraryMode) await Vm.Library.RefreshAsync();
        await new InfoDialog(Loc.T("扫描完成"),
                added > 0 ? Loc.F($"已加入 {added} 卷。") : Loc.T("没有找到尚未登记的工程文件（.ncproj）。"))
            .ShowDialog(this);
    }

    // ── Catalog: 最近的卷 ───────────────────────────────────────────────────────

    /// <summary>
    /// Rebuild the 最近的卷 submenu each time the 文件 menu opens. Populated from the PARENT
    /// menu's open rather than its own: an empty submenu never opens, so a list built on its own
    /// SubmenuOpened would stay empty forever.
    /// </summary>
    private void OnFileMenuOpened(object? sender, RoutedEventArgs e)
    {
        var recent = Services.Catalog.Recent(10);
        RecentRollsMenu.Items.Clear();
        RecentRollsMenu.IsEnabled = recent.Count > 0;

        foreach (Services.Catalog.Roll roll in recent)
        {
            var item = new MenuItem
            {
                Header = roll.Missing ? roll.Title + Loc.T("（文件缺失）") : roll.Title,
                IsEnabled = !roll.Missing,
            };
            ToolTip.SetTip(item, Loc.F($"{roll.Subtitle}\n{roll.FrameCount} 帧 · {roll.ProjectPath}").TrimStart());
            item.Click += async (_, _) =>
            {
                if (Vm is null) return;
                await Vm.OpenRollAsync(roll);
                Vm.EnterDevelop();   // picking a roll means wanting to work on it
            };
            RecentRollsMenu.Items.Add(item);
        }
    }

    // ── Project open / save (.ncproj) ───────────────────────────────────────────
    private static readonly FilePickerFileType NcProjType =
        new(Loc.T("OpenRevelare 工程 (.ncproj)")) { Patterns = new[] { "*.ncproj" } };

    private async void OnOpenProjectClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("打开工程"), AllowMultiple = false,
            FileTypeFilter = new[] { NcProjType },
        });
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path is null) return;
        await Vm.OpenProjectAsync(path);
        Vm.EnterDevelop();
    }

    private async void OnSaveProjectClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("另存工程副本"), DefaultExtension = "ncproj",
            SuggestedFileName = Vm.CurrentRoll?.Title ?? "project",
            FileTypeChoices = new[] { NcProjType },
        });
        string? path = file?.TryGetLocalPath();
        if (path != null) await Vm.SaveProjectAsync(path);
    }

    private async void OnProjectDependenciesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CanInspectProjectDependencies: true } vm) return;
        string title = vm.CurrentRoll?.Title ?? "project";
        try
        {
            var entries = await vm.InspectProjectDependenciesAsync();
            if (_exitSave.IsClosePending || CloseApproved) return;
            if (!await new ProjectDependenciesDialog(title, entries).ShowDialog<bool>(this)) return;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T("导出依赖清单"), DefaultExtension = "json",
                SuggestedFileName = title + ".dependencies.json",
                FileTypeChoices = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } },
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            await Task.Run(() => ProjectDependencies.SaveManifest(path, title, entries));
            vm.StatusText = Loc.T("依赖清单已保存：") + System.IO.Path.GetFileName(path);
        }
        catch (Exception ex) { vm.StatusText = Loc.T("无法生成依赖清单：") + ex.Message; }
    }

    private async void OnArchiveProjectClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { CanInspectProjectDependencies: true, IsBusy: false } vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("选择归档存放位置（将在其中新建目录）"), AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        string destination = System.IO.Path.Combine(folder,
            "OpenRevelare-archive-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
        if (await vm.ArchiveProjectAsync(destination) is not { } project || _exitSave.IsClosePending || CloseApproved) return;
        await new InfoDialog(Loc.T("工程归档完成"),
            Loc.T("原片、已声明的校正文件和自定义 LUT 已复制到新目录。请保留整个目录；project.ncproj 使用相对路径，checksums.json 提供文件 SHA-256 校验值。当前卷继续在原位置保存，归档是操作开始时的编辑快照。")
            + "\n\n" + project).ShowDialog(this);
    }

    private void OnResetDiPrintGradeClick(object? sender, RoutedEventArgs e) => Vm?.ResetDiPrintGrade();

    private async void OnMigrateColorPipelineClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || !Vm.CanMigrateToDiV3) return;
        bool confirmed = false;
        await new InfoDialog(Loc.T("迁移色彩管线"), Vm.MigrationDialogText)
            // isDefault: false — this migration is one-way (the body text says so), so Enter
            // must not perform it. Esc still cancels, via CloseButton.IsCancel.
            .WithAction(Loc.T("迁移并重新渲染"), Loc.T("取消"), () => confirmed = true, isDefault: false)
            .ShowDialog(this);
        if (confirmed) await Vm.MigrateColorPipelineToV3Async();
    }

    // ── Roll management (add / virtual copy / remove) ───────────────────────────
    private async void OnAddImagesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("添加图像到当前卷"),
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("支持的底片文件")) { Patterns = ImageIo.OpenPatterns },
                // Always leave a way through: a filter that fails to match is otherwise a dead
                // end with no in-app remedy (see ImageIo.OpenPatterns on why it can happen).
                new FilePickerFileType(Loc.T("所有文件")) { Patterns = new[] { "*" } },
            },
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p != null).Cast<string>().ToList();
        if (paths.Count > 0) await Vm.AddImagesAsync(paths);
    }

    private void OnVirtualCopyClick(object? sender, RoutedEventArgs e) => Vm?.CreateVirtualCopies();
    private void OnRemoveFrameClick(object? sender, RoutedEventArgs e) => Vm?.RemoveFrames();
    private void OnSortFramesClick(object? sender, RoutedEventArgs e) => Vm?.SortFramesByName();

    private bool _photoExportDialogPending;

    private async Task RunPhotoExportDialogAsync(Func<MainViewModel, Task> export)
    {
        if (DustToolbar.IsVisible || _photoExportDialogPending || _exitSave.IsClosePending || CloseApproved ||
            Vm is not { HasImage: true, HasLongTask: false } vm)
            return;

        _photoExportDialogPending = true;
        try { await export(vm); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or NotSupportedException or COMException)
        {
            vm.StatusText = Loc.T("导出失败：") + ex.Message;
        }
        finally { _photoExportDialogPending = false; }
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e) =>
        await RunPhotoExportDialogAsync(ExportCurrentWithDialogAsync);

    private async Task ExportCurrentWithDialogAsync(MainViewModel vm)
    {
        // Options first, destination second: the format decides the extension the save dialog
        // should be offering, so asking for a filename first asks in the wrong order.
        // namePreview: the naming scheme decides the name this export is OFFERED below, so the
        // dialog shows what the scheme makes of this frame.
        var opts = new ExportDialog(rollMode: false, vm.CurrentOutputSpace, vm.ExportHdrLimitStops,
                                    pipelineVersion: vm.CurrentPipelineVersion, isPositiveFilm: vm.IsPositiveFilm,
                                    renderWorkflow: vm.RenderWorkflow, paperBorderPercent: vm.DarkroomBorderPercent,
                                    namePreview: vm.ExportNamePreview,
                                    sourceExifSummary: await ReadExportSourceSummaryAsync());
        if (!await ShowExportOptionsAsync(opts)) return;
        Models.ExportOptions opt = opts.Options;

        bool jpeg = opt.Format == Models.ExportFormat.Jpeg;
        bool heic = opt.Format == Models.ExportFormat.Heic;
        bool dng = opt.Format == Models.ExportFormat.Dng;
        bool floatTiff = opt.ExportLinear || opt.IsHdr;
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("导出正片"),
            DefaultExtension = opt.Extension.TrimStart('.'),
            // The name a roll export would have given this frame: one frame done by hand then sits
            // next to the batch instead of standing out. Still editable in the dialog.
            SuggestedFileName = vm.SuggestedExportName(opt),
            FileTypeChoices = new List<FilePickerFileType>
            {
                dng
                    ? new FilePickerFileType(Loc.T("线性 DNG")) { Patterns = new[] { "*.dng" } }
                    : heic
                    ? new FilePickerFileType(opt.IsHdr ? (opt.HeicAdaptiveHdr ? "Adaptive HDR HEIC (ISO gain map)" : "HDR HEIC (10-bit PQ)") : "HEIC")
                        { Patterns = new[] { "*.heic", "*.heif" } }
                    : jpeg
                    ? new FilePickerFileType(opt.WritesGainMap ? Loc.T("HDR JPEG（增益图）") : "JPEG")
                        { Patterns = new[] { "*.jpg", "*.jpeg" } }
                    : new FilePickerFileType(floatTiff ? "32-bit float TIFF" : "16-bit TIFF")
                        { Patterns = new[] { "*.tiff", "*.tif" } },
            },
        });
        if (file is null || _exitSave.IsClosePending || CloseApproved) return;
        string path = file.TryGetLocalPath() ?? throw new IOException(Loc.T("无法访问所选导出位置。"));
        await vm.ExportAsync(path, opt);
    }

    private async void OnAutoLensCorrectionCurrentClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.AutoLensCorrectionAsync(wholeRoll: false);
    }

    private async void OnAutoLensCorrectionRollClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.AutoLensCorrectionAsync(true);
    }

    private void OnDisableAutoLensCurrentClick(object? sender, RoutedEventArgs e) => Vm?.DisableAutoLensCorrection(false);
    private void OnDisableAutoLensRollClick(object? sender, RoutedEventArgs e) => Vm?.DisableAutoLensCorrection(true);

    private void OnSyncLensSelectedClick(object? sender, RoutedEventArgs e) => Vm?.SyncLensSliders(false);
    private void OnSyncLensRollClick(object? sender, RoutedEventArgs e) => Vm?.SyncLensSliders(true);
    private void OnResetLensCurrentClick(object? sender, RoutedEventArgs e) => Vm?.ResetLensSliders(false);
    private void OnResetLensRollClick(object? sender, RoutedEventArgs e) => Vm?.ResetLensSliders(true);

    private async void OnLoadLccClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("选择 LCC 平场参考图（RAW / TIFF）"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("平场图 (RAW / TIFF)")) { Patterns = ImageIo.OpenPatterns },
                new FilePickerFileType(Loc.T("所有文件")) { Patterns = new[] { "*" } },
            },
        });
        string? path = files.FirstOrDefault()?.TryGetLocalPath();
        if (path != null) await Vm.LoadLccAsync(path);
    }

    /// <summary>
    /// Asks for a print-film .cube. The view owns the dialog; the view-model owns what to do with
    /// the answer, including telling the user when the file will not load.
    /// </summary>
    internal static string LutPickerTitle(bool creative) =>
        creative ? Loc.T("选择显示域创意 LUT (.cube)") : Loc.T("选择 Cineon 印片 LUT (.cube)");

    private async Task<string?> PickPrintLutFileAsync(bool creative)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = LutPickerTitle(creative),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("3D LUT (.cube)")) { Patterns = new[] { "*.cube" } },
                new FilePickerFileType(Loc.T("所有文件")) { Patterns = new[] { "*" } },
            },
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> ReadExportSourceSummaryAsync()
    {
        string? path = Vm?.CurrentFrame?.Path;
        if (path is null) return null;
        try { return await Task.Run(() => SourceExif.Read(path)?.CaptureSummary); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Loc.T("源 EXIF 暂无法读取；关闭来源保留后仍可导出。");
        }
    }

    private async Task<bool> ShowExportOptionsAsync(ExportDialog dialog)
    {
        if (!await dialog.ShowDialog<bool>(this)) return false;

        // Avalonia completes ShowDialog from Closed before clearing the dialog's Owner.
        // Let that callback finish before AppKit attaches a picker sheet to the same window.
        if (OperatingSystem.IsMacOS())
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

        return IsVisible && !_exitSave.IsClosePending && !CloseApproved;
    }

    private async void OnExportRollClick(object? sender, RoutedEventArgs e) =>
        await RunPhotoExportDialogAsync(ExportRollWithDialogAsync);

    private async Task ExportRollWithDialogAsync(MainViewModel vm)
    {
        var opts = new ExportDialog(rollMode: true, vm.CurrentOutputSpace, vm.ExportHdrLimitStops,
                                    pipelineVersion: vm.CurrentPipelineVersion, isPositiveFilm: vm.IsPositiveFilm,
                                    renderWorkflow: vm.RenderWorkflow, paperBorderPercent: vm.DarkroomBorderPercent,
                                    namePreview: vm.ExportNamePreview,
                                    sourceExifSummary: await ReadExportSourceSummaryAsync(),
                                    frames: vm.Frames.ToArray());
        if (!await ShowExportOptionsAsync(opts)) return;
        Models.ExportOptions opt = opts.Options;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.F($"选择整卷导出目录（{opt.Summary()}）"),
            AllowMultiple = false,
        });
        using var folder = folders.FirstOrDefault();
        if (folder is null || _exitSave.IsClosePending || CloseApproved) return;
        string dir = folder.TryGetLocalPath() ?? throw new IOException(Loc.T("无法访问所选导出位置。"));
        await vm.ExportRollAsync(dir, opt);
        if (!_exitSave.IsClosePending && !CloseApproved) await ShowBatchExportReportAsync();
    }

    private async void OnBatchExportReportClick(object? sender, RoutedEventArgs e) => await ShowBatchExportReportAsync();

    private async Task ShowBatchExportReportAsync()
    {
        while (Vm is { HasLongTask: false, LastBatchExportJob: { } job } vm && !_exitSave.IsClosePending && !CloseApproved)
        {
            bool SameSource(string a, string b) => string.Equals(a, b,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            var dialog = new BatchExportReportDialog(job, path => vm.Frames.Any(f => SameSource(f.Path, path)));
            var action = await dialog.ShowDialog<BatchReportAction?>(this);
            if (action?.LocateSource is { } source)
            {
                var frame = vm.Frames.FirstOrDefault(f => SameSource(f.Path, source));
                if (frame is not null) vm.CurrentFrame = frame;
                return;
            }
            if (action?.Retry != true || DustToolbar.IsVisible) return;
            await vm.RetryBatchExportAsync();
        }
    }

    private async void OnContactSheetClick(object? sender, RoutedEventArgs e)
    {
        if (DustToolbar.IsVisible || Vm is null) return;

        // Build to show to only then ask where to save. Building costs a pass over the whole roll,
        // so the filename prompt has no business coming first.
        if (await Vm.BuildContactThumbsAsync() is not { } thumbs) return;
        var dlg = new ContactSheetDialog(thumbs.Sdr, Vm.Notes, hdrAvailable: thumbs.HasExtended);
        SheetStyle styleBefore = dlg.Style;
        SheetAspect aspectBefore = dlg.Aspect;
        SheetOrientation orientBefore = dlg.Orientation;
        bool confirmed = await dlg.ShowDialog<bool>(this) == true;
        // The dialog is also where the printed look, the page proportion and the roll's notes get
        // changed, and the catalog cover is drawn from all three — so it has to be redrawn whether
        // or not an export followed. (Notes already dirty the roll on their own; the other two
        // do not.)
        if (dlg.Style != styleBefore ||
            dlg.Aspect != aspectBefore || dlg.Orientation != orientBefore)
            Vm.OnSheetLayoutChanged();
        if (!confirmed) return;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("导出印样"),
            DefaultExtension = "jpg",
            SuggestedFileName = "contactsheet",
            // The HDR sheet is a different pair of files (D-031); the labels say which.
            FileTypeChoices = new List<FilePickerFileType>
            {
                new(dlg.WriteHdr ? "HDR JPEG (gain map)" : "JPEG") { Patterns = new[] { "*.jpg", "*.jpeg" } },
                new(dlg.WriteHdr ? "32-bit float TIFF" : "16-bit TIFF") { Patterns = new[] { "*.tiff", "*.tif" } },
            },
        });
        string? path = file?.TryGetLocalPath();
        if (path != null)
            await Vm.ExportContactSheetAsync(thumbs, dlg.WriteHdr, dlg.Style, dlg.Aspect, dlg.Orientation,
                dlg.ExportSize, path);
    }

    private void OnResetClick(object? sender, RoutedEventArgs e)
    {
        Vm?.ResetAdjustments();
    }

    private async void OnDeviceCalibrationClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new DeviceCalibrationDialog(applyToRoll: Vm?.CurrentFrame != null);
        await dialog.ShowDialog(this);
        if (dialog.SelectedFilmSystemProfile is { } profile && Vm is { } model)
            await ApplyFilmSystemProfileWithLockPromptAsync(model, profile);
    }

    internal async Task<bool> ApplyFilmSystemProfileWithLockPromptAsync(MainViewModel vm, FilmSystemProfile? profile)
    {
        if (vm.ActiveFilmSystemProfile?.Id == profile?.Id) return true;
        if (!vm.CalibrationLocked) return vm.TryApplyFilmSystemProfile(profile);
        bool accepted = false;
        await new InfoDialog(Loc.T("底片校准已锁定"),
            Loc.T("切换系统色卡将改变上游色彩输入并使当前底片校准失效。是否解锁底片校准并应用所选色卡？"))
            .WithAction(Loc.T("解锁并切换色卡"), Loc.T("取消"), () => accepted = true, isDefault: false)
            .ShowDialog(this);
        return accepted && vm.TryApplyFilmSystemProfile(profile, unlockIfLocked: true);
    }

    private void OnSwitchFilmSystemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || Vm is not { CurrentFrame: not null } vm) return;
        var menu = new MenuFlyout();
        void Add(string label, FilmSystemProfile? profile)
        {
            var item = new MenuItem { Header = (vm.ActiveFilmSystemProfile?.Id == profile?.Id ? "✓ " : "") + label };
            item.Click += async (_, _) => await ApplyFilmSystemProfileWithLockPromptAsync(vm, profile);
            menu.Items.Add(item);
        }
        Add(Loc.T("不使用系统色卡"), null);
        try
        {
            var store = DeviceCalibrationDialog.SystemStore();
            foreach (var profile in store.LoadAll())
                Add(Loc.F($"{profile.Name} · 验证 ΔE₀₀ {profile.Validation.ValidationMeanDeltaE00:F2}"), profile);
            if (store.LoadErrors.Length > 0) vm.StatusText = Loc.T("以下配置无法载入：") + string.Join("\n", store.LoadErrors);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vm.StatusText = ex.Message; }
        var manage = new MenuItem { Header = Loc.T("校准中心…") };
        manage.Click += OnDeviceCalibrationClick;
        menu.Items.Add(manage);
        menu.ShowAt(button);
    }

    private async void OnPreferencesClick(object? sender, RoutedEventArgs e) => await ShowPreferencesAsync();

    private async Task ShowPreferencesAsync(int initialCategory = 0)
    {
        if (_dustTraining.IsSyncingPreferences) return;
        await new PreferencesDialog(initialCategory, _dustTraining.ClearCacheAsync).ShowDialog(this);
        SyncQuickPreferenceControls();
        Vm?.RefreshViewingPreferences();
        await SyncDustTrainingPreferencesAsync();
    }

    private async void OnDocsClick(object? sender, RoutedEventArgs e)
        => await new DocDialog().ShowDialog(this);

    private async void OnFrameReportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        await new FrameReportDialog(BuildUnifiedDiagnostics()).ShowDialog(this);
    }

    /// <summary>
    /// Opens the drop-in LUT folder in the file manager, creating it first.
    ///
    /// CREATED ON DEMAND rather than at startup: an empty folder that appears for everyone is
    /// clutter for the majority who never add a LUT, while someone who chose this menu item is
    /// about to put a file in it. Creating it here also means the reveal never fails on a missing
    /// path, which is the one way this silently did nothing when it was tried the other way round.
    ///
    /// The picker refreshes when opened after files are copied into the folder.
    /// </summary>
    private async void OnManageLutLibraryClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dialog = new LutLibraryDialog(vm.LutFolderPath, vm.HdrEnabled,
            vm.CanChooseRenderWorkflow && vm.Frames.Count > 0 && !vm.IsLibraryMode,
            switchToCinemaDi: () => { vm.RenderWorkflow = RenderWorkflowMode.CinemaDi; vm.SelectedDiNode = 2; });
        try { await dialog.ShowDialog(this); }
        finally { vm.RefreshPrintLuts(); }
    }

    private void OnOpenLutFolderClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        string dir = Vm?.LutFolderPath ?? Services.Settings.LutDir;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            Process.Start(ShellFolderLauncher.Create(dir));

            if (Vm is { } vm)
                vm.StatusText = vm.IsCinemaDiWorkflow
                    ? Loc.F($"已打开 LUT 文件夹：{dir}。放入 .cube 后点击刷新即可在电影 DI 中使用。")
                    : vm.ShowPrintLutPicker
                        ? Loc.F($"已打开 LUT 文件夹：{dir}。放入 .cube 后重新展开「外观 LUT」列表即可生效。")
                        : Loc.F($"已打开 LUT 文件夹：{dir}。放入 .cube 后刷新 LUT 库，在电影 DI 工作流中即可使用。");
        }
        // A machine with no file manager is not worth a dialog, but the path still has to reach
        // the user — otherwise the menu item looks broken. The status bar carries it either way.
        catch (Exception ex)
        {
            Debug.WriteLine($"[lut-folder] {dir}: {ex.Message}");
            if (Vm is { } vm)
                vm.StatusText = Loc.F($"LUT 文件夹：{dir}");
        }
    }

    private void OnLookLutDropDownOpened(object? sender, EventArgs e) => Vm?.RefreshPrintLuts();
    private void OnRefreshLutListClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.RefreshPrintLuts();
        vm.StatusText = vm.ShowPrintLutPicker
            ? Loc.F($"已刷新 LUT 列表（{vm.UserLutCount} 个自定义 .cube）。")
            : Loc.F($"已刷新用户 LUT 库（{vm.UserLutCount} 个 .cube，可在电影 DI 中使用）。");
    }

    private static string AppVersion => Services.AppInfo.Version;

    private bool IsWindowInteractive()
        => IsVisible && IsEnabled && !OwnedWindows.Any(window => window.IsVisible);

    /// <summary>
    /// Background update check, 3 s after the window appears — the same shape as the Python
    /// build's <c>QTimer.singleShot(3000, _run_update_check)</c>: delayed so it never slows
    /// startup, and silent unless one of the two channels advertises something newer.
    /// </summary>
    private async void StartBackgroundUpdateCheck()
    {
        try
        {
            await _updateWorkflow.RunBackgroundCheckAsync(
                () => _ = Task.Run(() => Updater.CleanupOldDownloads(AppVersion)),
                () => Task.Delay(3000),
                () => IsVisible,
                () => Updater.CheckAsync(AppVersion),
                ShowUpdateDialogAsync);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"[update-background] {ex}");
        }
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            await _updateWorkflow.RunManualCheckAsync(
                IsWindowInteractive,
                () => { if (Vm is { } vm) vm.StatusText = Loc.T("正在检查更新 …"); },
                () => { if (Vm is { } vm && vm.StatusText == Loc.T("正在检查更新 …")) vm.StatusText = ""; },
                async () =>
                {
                    var result = await Updater.CheckDetailedAsync(AppVersion, 8);
                    var kind = result.Status switch
                    {
                        UpdateCheckStatus.UpdateAvailable => UpdateCheckOutcomeKind.UpdateAvailable,
                        UpdateCheckStatus.UpToDate => UpdateCheckOutcomeKind.UpToDate,
                        _ => UpdateCheckOutcomeKind.NetworkUnavailable,
                    };
                    return new UpdateCheckOutcome<Updater.UpdateInfo>(kind, result.Info);
                },
                () => new InfoDialog(Loc.T("检查更新"), Loc.F($"当前已是最新版本（{AppVersion}）。")).ShowDialog(this),
                () => new InfoDialog(Loc.T("检查更新"), Loc.T("无法连接到 GitHub 或 Gitee 更新源，请检查网络或代理设置后重试。")).ShowDialog(this),
                ShowUpdateDialogAsync);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"[update-manual] {ex}");
        }
    }

    private Task ShowUpdateDialogAsync(Updater.UpdateInfo info)
        => _updateWorkflow.ShowDialogAsync(
            IsWindowInteractive,
            () => new UpdateDialog(info, AppVersion, InstallUpdateAsync).ShowDialog(this),
            () => Dispatcher.UIThread.Post(Close));

    private Task<UpdateInstallResult?> InstallUpdateAsync(UpdateDialog dialog, string verifiedPackagePath)
        => _exitSave.TryInstallAndExitAsync(
            () => PrepareAndSaveForExitAsync(dialog),
            () => Task.Run(() => UpdateInstaller.Launch(verifiedPackagePath)),
            result => result.Outcome == UpdateInstallOutcome.LaunchedAndShouldExit,
            () => Vm?.ResumeAfterCancelledClose());
}
