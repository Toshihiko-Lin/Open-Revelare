using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private (SourceStamp Stamp, (double X, double Y, double W, double H)? Region)? _infraredKey;
    private InfraredDust.Support _infraredSupport = InfraredDust.Support.UnsupportedSource;

    private InfraredDust.Support CurrentInfraredSupport()
    {
        if (Vm is not { CurrentFrame: { } frame } vm || SourceStamp.TryCapture(frame.Path) is not { } stamp)
            return InfraredDust.Support.UnsupportedSource;
        var region = vm.ActiveDustSourceRegion();
        if (_infraredKey != (stamp, region))
        {
            _infraredSupport = InfraredDust.InspectSupport(stamp.Path, region);
            _infraredKey = (stamp, region);
        }
        return _infraredSupport;
    }

    private async void OnInfraredDustClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { HasImage: true } vm || vm.CurrentFrame is not { } frame ||
            HasDustReview || vm.IsBusy || vm.HasLongTask || CurrentInfraredSupport() != InfraredDust.Support.Supported) return;
        using var owner = new CancellationTokenSource();
        _dustOperationKind = DustOperation.DetectInfrared;
        _dustReviewOperation = owner;
        UpdateDustToolbar();
        DustReviewStatus.Text = vm.StatusText = Loc.T("正在读取红外通道并检测灰尘…");
        try
        {
            var stamp = SourceStamp.Capture(frame.Path);
            var region = vm.ActiveDustSourceRegion();
            var mask = await Task.Run(() => InfraredDust.Detect(stamp.Path, region, owner.Token), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_dustReviewOperation, owner) || vm.CurrentFrame != frame ||
                vm.ActiveDustSourceRegion() != region) return;
            stamp.RequireCurrent();
            if (vm.CurrentDustReviewGeometry() is not { } geometry) return;
            var input = new MainViewModel.PureNegInput(stamp, mask.Width, mask.Height, mask.Bounds);
            var runs = mask.EnumerateRuns().Select((run, i) => new PureNegComponent.CandidateRun(i, run)).ToArray();
            var projection = await Task.Run(() => new DustReviewProjection(geometry,
                mask.Width, mask.Height, mask.Bounds, runs), owner.Token);
            owner.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_dustReviewOperation, owner) || vm.CurrentFrame != frame ||
                vm.CurrentDustReviewGeometry() != geometry) return;
            stamp.RequireCurrent();
            var selected = new DustMask(mask.Width, mask.Height, mask.Bounds,
                runs.Where(run => projection.VisibleIds.Contains(run.RegionId)).Select(run => run.Run));
            _stashedDustDrafts.Discard(frame);
            _dustReviewDraft = new(frame, input, geometry, projection, new(selected),
                AppliedMaskHash: vm.AppliedAutomaticDustHash());
            _dustView = DustView.After;
            vm.IsDustReviewActive = true;
            UpdateDustReviewDisplay();
            vm.StatusText = Loc.T("红外检测完成。请检查遮罩后应用。");
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_dustReviewOperation, owner))
                DustReviewStatus.Text = vm.StatusText = Loc.T("红外除尘失败") + " · " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_dustReviewOperation, owner)) _dustReviewOperation = null;
            UpdateDustToolbar();
        }
    }

    internal enum DustView { Mask, After }

    internal sealed record DustReviewDraft(object FrameKey, MainViewModel.PureNegInput Input,
        DustReviewProjection.GeometryKey Geometry,
        DustReviewProjection Projection, DustMaskEditor Editor, bool Detected = true,
        string? Workspace = null, PureNegComponent.ReviewImage? Detection = null, DustMask? Automatic = null,
        DustTrainingSample? Sample = null, IReadOnlyList<DustMaskEditor.Stroke>? HistoryPrefix = null,
        string? AppliedMaskHash = null, DustView View = DustView.After)
    {
        internal bool IsCurrent(string sourcePath, DustReviewProjection.GeometryKey? geometry, string? appliedMaskHash) =>
            SourceStamp.TryCapture(sourcePath) == Input.Stamp &&
            geometry == Geometry &&
            string.Equals(appliedMaskHash, AppliedMaskHash, StringComparison.Ordinal) &&
            (Workspace is null || Directory.Exists(Workspace));
    }

    private const int MaxStashedDustDrafts = 12;
    private readonly DustReviewDraftCache<object, DustReviewDraft> _stashedDustDrafts =
        new(MaxStashedDustDrafts, ReleaseDustDraft, maxTotalBytes: 1_536L << 20,
            sizeOf: draft => draft.Workspace is { } path ? StoragePaths.DirectoryBytes(path) : 0);
    private DustReviewDraft? _dustReviewDraft;
    private readonly DustTrainingSession _dustTraining;
    internal enum DustOperation { InstallPureNeg, DetectPureNeg, DetectInfrared, ExportTraining }
    private DustOperation _dustOperationKind;
    private bool _installingPureNeg;
    private CancellationTokenSource? _dustReviewOperation;
    private DustView _dustView = DustView.After;
    private IPointer? _dustComparisonPointer;
    private bool _dustComparisonKeyDown, _dustComparisonButtonKeyDown;
    private Key? _dustComparisonReleaseKey;
    private bool IsDustComparing => _dustComparisonPointer is not null ||
        _dustComparisonKeyDown || _dustComparisonButtonKeyDown;
    private bool HasDustReview => _dustReviewOperation is not null || _dustReviewDraft is not null;

    private void InitializeDustToolbar()
    {
        DustTrainingRetentionCheck.IsChecked = Settings.Current.DustTrainingRetentionEnabled;
        _ = _dustTraining.StartRestoreAsync();
        Closed += (_, _) =>
        {
            _dustTraining.Dispose();
            ResetDustReview(refresh: false, stashDraft: false);
            _stashedDustDrafts.Clear();
            PureNegModelSession.Shutdown();
        };
        Deactivated += (_, _) =>
        {
            _dustComparisonReleaseKey = null;
            EndDustComparison();
        };
        DustCompareBtn.AddHandler(InputElement.PointerPressedEvent, OnDustComparePressed, RoutingStrategies.Tunnel);
        DustCompareBtn.AddHandler(InputElement.PointerReleasedEvent, OnDustCompareReleased, RoutingStrategies.Tunnel);
        DustCompareBtn.PointerCaptureLost += (_, e) =>
        {
            if (!ReferenceEquals(_dustComparisonPointer, e.Pointer)) return;
            _dustComparisonPointer = null;
            UpdateDustReviewDisplay();
        };
        DustCompareBtn.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Space or Key.Enter or Key.Return)) return;
            if (CanCompareDust && !_dustComparisonButtonKeyDown)
            {
                _dustComparisonButtonKeyDown = true;
                _dustComparisonReleaseKey = e.Key;
                ShowDustComparison();
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // Consume the matching release before its new focus target sees it. Otherwise
        // Space-up can click a different tool after focus leaves the comparison button.
        AddHandler(InputElement.KeyUpEvent, OnDustKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        DustCompareBtn.LostFocus += (_, _) =>
        {
            if (!_dustComparisonButtonKeyDown) return;
            _dustComparisonButtonKeyDown = false;
            UpdateDustReviewDisplay();
        };
    }

    private void OnDustKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && _dustComparisonKeyDown) _dustComparisonKeyDown = false;
        else if (e.Key == _dustComparisonReleaseKey)
        {
            _dustComparisonReleaseKey = null;
            _dustComparisonButtonKeyDown = false;
        }
        else return;
        UpdateDustReviewDisplay();
        e.Handled = true;
    }

    private void OnDustToolClick(object? sender, RoutedEventArgs e)
    {
        if (DustToolBtn.IsChecked != true) { CloseDustToolbar(stashDraft: true); return; }
        if (Vm?.HasImage != true) { DustToolBtn.IsChecked = false; return; }
        if (_mode != SampleMode.None) ExitMode();
        EnterDustPositiveView();
        DustToolbar.IsVisible = true;
        TryRestoreStashedDustDraft();
        UpdateDustReviewDisplay();
    }

    private void EnterDustPositiveView()
    {
        if (DarkroomWorkspace.IsVisible)
        {
            StopShutter();
            Vm?.ShowPositiveView();
            ViewNegBtn.IsChecked = false;
        }
        else if (ViewNegBtn.IsChecked == true) ToggleNegative();
    }

    private bool TryRestoreStashedDustDraft(DustView? overrideView = null)
    {
        if (HasDustReview || Vm is not { HasImage: true, IsDustReviewFrameReady: true, CurrentFrame: { } frame } vm)
            return false;
        _stashedDustDrafts.RetainOnly(vm.Frames);
        if (!_stashedDustDrafts.TryTake(frame, out var draft)) return false;
        if (!draft.IsCurrent(frame.Path, vm.CurrentDustReviewGeometry(), vm.AppliedAutomaticDustHash()))
        {
            ReleaseDustDraft(draft);
            return false;
        }

        _dustReviewDraft = draft;
        _dustView = overrideView ?? draft.View;
        vm.IsDustReviewActive = true;
        return true;
    }

    private static bool ShouldStashDustDraft(DustReviewDraft draft) =>
        draft.Detected || draft.Editor.IsModified || draft.Editor.CanUndo || draft.Editor.CanRedo;

    private void CloseDustToolbar(bool stashDraft = true)
    {
        if (DustToolbar.IsVisible) ResetDustReview(stashDraft: stashDraft);
    }

    private void ResetDustReview(bool refresh = true, bool stashDraft = false)
    {
        DustOptionsBtn.Flyout?.Hide();
        DustToolBtn.IsChecked = false;
        DustConsent.IsVisible = false;
        DustToolbar.IsVisible = false;
        _dustWindow?.Close();
        EndDustComparison(refresh: false);
        EndOverlayGesture();
        if (IsDustMode) ExitMode();
        var operation = _dustReviewOperation;
        _dustReviewOperation = null;
        operation?.Cancel();
        var draft = _dustReviewDraft;
        _dustReviewDraft = null;
        if (stashDraft && draft is not null && ShouldStashDustDraft(draft))
        {
            _stashedDustDrafts.Put(draft.FrameKey, draft with { View = _dustView });
        }
        else
        {
            ReleaseDustDraft(draft);
            if (!stashDraft)
            {
                if (draft is not null) _stashedDustDrafts.Discard(draft.FrameKey);
                if (Vm?.CurrentFrame is { } frame) _stashedDustDrafts.Discard(frame);
            }
        }
        _dustView = DustView.After;
        DustReviewStatus.Text = null;
        if (Vm is { } vm)
        {
            vm.SetDustReviewPreview(null, refresh);
            vm.ShowDustReviewOverlay(null, null);
            vm.ShowDustMask = false;
            vm.IsDustReviewActive = false;
        }
        UpdateDustToolbar();
    }

    private void UpdateOutputToolbar()
    {
        bool develop = Vm is { IsLibraryMode: false };
        bool dust = develop && DustToolbar.IsVisible;
        ContextStatus.IsVisible = !dust;
        DustReviewStatus.IsVisible = dust;
        DustApplyBtn.IsVisible = DustCancelBtn.IsVisible = dust;
        TaskCenterButton.IsVisible = !dust;
        RailDiagnostics.IsVisible = !dust;
        bool print = Vm is { IsDarkroomWorkflow: true, IsDevelopOpen: true };
        RenderSummaryButton.IsVisible = develop && !dust && !print;
        DarkroomOutputSummary.IsVisible = develop && !dust && print;
        if (print && Vm is { } vm)
            DarkroomOutputSummaryText.Text = Loc.F($"相纸放印 · 反射式 SDR · {vm.ActiveDarkroomPaperName}");
    }

    private void UpdateDustToolbar()
    {
        bool reviewing = _dustReviewDraft is not null;
        bool idle = _dustReviewOperation is null;
        bool installed = PureNegComponent.IsInstalled;
        bool open = DustToolbar.IsVisible;
        if (!open) DustConsent.IsVisible = false;
        var support = open ? CurrentInfraredSupport() : InfraredDust.Support.UnsupportedSource;
        InfraredDustButton.IsEnabled = !HasDustReview && Vm is { HasImage: true, IsBusy: false, HasLongTask: false }
            && support == InfraredDust.Support.Supported;
        ToolTip.SetShowOnDisabled(InfraredDustButton, true);
        ToolTip.SetTip(InfraredDustButton, support switch
        {
            InfraredDust.Support.Supported => Loc.T("支持 VueScan RGBI DNG 和 SilverFast/VueScan 多页红外 TIFF，传统银盐黑白胶片不适用。"),
            InfraredDust.Support.RegionTooLarge => Loc.T("当前图像或区域超过红外除尘的 1 亿像素上限。"),
            _ => Loc.T("红外除尘需要 VueScan RGBI DNG 或带独立红外页的 TIFF 文件。"),
        });
        if (support != InfraredDust.Support.Supported || !open) PureNegMethod.IsChecked = true;
        bool infrared = InfraredDustButton.IsChecked == true;
        InfraredReason.IsVisible = support != InfraredDust.Support.Supported;
        InfraredReason.Text = ToolTip.GetTip(InfraredDustButton)?.ToString();
        PureNegMethod.IsEnabled = idle;
        DetectionSettings.IsVisible = !infrared;
        DustDetectEntry.IsVisible = !DustConsent.IsVisible;
        PureNegButtonLogo.IsVisible = !infrared;
        DustDetectText.Text = infrared ? Loc.T("红外除尘") : !installed ? Loc.T("下载 PURENeg…")
            : reviewing ? Loc.T("重新检测") : Loc.T("PURENeg 自动检测");
        DustToolBtn.IsChecked = open;
        CompareBeforeBtn.IsEnabled = ViewLogBtn.IsEnabled = !open;
        UpdateOutputToolbar();
        UpdateInspectorPanels();
        if (Vm is { } vm)
            vm.DustHistory = !idle ? (false, false) : _dustReviewDraft is { } draft
                ? (draft.Editor.CanUndo, draft.Editor.CanRedo) : null;
        DustAddBtn.IsEnabled = DustEraseBtn.IsEnabled = idle && Vm?.IsDustReviewFrameReady == true;
        _manualDust.Sync(open, !HasDustReview, _mode == SampleMode.DustAdd, IsDustComparing, LetterboxRect(), _zoom);
        DustRadiusControl.IsEnabled = idle;
        DustOptionsBtn.IsEnabled = idle;
        bool hasTrainingSamples = _dustReviewDraft?.Sample is not null || _dustTraining.SampleCount > 0;
        DustTrainingExportButton.IsEnabled = idle && !_dustTraining.IsSyncingPreferences && !_dustTraining.IsExportSessionActive &&
            Vm?.HasLongTask != true && hasTrainingSamples;
        ToolTip.SetTip(DustTrainingExportButton, Loc.T(hasTrainingSamples
            ? "可选择当前审核或已保留的样本导出，供你自行分享。"
            : Settings.Current.DustTrainingRetentionEnabled
                ? "先运行 PURE Neg 检测并检查修复结果，即可选择训练样本。"
                : "自动保留已关闭。可在检测审核期间导出，或勾选「应用修复后保留训练样本」。"));
        DustDetectionOptions.IsEnabled = idle && PureNegComponent.IsSupported;
        DustClearActions.IsVisible = !reviewing;
        DustClearActions.IsEnabled = idle;
        DustDetectEntry.IsEnabled = idle && !_installingPureNeg && Vm?.HasLongTask != true && Vm?.IsBusy != true &&
            (infrared ? InfraredDustButton.IsEnabled : PureNegComponent.IsSupported);
        PureNegDownloadIcon.IsVisible = !infrared && !installed;
        ToolTip.SetTip(DustDetectBtn, infrared ? ToolTip.GetTip(InfraredDustButton) : !PureNegComponent.IsSupported
            ? Loc.T("当前平台没有可用的自动除尘组件。")
            : !installed ? Loc.T("下载 PURE Neg 自动除尘组件和模型。GitHub 不可用时自动尝试 Gitee 国内镜像。")
            : reviewing ? Loc.T("使用 PURE Neg 重新检测灰尘并预览修复效果。")
            : Loc.T("使用 PURE Neg 自动检测灰尘并预览修复效果。"));
        DustViewSelector.IsEnabled = idle;
        DustMaskViewBtn.IsChecked = !IsDustComparing && _dustView == DustView.Mask;
        DustCompareLabel.Text = Loc.T(IsDustComparing ? "除尘前" : "按住对比 (K)");
        DustCompareBtn.Classes.Set("comparing", IsDustComparing);
        DustApplyBtn.IsEnabled = idle && !_dustTraining.IsSyncingPreferences;
        DustApplyBtn.Content = reviewing ? Loc.T("应用修复") : Loc.T("应用");
        DustCancelBtn.Content = idle ? Loc.T(reviewing ? "放弃修改" : "取消") : DustCancelLabel(_dustOperationKind);
        ToolTip.SetTip(DustCancelBtn, !idle || !HasDustReview ? null : _dustReviewDraft is { Detected: false }
            ? Loc.T("放弃修改") : Loc.T("放弃本次检测"));
    }

    internal static string DustCancelLabel(DustOperation kind) => kind switch
    {
        DustOperation.InstallPureNeg => Loc.T("取消下载"),
        DustOperation.ExportTraining => Loc.T("取消导出"),
        _ => Loc.T("取消检测")
    };

    private void OnDustMethod(object? sender, RoutedEventArgs e) => OnDismissConsent(sender, e);

    private void OnDismissConsent(object? sender, RoutedEventArgs e)
    {
        DustConsent.IsVisible = false;
        UpdateDustToolbar();
    }

    private void OnDetectDust(object? sender, RoutedEventArgs e)
    {
        if (InfraredDustButton.IsChecked == true) OnInfraredDustClick(sender, e);
        else if (PureNegComponent.IsInstalled) OnPureNegReviewClick(sender, e);
        else
        {
            DustConsent.IsVisible = true;
            UpdateDustToolbar();
        }
    }

    private async void OnPureNegAttributionClick(object? sender, RoutedEventArgs e)
    {
        DustOptionsBtn.Flyout?.Hide();
        await new PureNegInfoDialog().ShowDialog(this);
    }

    private async void OnInstallPureNegClick(object? sender, RoutedEventArgs e)
    {
        if (_installingPureNeg || _dustReviewOperation is not null || PureNegComponent.IsInstalled ||
            !PureNegComponent.IsSupported || Vm is not { HasLongTask: false, IsBusy: false } vm) return;
        if (!vm.TryBeginLongTask(Loc.T("正在下载 PURENeg 除尘"), out var owner)) return;
        bool preferMirror = DustMirror.SelectedIndex == 1;
        DustConsent.IsVisible = false;
        _dustOperationKind = DustOperation.InstallPureNeg;
        _dustReviewOperation = owner;
        _installingPureNeg = true;
        DustReviewStatus.Text = Loc.T("正在下载 PURENeg 除尘");
        UpdateDustToolbar();
        try
        {
            var progress = new Progress<int>(value =>
            {
                if (ReferenceEquals(_dustReviewOperation, owner) && !owner.IsCancellationRequested)
                {
                    DustReviewStatus.Text = Loc.F($"正在下载 PURENeg 除尘（{value}%）");
                    vm.ReportLongTask(DustReviewStatus.Text);
                }
            });
            await PureNegComponent.InstallAsync(progress, owner.Token, preferMirror);
            vm.RefreshDustRepair();
            vm.StatusText = Loc.T("PURENeg 除尘已安装，可使用自动除尘。");
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { vm.StatusText = Loc.T("PURENeg 除尘下载已取消"); }
        catch (Exception ex) { vm.StatusText = Loc.T("PURENeg 除尘下载失败") + " · " + ex.Message; }
        finally
        {
            if (ReferenceEquals(_dustReviewOperation, owner))
            {
                _dustReviewOperation = null;
                DustReviewStatus.Text = vm.StatusText;
            }
            _installingPureNeg = false;
            vm.EndLongTask(owner);
            UpdateDustToolbar();
        }
    }

    private async void OnPureNegReviewClick(object? sender, RoutedEventArgs e)
    {
        if (!PureNegComponent.IsInstalled) return;
        if (_dustReviewOperation is not null || !PureNegComponent.IsSupported ||
            Vm is not { CurrentFrame: { } frame, HasLongTask: false, IsBusy: false } vm) return;
        string[] categories = new[] {
            DetectDustKind.IsChecked == true ? "dust" : "",
            DetectFiberKind.IsChecked == true ? "fibers" : "",
            DetectScratchKind.IsChecked == true ? "scratches" : "",
        }.Where(value => value.Length != 0).ToArray();
        if (categories.Length == 0)
        {
            DustReviewStatus.Text = Loc.T("请选择至少一种检测类型。");
            UpdateDustToolbar();
            return;
        }
        string polarity = PureNegComponent.PolarityForFilm(DustPolarity.SelectedIndex, vm.IsPositiveFilm);
        string sensitivity = DustSensitivity.Value.ToString(CultureInfo.InvariantCulture);
        DustOptionsBtn.Flyout?.Hide();
        EndDustComparison(refresh: false);
        EndOverlayGesture();
        if (_mode != SampleMode.None) ExitMode();
        EnterDustPositiveView();
        using var owner = new CancellationTokenSource();
        _dustOperationKind = DustOperation.DetectPureNeg;
        _dustReviewOperation = owner;
        CancellationToken ct = owner.Token;
        DirectoryInfo? workspace = null;
        bool IsCurrent() => ReferenceEquals(_dustReviewOperation, owner) && ReferenceEquals(vm.CurrentFrame, frame);
        void Status(string value)
        {
            if (!IsCurrent()) return;
            DustReviewStatus.Text = value;
            UpdateDustToolbar();
        }
        var elapsed = new Stopwatch();
        PureNegComponent.DetectionProgress detection = new(0, null, null);
        bool detecting = false;
        void DetectionStatus()
        {
            if (!detecting) return;
            string stage = Loc.T(detection.Message ?? "正在检测灰尘");
            Status($"{stage} · {detection.Percent}% · {elapsed.Elapsed:m\\:ss}");
        }
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => DetectionStatus();
        var progress = new Progress<PureNegComponent.DetectionProgress>(value =>
        {
            detection = value;
            DetectionStatus();
        });

        try
        {
            ct.ThrowIfCancellationRequested();
            workspace = AppTempStorage.Default.CreateWorkspace("pureneg", PureNegComponent.InstalledDirectory);
            string path = Path.Combine(workspace.FullName, "input.tiff");
            Status(Loc.T("正在渲染全分辨率照片"));
            var input = await vm.WritePureNegInputAsync(path, ct);
            input.Stamp.RequireCurrent();

            Status(Loc.T("正在检测灰尘"));
            detecting = true;
            elapsed.Start();
            clock.Start();
            PureNegComponent.ReviewImage review;
            PureNegComponent.CandidateRun[] runs;
            using (RenderTrace.Scope("dust.detect"))
            {
                review = await PureNegComponent.PrepareAsync(workspace.FullName, path, polarity, sensitivity,
                    string.Join(",", categories), progress, ct);
                RenderTrace.Count(review.Native ? "dust.engine.native" : "dust.engine.javascript");
                if (review.Width != input.Width || review.Height != input.Height)
                    throw new InvalidDataException("PURE Neg changed the source grid.");
                runs = await Task.Run(() => PureNegComponent.ReadRuns(review, ct), ct);
            }
            detecting = false;
            clock.Stop();
            if (!IsCurrent()) return;
            Status(Loc.T("正在准备蒙版审核"));
            input.Stamp.RequireCurrent();
            if (vm.CurrentDustReviewGeometry() is not { } geometry) return;
            var projection = await Task.Run(() =>
                new DustReviewProjection(geometry, input.Width, input.Height, input.Bounds, runs), ct);
            if (!IsCurrent()) return;
            if (vm.CurrentDustReviewGeometry() != geometry)
            {
                Status(Loc.T("画面构图已更改，请重新检测。"));
                return;
            }
            // Keep zero-detection reviews too: missed defects can be painted in,
            // and checked clean images are useful training contributions.
            var selected = new DustMask(input.Width, input.Height, input.Bounds,
                runs.Where(run => projection.VisibleIds.Contains(run.RegionId)).Select(run => run.Run));
            ReleaseDustDraft(_dustReviewDraft);
            var previousSample = _dustTraining.FindLastSample(s => ReferenceEquals(s.FrameKey, frame) || s.Input.Stamp == input.Stamp);
            var sample = new DustTrainingSample(frame, frame.Label, workspace.FullName, input, review,
                selected, geometry, projection.VisibleIds, identity: previousSample?.Identity);
            _stashedDustDrafts.Discard(frame);
            _dustReviewDraft = new(frame, input, geometry, projection, new(selected), Workspace: workspace.FullName,
                Detection: review, Automatic: selected, Sample: sample, AppliedMaskHash: vm.AppliedAutomaticDustHash());
            workspace = null; // The review owns its immutable input until apply/cancel/replacement.
            _dustView = DustView.After;
            vm.IsDustReviewActive = true;
            UpdateDustReviewDisplay();
            _dustReviewOperation = null;
            UpdateDustToolbar();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrent())
            {
                DustReviewStatus.Text = Loc.T("自动除尘失败") + " · " + ex.Message;
                UpdateDustToolbar();
            }
        }
        finally
        {
            detecting = false;
            clock.Stop();
            if (workspace is not null) PureNegComponent.DeleteTemporaryDirectory(workspace.FullName);
            if (ReferenceEquals(_dustReviewOperation, owner))
            {
                _dustReviewOperation = null;
                UpdateDustToolbar();
            }
        }
    }

    private void UpdateDustReviewDisplay()
    {
        if (Vm is not { } vm) return;
        var draft = _dustReviewDraft;
        bool after = !IsDustComparing && _dustView == DustView.After;
        bool showMask = !IsDustComparing && _dustView == DustView.Mask;
        vm.SetDustReviewPreview(after ? draft?.Editor.Mask : null, before: !after);
        vm.ShowDustMask = showMask && draft is null;
        vm.ShowDustReviewOverlay(showMask ? draft?.Projection : null, draft?.Editor.Mask);
        DustReviewStatus.Text = null;
        if (draft is not null)
        {
            int total = draft.Projection.VisibleIds.Count;
            string summary = draft.Detected ? Loc.F($"{total} 处") : Loc.T("除尘");
            if (draft.Editor.IsModified) summary += " · " + Loc.T("已手动调整");
            if (draft.Projection.HasUncoveredVisibleArea)
                summary = Loc.T("裁切超出上次检测范围，边缘需重检") + " · " + summary;
            DustReviewStatus.Text = summary + " · " + DustOperationHint();
        }
        else DustReviewStatus.Text = DustOperationHint();
        UpdateDustToolbar();
    }

    private string DustOperationHint() => _mode switch
    {
        _ when IsDustComparing => Loc.T("正在显示除尘前，松开预览修复"),
        _ when _dustView == DustView.After && _dustReviewDraft is not null =>
            Loc.T("修复预览，满意后点击应用修复"),
        SampleMode.DustAdd when _dustReviewDraft is null =>
            Loc.T("拖动修复划痕，Alt+单击取样，Ctrl+单击选择，Delete 删除，H 隐藏标记。"),
        SampleMode.DustAdd => Loc.T("拖动补画漏检，松开鼠标完成一笔"),
        SampleMode.DustErase => Loc.T("拖动恢复原图，松开鼠标完成一笔"),
        _ when _dustReviewDraft is not null => Loc.T("拖动画面，使用画笔增减除尘范围"),
        _ when Vm?.HasAutomaticDust == true => Loc.T("除尘已应用，可继续微调"),
        _ => Loc.T("拖动画面，滚轮缩放"),
    };

    private void SetDustView(DustView view)
    {
        if (_dustReviewOperation is not null) return;
        EndDustComparison(refresh: false);
        if (view != DustView.Mask && IsDustMode) ExitMode();
        _dustView = view;
        UpdateDustReviewDisplay();
    }

    private void OnDustReviewViewClick(object? sender, RoutedEventArgs e)
    {
        SetDustView(DustMaskViewBtn.IsChecked == true ? DustView.Mask : DustView.After);
    }

    private bool CanCompareDust => DustToolbar.IsVisible && _dustReviewOperation is null && Vm?.HasImage == true;

    private void ShowDustComparison()
    {
        EndOverlayGesture();
        DustBrushRing.IsVisible = false;
        UpdateDustReviewDisplay();
    }

    private void EndDustComparison(bool refresh = true)
    {
        if (!IsDustComparing) return;
        var pointer = _dustComparisonPointer;
        _dustComparisonPointer = null;
        _dustComparisonKeyDown = _dustComparisonButtonKeyDown = false;
        if (ReferenceEquals(pointer?.Captured, DustCompareBtn)) pointer.Capture(null);
        if (refresh) UpdateDustReviewDisplay();
    }

    private void OnDustComparePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanCompareDust || !e.GetCurrentPoint(DustCompareBtn).Properties.IsLeftButtonPressed) return;
        _dustComparisonPointer = e.Pointer;
        e.Pointer.Capture(DustCompareBtn);
        DustCompareBtn.Focus();
        ShowDustComparison();
        e.Handled = true;
    }

    private void OnDustCompareReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left ||
            !ReferenceEquals(_dustComparisonPointer, e.Pointer)) return;
        _dustComparisonPointer = null;
        if (ReferenceEquals(e.Pointer.Captured, DustCompareBtn)) e.Pointer.Capture(null);
        UpdateDustReviewDisplay();
        e.Handled = true;
    }

    private void BeginAppliedDustReview()
    {
        if (_dustReviewDraft is not null || Vm is not { IsDustReviewFrameReady: true, CurrentFrame: { } frame } vm ||
            vm.AppliedDustReview() is not { } applied || vm.CurrentDustReviewGeometry() is not { } geometry) return;
        var runs = applied.Mask.EnumerateRuns().Select(run => new PureNegComponent.CandidateRun(0, run)).ToArray();
        var projection = new DustReviewProjection(geometry, applied.Input.Width, applied.Input.Height,
            applied.Input.Bounds, runs);
        var previous = _dustTraining.FindLastSample(s => s.Label == frame.Label &&
            s.Input.Stamp == applied.Input.Stamp && s.Input.Bounds == applied.Input.Bounds &&
            s.Final.ContentHash == applied.Mask.ContentHash && DustTrainingStore.SameGeometry(s.Geometry, geometry));
        var sample = previous?.ForkReview(applied.Mask, previous.History);
        _dustReviewDraft = new(frame, applied.Input, geometry, projection, new(applied.Mask), Detected: false,
            Workspace: sample?.Workspace, Detection: sample?.Detection, Automatic: sample?.Automatic,
            Sample: sample, HistoryPrefix: previous?.History, AppliedMaskHash: applied.Mask.ContentHash);
        vm.IsDustReviewActive = true;
    }

    private bool EditDustReviewStroke(IEnumerable<Point> samples, bool restore)
    {
        if (_dustReviewOperation is not null || _dustReviewDraft is not { } draft ||
            Vm is not { } vm || LetterboxRect() is not { } box) return false;
        try
        {
            var pointList = samples as IReadOnlyList<Point> ?? samples.ToArray();
            var brushes = pointList.Select(point =>
            {
                double radius = vm.DustBrushRadiusOnDisplay(point.X, point.Y, box.Width, box.Height);
                return draft.Projection.MakeBrush(point, radius / box.Width, radius / box.Height);
            }).Where(brush => brush.HasValue).Select(brush => brush!.Value);
            if (!draft.Editor.Paint(brushes, restore))
            {
                if (UncoveredStrokeHint(draft.Projection, pointList) is { } hint)
                    DustReviewStatus.Text = hint;
                return false;
            }
            UpdateDustReviewDisplay();
            return true;
        }
        catch (ArgumentException ex)
        {
            DustReviewStatus.Text = Loc.T("蒙版修改未应用") + " · " + ex.Message;
            UpdateDustToolbar();
            return false;
        }
    }

    internal static string? UncoveredStrokeHint(DustReviewProjection projection, IReadOnlyList<Point> points) =>
        projection.HasUncoveredVisibleArea && points.Any(point => !projection.IsInsideMaskBounds(point))
            ? Loc.T("当前笔触超出了上次检测范围，新扩裁区域请先重新检测。") : null;

    private void OnUndoDustMaskClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null || _dustReviewDraft?.Editor.Undo() != true) return;
        UpdateDustReviewDisplay();
    }

    private void OnRedoDustMaskClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null || _dustReviewDraft?.Editor.Redo() != true) return;
        UpdateDustReviewDisplay();
    }

    private void CheckDustReviewGeometry()
    {
        if (_dustReviewDraft is not { } draft || Vm?.CurrentDustReviewGeometry() == draft.Geometry) return;
        ResetDustReview(stashDraft: false);
        if (Vm is { } vm) vm.StatusText = Loc.T("画面构图已更改，请重新检测。");
    }

    private void OnApplyDustReviewClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewDraft is null)
        {
            if (_dustReviewOperation is null) CloseDustToolbar(stashDraft: true);
            return;
        }
        CheckDustReviewGeometry();
        if (_dustReviewDraft is not { } draft || Vm is not { } vm || !DustApplyBtn.IsEnabled) return;
        try
        {
            if (IsDustMode) ExitMode();
            vm.ApplyPureNegMask(draft.Input, draft.Editor.Mask);
            if (Settings.Current.DustTrainingRetentionEnabled && draft.Sample is { } sample)
            {
                sample.UpdateReview(draft.Editor.Mask, DustDraftHistory(draft));
                _dustTraining.RecordAndSave(sample);
                // Keep the detector workspace until its retained copy is ready.
                _dustReviewDraft = draft with { Workspace = null, Sample = null };
            }
            ResetDustReview(refresh: false, stashDraft: false);
            if (_dustTraining.SampleCount > 0)
                vm.StatusText = Loc.T("已应用修复。可在「除尘设置」导出 PURE Neg 训练数据包，帮助原项目改进识别。");
        }
        catch (Exception ex)
        {
            DustReviewStatus.Text = Loc.T("自动除尘失败") + " · " + ex.Message;
            UpdateDustToolbar();
        }
    }

    private void OnCancelDustReviewClick(object? sender, RoutedEventArgs e)
    {
        if (!HasDustReview) { CloseDustToolbar(stashDraft: false); return; }
        if (_dustReviewOperation is not { } operation) { ResetDustReview(stashDraft: false); return; }
        _dustReviewOperation = null;
        operation.Cancel();
        _dustWindow?.Close();
        DustReviewStatus.Text = null;
        if (_dustReviewDraft is not null) UpdateDustReviewDisplay();
        else UpdateDustToolbar();
    }

    private void OnClearAutomaticDustClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (vm.CurrentFrame is { } frame) _stashedDustDrafts.Discard(frame);
        vm.ClearAutomaticDust();
    }

    private static void ReleaseDustDraft(DustReviewDraft? draft)
    {
        if (draft?.Sample is { } sample) sample.Dispose();
        else if (draft?.Workspace is { } workspace) PureNegComponent.DeleteTemporaryDirectory(workspace);
    }

    private static DustMaskEditor.Stroke[] DustDraftHistory(DustReviewDraft draft) =>
        (draft.HistoryPrefix ?? []).Concat(draft.Editor.History).ToArray();

    private IEnumerable<DustTrainingSample> DustDraftWorkspaceUsers()
    {
        if (_dustReviewDraft?.Sample is { } active) yield return active;
        foreach (var draft in _stashedDustDrafts.Values)
            if (draft.Sample is { } sample) yield return sample;
    }

    private void OnDustTrainingRetentionChanged(object? sender, RoutedEventArgs e)
    {
        Settings.Current.DustTrainingRetentionEnabled = DustTrainingRetentionCheck.IsChecked == true;
        Settings.Save();
        UpdateDustToolbar();
    }

    private async void OnDustTrainingStorageClick(object? sender, RoutedEventArgs e)
    {
        DustOptionsBtn.Flyout?.Hide();
        await ShowPreferencesAsync(PreferencesDialog.StorageCategory);
    }

    internal Task SyncDustTrainingPreferencesAsync()
    {
        DustTrainingRetentionCheck.IsChecked = Settings.Current.DustTrainingRetentionEnabled;
        Vm?.RefreshDeepWbAvailability();
        return _dustTraining.SyncPreferencesAsync(Settings.Current.DustTrainingDirectory);
    }

    private async void OnExportDustTrainingClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null || Vm is not { HasLongTask: false } vm ||
            !_dustTraining.TryBeginExportSession()) return;
        DustOptionsBtn.Flyout?.Hide();
        try
        {
            await _dustTraining.WaitForPendingWorkAsync();
            if (_dustTraining.IsClosed || _dustTraining.IsSyncingPreferences || _dustReviewOperation is not null || vm.HasLongTask) return;
            CheckDustReviewGeometry();
            var draft = _dustReviewDraft;
            if (draft?.Sample is { } current) current.UpdateReview(draft.Editor.Mask, DustDraftHistory(draft));
            var samples = _dustTraining.SnapshotExportCandidates(draft?.Sample);
            if (samples.Count == 0)
            {
                vm.StatusText = Loc.T("请先运行 PURENeg 检测，再选择训练样本。");
                return;
            }
            var dialog = new DustTrainingExportDialog(samples);
            var choices = await dialog.ShowDialog<DustTrainingBatch.Choice[]?>(this);
            if (dialog.ClearCache)
            {
                await _dustTraining.ClearCacheAsync();
                return;
            }
            if (choices is not { Length: > 0 }) return;
            // Hold the selected source snapshots even if a frame change resets the review.
            using var batch = new DustTrainingBatch(choices);
            _dustTraining.SetExportSelection(choices.Where(choice => choice.Selected).Select(choice => choice.Sample).ToArray());
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T("选择 PURE Neg 训练数据包存放位置"), AllowMultiple = false,
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } parent || _dustReviewOperation is not null) return;
            if (!vm.TryBeginLongTask(Loc.T("正在导出 PURE Neg 训练数据包"), out var owner)) return;
            _dustReviewOperation = owner;
            _dustOperationKind = DustOperation.ExportTraining;
            UpdateDustToolbar();
            DustReviewStatus.Text = Loc.T("正在导出 PURE Neg 训练数据包");
            string? savedPath = null;
            try
            {
                string path = await Task.Run(() => batch.Export(parent, owner.Token));
                savedPath = path;
                vm.StatusText = Loc.T("PURE Neg 训练数据包已保存：") + path;
                if (ReferenceEquals(_dustReviewOperation, owner))
                    DustReviewStatus.Text = Loc.T("PURE Neg 训练数据包已保存：") + path;
            }
            catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(_dustReviewOperation, owner)) _dustReviewOperation = null;
                vm.EndLongTask(owner);
                UpdateDustToolbar();
            }
            if (savedPath is not null) await new PureNegTrainingFeedbackDialog(savedPath).ShowDialog(this);
        }
        catch (Exception ex) { vm.StatusText = DustReviewStatus.Text = Loc.T("训练数据包导出失败：") + ex.Message; }
        finally { _dustTraining.EndExportSession(); }
    }

    private async void OnPureNegFeedbackClick(object? sender, RoutedEventArgs e)
    {
        DustOptionsBtn.Flyout?.Hide();
        await new PureNegTrainingFeedbackDialog().ShowDialog(this);
    }
}
