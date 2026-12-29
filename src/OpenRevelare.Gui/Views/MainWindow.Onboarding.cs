using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    private async Task MaybeShowOnboarding()
    {
        FirstUseGuide.IsVisible = false;
        if (Vm is not { ShowWelcome20: true } vm) return;
        var welcome = new Welcome20Dialog();
        if (await welcome.ShowDialog<bool>(this)) vm.StartOnboardingTour(welcome.RememberChoice);
        else vm.DismissWelcome20(welcome.RememberChoice);
    }
    private void OnWelcome20Click(object? sender, RoutedEventArgs e) => _ = Welcome20Dialog.ShowFromMenuAsync(this, Vm);
    private void OnTourClick(object? sender, RoutedEventArgs e) => Vm?.StartOnboardingTour();
    private void OnTourSkip(object? sender, RoutedEventArgs e) => Vm?.CompleteOnboarding();
    private void OnTourBack(object? sender, RoutedEventArgs e) => Vm?.PreviousOnboardingStep();
    private void OnTourNext(object? sender, RoutedEventArgs e) => Vm?.NextOnboardingStep();
    private void OnTourKey(object? sender, KeyEventArgs e)
    {
        if (Vm?.IsOnboardingActive != true) return;
        if (e.Key == Key.Escape) Vm.CompleteOnboarding();
        else if (e.Key is Key.Enter or Key.Space or Key.Tab) return;
        e.Handled = true;
    }

    private void UpdateTour()
    {
        if (Vm is not { } vm) return;
        bool active = vm.IsOnboardingActive;
        UpdateWorkspaceLayout();
        UpdateManagedOverlay();
        WorkspaceSurface.IsHitTestVisible = !active;
        KeyboardNavigation.SetTabNavigation(OnboardingOverlay, KeyboardNavigationMode.Cycle);
        OnboardingOverlay.IsVisible = active;
        if (!active)
        {
            QueueWindowsPresentation();
            if (FilmCalibrationEntryButton.IsEffectivelyVisible) FilmCalibrationEntryButton.Focus();
            else Focus();
            return;
        }
        TourCount.Text = $"{vm.OnboardingStep} / {vm.TotalOnboardingSteps}";
        (TourTitle.Text, TourBody.Text) = vm.OnboardingStep switch
        {
            1 => (Loc.T("底片校准"), Loc.T("先校准整卷。曝光异常的帧可单独校准。")),
            2 => (Loc.T("冲印方式"), Loc.T("标准调整场景光影，电影 DI 调印片光，相纸放印调曝光和滤色。三套参数分别保存。")),
            3 => (Loc.T("右侧面板"), Loc.T("工具随冲印方式切换。构图和镜头校正设置通用。")),
            4 => (Loc.T("浏览与缩放"), Loc.T("用滚轮缩放，用底片栏、时间线或片夹浏览。")),
            _ => (Loc.T("导出"), Loc.T("导出成片，或导出场景线性 DNG、Cineon 对数 TIFF 继续调色。")),
        };
        TourNext.Content = vm.IsLastOnboardingStep ? Loc.T("完成") : Loc.T("下一步");
        TourNext.Focus();
        PositionTour();
        Dispatcher.UIThread.Post(PositionTour, DispatcherPriority.Render);
    }

    private void PositionTour()
    {
        if (Vm is not { IsOnboardingActive: true } vm || OnboardingOverlay.Bounds.Width <= 0 ||
            TourPopover.Bounds.Height <= 0) return;
        Control target = vm.OnboardingStep switch
        {
            1 => FilmCalibrationEntryButton,
            2 => RollPipelineButton,
            3 => InspectorWorkspace,
            4 => DarkroomCarrierBar.IsVisible ? DarkroomCarrierBar : DiTimelineContainer.IsVisible ? DiTimelineContainer : FilmRail,
            _ => ExportButton,
        };
        Rect area = new(OnboardingOverlay.Bounds.Size);
        Rect hole = default;
        if (target.IsEffectivelyVisible && target.TranslatePoint(default, OnboardingOverlay) is { } origin)
            hole = new Rect(origin, target.Bounds.Size).Inflate(3).Intersect(area);
        bool visible = hole.Width > 6 && hole.Height > 6;
        TourRing.IsVisible = visible;
        TourScrim.Data = visible ? new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(area), new RectangleGeometry(hole)) : new RectangleGeometry(area);
        TourRing.Width = hole.Width;
        TourRing.Height = hole.Height;
        Canvas.SetLeft(TourRing, hole.X);
        Canvas.SetTop(TourRing, hole.Y);
        double h = TourPopover.Bounds.Height;
        double x = (area.Width - 300) / 2, y = (area.Height - h) / 2;
        if (visible)
        {
            if (hole.Height > area.Height / 2)
                x = hole.Center.X > area.Center.X ? hole.Left - 312 : hole.Right + 12;
            else
            {
                x = hole.Center.X - 150;
                y = hole.Bottom + h + 24 < area.Height ? hole.Bottom + 12 : hole.Top - h - 12;
            }
        }
        Canvas.SetLeft(TourPopover, Math.Clamp(x, 10, Math.Max(10, area.Width - 310)));
        Canvas.SetTop(TourPopover, Math.Clamp(y, 10, Math.Max(10, area.Height - h - 10)));
    }
}
