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
        if (OperatingSystem.IsWindows()) WindowsPreview.SetManagedOverlayActive(active || _managedCropOverlay);
        WorkspaceSurface.IsHitTestVisible = !active;
        KeyboardNavigation.SetTabNavigation(OnboardingOverlay, KeyboardNavigationMode.Cycle);
        OnboardingOverlay.IsVisible = active;
        if (!active)
        {
            QueueWindowsPresentation();
            OnboardingTourButton.Focus();
            return;
        }
        TourCount.Text = $"{vm.OnboardingStep} / {vm.TotalOnboardingSteps}";
        (TourTitle.Text, TourBody.Text) = vm.OnboardingStep switch
        {
            1 => (Loc.T("底片建档"), Loc.T("在修片中建立整卷基准。遇到曝光异常的底片，可单独抢救一帧。")),
            2 => (Loc.T("整卷处理管线"), Loc.T("现代适合场景线性调整，电影 DI 用印片光和胶片 LUT。切换时保留两套参数。")),
            3 => (Loc.T("专属右侧工作台"), Loc.T("右侧工具随管线切换。构图和镜头校正沿用同一套设置。")),
            4 => (Loc.T("底片列表与滚轮缩放"), Loc.T("在画面上滚动可缩放。移到左侧底片栏或下方时间线，滚轮就能浏览整卷。")),
            _ => (Loc.T("成品与专业交接导出"), Loc.T("选择成品图像，或导出场景线性 DNG、Cineon 对数 TIFF 继续调色。")),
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
            3 => vm.IsFilmCalibrationOpen ? FilmCalibrationPanel : InspectorWorkspace,
            4 => DiTimelineContainer.IsVisible ? DiTimelineContainer : FilmRail,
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
