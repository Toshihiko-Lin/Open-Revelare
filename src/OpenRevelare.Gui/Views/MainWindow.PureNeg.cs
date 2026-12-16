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
        _dustReviewOperation = owner;
        UpdateDustToolbar();
        vm.StatusText = Loc.T("正在读取红外通道并检测灰尘…");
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
        catch (Exception ex) { vm.StatusText = Loc.T("红外除尘失败") + " · " + ex.Message; }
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
    private readonly List<DustTrainingSample> _dustTrainingSamples = [];
    private readonly HashSet<DustTrainingSample> _pendingDustTrainingSamples = [];
    private DustTrainingSample[]? _dustTrainingExportSamples;
    private DustTrainingStore _dustTrainingStore = new(DustTrainingStore.CurrentDir);
    private Task _dustTrainingSaveTask = Task.CompletedTask;
    private Task _dustTrainingLoadTask = Task.CompletedTask;
    private bool _dustTrainingClosed;
    private bool _syncingDustTrainingPreferences;
    private bool _exportingDustTraining;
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
        _dustTrainingLoadTask = RestoreDustTrainingSamplesAsync();
        Closed += (_, _) =>
        {
            _dustTrainingClosed = true;
            ResetDustReview(refresh: false, stashDraft: false);
            _stashedDustDrafts.Clear();
            ClearDustTrainingSamples();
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
        AddHandler(InputElement.KeyUpEvent, (_, e) =>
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
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DustCompareBtn.LostFocus += (_, _) =>
        {
            if (!_dustComparisonButtonKeyDown) return;
            _dustComparisonButtonKeyDown = false;
            UpdateDustReviewDisplay();
        };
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
        if (ViewNegBtn.IsChecked == true) ToggleNegative();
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
        DustToolbar.IsVisible = false;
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

    private void UpdateDustToolbar()
    {
        bool reviewing = _dustReviewDraft is not null;
        bool idle = _dustReviewOperation is null;
        bool installed = PureNegComponent.IsInstalled;
        bool open = DustToolbar.IsVisible;
        InfraredDustButton.IsVisible = open;
        var support = CurrentInfraredSupport();
        InfraredDustButton.IsEnabled = !HasDustReview && Vm is { HasImage: true, IsBusy: false, HasLongTask: false }
            && support == InfraredDust.Support.Supported;
        ToolTip.SetShowOnDisabled(InfraredDustButton, true);
        ToolTip.SetTip(InfraredDustButton, support switch
        {
            InfraredDust.Support.Supported => Loc.T("使用 VueScan RGBI DNG 的红外通道检测灰尘；传统银盐黑白胶片不适用。"),
            InfraredDust.Support.RegionTooLarge => Loc.T("当前图像或区域超过红外除尘的 1 亿像素上限。"),
            _ => Loc.T("红外除尘需要带红外通道的 VueScan 16 位 RGBI DNG 文件。"),
        });
        PreviewNormalTools.IsVisible = !open;
        RenderSummaryButton.IsVisible = !open;
        DevelopExportGroup.IsEnabled = !open;
        InspectorWorkspace.IsEnabled = !open;
        InspectorWorkspace.Opacity = open ? 0.55 : 1.0;
        if (Vm is { } vm)
            vm.DustHistory = !idle ? (false, false) : _dustReviewDraft is { } draft
                ? (draft.Editor.CanUndo, draft.Editor.CanRedo) : null;
        DustAddBtn.IsEnabled = DustEraseBtn.IsEnabled = idle && Vm?.IsDustReviewFrameReady == true;
        DustRadiusControl.IsEnabled = idle;
        DustOptionsBtn.IsEnabled = idle;
        bool hasTrainingSamples = _dustReviewDraft?.Sample is not null || _dustTrainingSamples.Count > 0;
        DustTrainingExportButton.IsEnabled = idle && !_syncingDustTrainingPreferences && _dustTrainingExportSamples is null &&
            Vm?.HasLongTask != true && hasTrainingSamples;
        ToolTip.SetTip(DustTrainingExportButton, Loc.T(hasTrainingSamples
            ? "可选择当前审核或已保留的样本导出，供你自行分享。"
            : Settings.Current.DustTrainingRetentionEnabled
                ? "先运行 PURE Neg 检测并检查修复结果，即可选择训练样本。"
                : "自动保留已关闭。可在检测审核期间导出，或勾选「应用修复后保留训练样本」。"));
        DustDetectionOptions.IsEnabled = idle && PureNegComponent.IsSupported;
        DustClearActions.IsVisible = !reviewing;
        DustDetectEntry.IsEnabled = idle && !_installingPureNeg && Vm?.HasLongTask != true && Vm?.IsBusy != true && PureNegComponent.IsSupported;
        DustDetectBtn.IsEnabled = installed;
        PureNegDownloadButton.IsVisible = !installed;
        ToolTip.SetTip(DustDetectBtn, !PureNegComponent.IsSupported
            ? Loc.T("当前平台没有可用的自动除尘组件。")
            : !installed ? Loc.T("下载 PURE Neg 自动除尘组件和模型。GitHub 不可用时自动尝试 Gitee 国内镜像。")
            : reviewing ? Loc.T("使用 PURE Neg 重新检测灰尘并预览修复效果。")
            : Loc.T("使用 PURE Neg 自动检测灰尘并预览修复效果。"));
        DustViewSelector.IsEnabled = idle;
        DustMaskViewBtn.IsChecked = !IsDustComparing && _dustView == DustView.Mask;
        DustCompareLabel.Text = Loc.T(IsDustComparing ? "除尘前" : "对比");
        DustCompareBtn.Classes.Set("comparing", IsDustComparing);
        DustApplyBtn.IsVisible = open;
        DustApplyBtn.IsEnabled = idle && !_syncingDustTrainingPreferences;
        DustApplyBtn.Content = reviewing ? Loc.T("应用修复") : Loc.T("完成");
        DustCancelBtn.IsVisible = open && HasDustReview;
        DustCancelBtn.Content = idle ? Loc.T("取消") : _exportingDustTraining ? Loc.T("取消导出")
            : installed ? Loc.T("取消检测") : Loc.T("取消下载");
        ToolTip.SetTip(DustCancelBtn, _dustReviewDraft is { Detected: false }
            ? Loc.T("放弃修改") : Loc.T("放弃本次检测"));
        DustReviewStatus.IsVisible = open;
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
        var source = await new PureNegInfoDialog(download: true).ShowDialog<PureNegInfoDialog.DownloadSource?>(this);
        if (source is null || !vm.TryBeginLongTask(Loc.T("正在下载 PURENeg 除尘"), out var owner)) return;
        bool preferMirror = source == PureNegInfoDialog.DownloadSource.Gitee;
        _installingPureNeg = true;
        UpdateDustToolbar();
        try
        {
            var progress = new Progress<int>(value =>
            {
                if (_installingPureNeg && !owner.IsCancellationRequested)
                    vm.ReportLongTask(Loc.F($"正在下载 PURENeg 除尘（{value}%）"));
            });
            await PureNegComponent.InstallAsync(progress, owner.Token, preferMirror);
            vm.RefreshDustRepair();
            vm.StatusText = Loc.T("PURENeg 除尘已安装，可使用自动除尘。");
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { vm.StatusText = Loc.T("PURENeg 除尘下载已取消"); }
        catch (Exception ex) { vm.StatusText = Loc.T("PURENeg 除尘下载失败") + " · " + ex.Message; }
        finally
        {
            _installingPureNeg = false;
            vm.EndLongTask(owner);
            UpdateDustToolbar();
        }
    }

    private async void OnPureNegReviewClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null || !PureNegComponent.IsSupported || !PureNegComponent.IsInstalled ||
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
            var previousSample = _dustTrainingSamples.LastOrDefault(s => ReferenceEquals(s.FrameKey, frame) || s.Input.Stamp == input.Stamp);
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
            DustReviewStatus.Text = summary + " · " + DustOperationHint();
            if (draft.Projection.HasUncoveredVisibleArea)
                DustReviewStatus.Text += " · " + Loc.T("当前裁切超出上次检测范围，边缘需重新检测");
        }
        else DustReviewStatus.Text = DustOperationHint();
        UpdateDustToolbar();
    }

    private string DustOperationHint() => _mode switch
    {
        _ when IsDustComparing => Loc.T("正在显示除尘前，松开预览修复"),
        _ when _dustView == DustView.After && _dustReviewDraft is not null =>
            Loc.T("修复预览，满意后点击应用修复"),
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
        _dustView = DustView.After;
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
        var previous = _dustTrainingSamples.LastOrDefault(s => s.Label == frame.Label &&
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
                var previous = _dustTrainingSamples.FirstOrDefault(s => s.Identity == sample.Identity);
                if (previous is not null) { _dustTrainingSamples.Remove(previous); previous.Dispose(); }
                _dustTrainingSamples.Add(sample);
                _dustTrainingSaveTask = SaveDustTrainingSampleAsync(_dustTrainingSaveTask, sample);
                // Keep the detector workspace until its retained copy is ready.
                _dustReviewDraft = draft with { Workspace = null, Sample = null };
            }
            ResetDustReview(refresh: false, stashDraft: false);
            if (_dustTrainingSamples.Count > 0)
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
        if (_dustReviewOperation is not { } operation) { ResetDustReview(stashDraft: false); return; }
        _dustReviewOperation = null;
        operation.Cancel();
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

    private void ClearDustTrainingSamples()
    {
        foreach (var sample in _dustTrainingSamples) sample.Dispose();
        _dustTrainingSamples.Clear();
        UpdateDustToolbar();
    }

    private IEnumerable<DustTrainingSample> DustTrainingWorkspaceUsers() => _pendingDustTrainingSamples
        .Concat(_dustTrainingExportSamples ?? [])
        .Concat(_dustReviewDraft?.Sample is { } sample ? [sample] : [])
        .Concat(_stashedDustDrafts.Values.Select(draft => draft.Sample).OfType<DustTrainingSample>());

    private Task ClearDustTrainingCacheAsync() => ClearDustTrainingCacheAsync(_dustTrainingStore.Root);

    private async Task ClearDustTrainingCacheAsync(string directory)
    {
        await _dustTrainingLoadTask;
        await _dustTrainingSaveTask;
        bool active = DustTrainingStore.SameDirectory(directory, _dustTrainingStore.Root);
        var store = active ? _dustTrainingStore : new DustTrainingStore(directory);
        var leased = DustTrainingWorkspaceUsers().Distinct().ToArray();
        try
        {
            store.Clear(leased.Select(sample => sample.Workspace));
            if (active) ClearDustTrainingSamples();
        }
        finally
        {
            foreach (var sample in leased)
                if (Path.GetDirectoryName(sample.Workspace) is { } parent && DustTrainingStore.SameDirectory(parent, store.Root) &&
                    DustTrainingStore.IsRemoved(sample.Workspace)) sample.DeleteWhenReleased();
            if (active) RemoveUnavailableDustTrainingSamples();
        }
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

    internal async Task SyncDustTrainingPreferencesAsync()
    {
        DustTrainingRetentionCheck.IsChecked = Settings.Current.DustTrainingRetentionEnabled;
        _syncingDustTrainingPreferences = true;
        Vm?.RefreshDeepWbAvailability();
        UpdateDustToolbar();
        try
        {
            string directory = DustTrainingStore.CurrentDir;
            await _dustTrainingLoadTask;
            await _dustTrainingSaveTask;
            if (_dustTrainingClosed) return;
            if (!DustTrainingStore.SameDirectory(_dustTrainingStore.Root, directory))
            {
                _dustTrainingStore = new(directory);
                ClearDustTrainingSamples();
                _dustTrainingLoadTask = RestoreDustTrainingSamplesAsync();
                await _dustTrainingLoadTask;
            }
            if (!_dustTrainingClosed && Settings.Current.DustTrainingRetentionEnabled) TrimDustTrainingSamples();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { if (Vm is { } vm) vm.StatusText = Loc.T("无法读取已保留除尘样本：") + ex.Message; }
        finally
        {
            _syncingDustTrainingPreferences = false;
            if (!_dustTrainingClosed) UpdateDustToolbar();
        }
    }

    private void TrimDustTrainingSamples()
    {
        long budgetBytes = Math.Max(1, Settings.Current.DustTrainingBudgetGb) * (1L << 30);
        _dustTrainingStore.Trim(budgetBytes, DustTrainingWorkspaceUsers().Select(sample => sample.Workspace));
        RemoveUnavailableDustTrainingSamples();
    }

    private void RemoveUnavailableDustTrainingSamples()
    {
        _dustTrainingSamples.RemoveAll(sample =>
        {
            if (DustTrainingStore.IsAvailable(sample)) return false;
            sample.Dispose();
            return true;
        });
        UpdateDustToolbar();
    }

    private async Task RestoreDustTrainingSamplesAsync()
    {
        var store = _dustTrainingStore;
        try
        {
            var result = await Task.Run(() =>
            {
                var samples = store.Load(out int unavailable);
                return (Samples: samples, Unavailable: unavailable);
            });
            foreach (var sample in result.Samples)
            {
                if (_dustTrainingClosed || _dustTrainingSamples.Any(s => s.Identity == sample.Identity)) sample.Dispose();
                else _dustTrainingSamples.Add(sample);
            }
            if (result.Unavailable > 0 && !_dustTrainingClosed && Vm is { } vm)
                vm.StatusText = Loc.T("部分已保留除尘样本无法读取，其余样本仍可导出。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (!_dustTrainingClosed && Vm is { } vm) vm.StatusText = Loc.T("无法读取已保留除尘样本：") + ex.Message; }
        if (!_dustTrainingClosed) UpdateDustToolbar();
    }

    private async Task SaveDustTrainingSampleAsync(Task previous, DustTrainingSample sample)
    {
        _pendingDustTrainingSamples.Add(sample);
        var store = _dustTrainingStore;
        try
        {
            string published;
            using (sample.Acquire())
            {
                await previous;
                await _dustTrainingLoadTask;
                var leased = DustTrainingWorkspaceUsers().Concat(_dustTrainingSamples).Select(s => s.Workspace).ToArray();
                published = await Task.Run(() =>
                {
                    store.Save(sample, out string folder, leased);
                    return folder;
                });
                if (_dustTrainingClosed) return;
                int index = _dustTrainingSamples.IndexOf(sample);
                if (index >= 0)
                {
                    _dustTrainingSamples[index] = DustTrainingStore.OpenPublishedSample(published, sample);
                    sample.Dispose();
                }
            }
            // Release the completed save's source before pruning and keep any review or export that still uses it.
            _pendingDustTrainingSamples.Remove(sample);
            if (Path.GetDirectoryName(sample.Workspace) is { } parent && DustTrainingStore.SameDirectory(parent, store.Root))
                store.PruneSuperseded(sample.Identity, published, DustTrainingWorkspaceUsers().Select(s => s.Workspace));
            TrimDustTrainingSamples();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            if (Vm is { } vm)
                vm.StatusText = Loc.T("除尘修复已应用，但训练样本未能保留；请在退出前导出：") + ex.Message;
        }
        finally { _pendingDustTrainingSamples.Remove(sample); }
    }

    private async void OnExportDustTrainingClick(object? sender, RoutedEventArgs e)
    {
        if (_dustReviewOperation is not null || _syncingDustTrainingPreferences || _dustTrainingExportSamples is not null ||
            Vm is not { HasLongTask: false } vm) return;
        DustOptionsBtn.Flyout?.Hide();
        _dustTrainingExportSamples = [];
        UpdateDustToolbar();
        try
        {
            await _dustTrainingLoadTask;
            Task pending;
            do { pending = _dustTrainingSaveTask; await pending; }
            while (pending != _dustTrainingSaveTask);
            if (_dustTrainingClosed || _syncingDustTrainingPreferences || _dustReviewOperation is not null || vm.HasLongTask) return;
            CheckDustReviewGeometry();
            var samples = _dustTrainingSamples.ToList();
            if (_dustReviewDraft is { Sample: { } current } draft)
            {
                current.UpdateReview(draft.Editor.Mask, DustDraftHistory(draft));
                samples.RemoveAll(s => s.Identity == current.Identity);
                samples.Add(current);
            }
            if (samples.Count == 0)
            {
                vm.StatusText = Loc.T("请先运行 PURENeg 检测，再选择训练样本。");
                return;
            }
            var dialog = new DustTrainingExportDialog(samples);
            var choices = await dialog.ShowDialog<DustTrainingBatch.Choice[]?>(this);
            if (dialog.ClearCache)
            {
                await ClearDustTrainingCacheAsync();
                return;
            }
            if (choices is not { Length: > 0 }) return;
            // Hold the selected source snapshots even if a frame change resets the review.
            using var batch = new DustTrainingBatch(choices);
            _dustTrainingExportSamples = choices.Where(choice => choice.Selected).Select(choice => choice.Sample).ToArray();
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.T("选择 PURE Neg 训练数据包存放位置"), AllowMultiple = false,
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } parent || _dustReviewOperation is not null) return;
            if (!vm.TryBeginLongTask(Loc.T("正在导出 PURE Neg 训练数据包"), out var owner)) return;
            _dustReviewOperation = owner;
            _exportingDustTraining = true;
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
                _exportingDustTraining = false;
                vm.EndLongTask(owner);
                UpdateDustToolbar();
            }
            if (savedPath is not null) await new PureNegTrainingFeedbackDialog(savedPath).ShowDialog(this);
        }
        catch (Exception ex) { vm.StatusText = DustReviewStatus.Text = Loc.T("训练数据包导出失败：") + ex.Message; }
        finally
        {
            _dustTrainingExportSamples = null;
            if (!_dustTrainingClosed) UpdateDustToolbar();
        }
    }

    private async void OnPureNegFeedbackClick(object? sender, RoutedEventArgs e)
    {
        DustOptionsBtn.Flyout?.Hide();
        await new PureNegTrainingFeedbackDialog().ShowDialog(this);
    }
}
