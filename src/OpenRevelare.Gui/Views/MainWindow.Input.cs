using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    internal enum EscapeAction { None, Tour, Flyout, Loupe, Sample, Edit, Calibration }
    internal static EscapeAction ResolveEscape(bool tour, bool flyout, bool sample, bool edit, bool calibration, bool loupe = false) =>
        tour ? EscapeAction.Tour : flyout ? EscapeAction.Flyout : loupe ? EscapeAction.Loupe : sample ? EscapeAction.Sample :
        edit ? EscapeAction.Edit : calibration ? EscapeAction.Calibration : EscapeAction.None;

    internal static bool InsertAfter(Point point, Rect item, bool horizontal) =>
        horizontal ? point.X > item.Center.X : point.Y > item.Center.Y;

    internal enum WheelTarget { Other, Preview, Rail, Timeline, Inspector }
    internal static WheelTarget WheelOwner(IEnumerable<string?> ancestors)
    {
        foreach (string? name in ancestors)
            switch (name)
            {
                case nameof(PreviewViewport): return WheelTarget.Preview;
                case nameof(FilmRail): case nameof(FilmStrip): return WheelTarget.Rail;
                case nameof(DiTimelineContainer): case nameof(DiTimelineList): return WheelTarget.Timeline;
                case nameof(InspectorWorkspace): case nameof(FilmCalibrationPanel): return WheelTarget.Inspector;
            }
        return WheelTarget.Other;
    }

    private void RouteWorkspaceWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Source is not Visual source) return;
        var owner = WheelOwner(source.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.Name));
        switch (owner)
        {
            case WheelTarget.Preview:
                OnViewportWheel(sender, e);
                return;
            case WheelTarget.Timeline:
                if (DiTimelineList.Scroll is { } timeline)
                    timeline.Offset = timeline.Offset.WithX(timeline.Offset.X - 48 * (e.Delta.X == 0 ? e.Delta.Y : e.Delta.X));
                break;
            case WheelTarget.Rail:
                if (FilmStrip.Scroll is { } rail) rail.Offset = rail.Offset.WithY(rail.Offset.Y - 48 * e.Delta.Y);
                break;
            case WheelTarget.Inspector:
                var panel = Vm?.IsFilmCalibrationOpen == true ? CalibrationScroll : PanelScroll;
                panel.Offset = panel.Offset.WithY(panel.Offset.Y - 48 * e.Delta.Y);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private bool _renumberQueued;
    private void RenumberTimeline()
    {
        if (_renumberQueued) return;
        _renumberQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _renumberQueued = false;
            if (Vm is not { } vm) return;
            for (int i = 0; i < vm.Frames.Count; i++) vm.Frames[i].TimelineNumber = $"#{i + 1:00}";
            RefreshTimeline();
        });
    }
}
