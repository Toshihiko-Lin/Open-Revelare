using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

/// <summary>Routes manual tools separately from the automatic mask editor.</summary>
internal sealed class ManualDustView
{
    private readonly MainWindow _view;
    private readonly Action _redraw;
    private readonly ManualDustController _tool = new();
    private MainViewModel? Vm => _view.DataContext as MainViewModel;
    private DustOverlayGeometry? _geometry;
    private Rect _box;
    private Point? _cursor;
    private bool _enabled;
    private double _zoom = 1;
    public DustDetailPreview Preview { get; }
    public DustDetailPreview Patch { get; }

    public ManualDustView(MainWindow view, Action arm, Action updateLayout, Action redraw)
    {
        _view = view;
        _redraw = redraw;
        void Retire(Avalonia.Media.Imaging.Bitmap? bitmap)
        {
            if (Vm is { } vm) vm.Retire(bitmap);
            else bitmap?.Dispose();
        }
        Preview = new(() => { view.DustDetail.Source = Preview?.Bitmap; redraw(); }, Retire);
        Patch = new(() => { updateLayout(); redraw(); }, Retire);
        view.DustHeal.Click += (_, _) => { _tool.Mode = DustSpotMode.Heal; arm(); };
        view.DustClone.Click += (_, _) => { _tool.Mode = DustSpotMode.Clone; arm(); };
        BindPercent(view.DustFeather, view.DustFeatherReadout, value => _tool.Feather = value);
        BindPercent(view.DustOpacity, view.DustOpacityReadout, value => _tool.Opacity = value);
        BindPercent(view.DustThreshold, view.DustThresholdReadout, value => _tool.VisualizeThreshold = value);
        view.DustSticky.IsCheckedChanged += (_, _) =>
        {
            _tool.StickyCloneSource = view.DustSticky.IsChecked == true;
            Rebuild();
        };
        view.DustVisualizeBtn.Click += (_, _) => Visualize(view.DustVisualizeBtn.IsChecked == true);
        view.DustThreshold.ValueChanged += (_, _) => UpdateDetail();
    }

    private static void BindPercent(Slider slider, TextBlock readout, Action<double> setValue)
    {
        void SyncValue()
        {
            setValue(slider.Value);
            readout.Text = $"{slider.Value * 100:F0}%";
        }
        SyncValue();
        slider.ValueChanged += (_, _) => SyncValue();
    }

    private void Visualize(bool value)
    {
        _tool.VisualizeSpots = value;
        _view.DustVisualizeBtn.IsChecked = value;
        _view.DustThreshold.IsVisible = _view.DustThresholdReadout.IsVisible = value;
        UpdateDetail();
    }

    public void UpdateDetail()
    {
        Preview.Update(_tool.VisualizeSpots ? Vm?.DustPositive : null, _tool.VisualizeThreshold);
        Patch.Update(_tool.VisualizeSpots ? Vm?.Patch?.Frame.Pixels : null, _tool.VisualizeThreshold);
    }

    public void Sync(bool open, bool manual, bool painting, bool comparing, Rect? box, double zoom)
    {
        _enabled = open && manual && !comparing;
        _view.ManualOptions.IsVisible = _view.ManualModes.IsVisible = manual;
        _view.ManualModes.IsEnabled = _view.DustAddBtn.IsEnabled;
        _view.DustClone.IsChecked = painting && _tool.Mode == DustSpotMode.Clone;
        _view.DustHeal.IsChecked = painting && _tool.Mode == DustSpotMode.Heal;
        if (!open)
        {
            _tool.Reset();
            _cursor = null;
            Visualize(false);
        }
        Layout(box, zoom);
    }

    public void Layout(Rect? box, double zoom)
    {
        _box = box ?? default;
        _zoom = zoom;
        _geometry = _enabled && box.HasValue ? Vm?.DustGeometry : null;
        _tool.SetSize(Vm?.DustSourceSize ?? default);
        Rebuild();
    }

    public void SpotsChanged()
    {
        _tool.Select(null);
        Rebuild();
    }

    private void Rebuild()
    {
        var spots = Vm?.ManualSpots ?? [];
        var visible = _tool.HideSpotMarkers
            ? (_tool.SelectedSpotIndex is int i && (uint)i < spots.Count ? new[] { spots[i] } : Array.Empty<DustSpot>())
            : spots;
        int? selected = _tool.HideSpotMarkers ? (visible.Count > 0 ? 0 : null) : _tool.SelectedSpotIndex;
        _view.DustMarkers.Rebuild(visible, selected, _geometry, _box, _zoom, Vm?.DustSourceSize ?? default);
        Cursor(_cursor);
        _redraw();
    }

    public void Cursor(Point? normal)
    {
        _cursor = normal;
        if (_geometry is not { } geometry || _tool.ManualSource is not { } source ||
            _tool.SelectedSpotIndex.HasValue)
        {
            _view.DustMarkers.UpdateSource(null, null);
            return;
        }
        var target = _tool.Anchor ?? (normal is { } n ? geometry.Source(n.X, n.Y) : ((double, double)?)null);
        if (target is { } p) source = _tool.SourceAt(p) ?? source;
        _view.DustMarkers.UpdateSource(geometry.Display(source, _box), target is { } t ? geometry.Display(t, _box) : null);
    }

    public bool Press(Point normal, KeyModifiers modifiers)
    {
        if (!_enabled || _geometry is null || Vm is not { } vm) return true;
        var point = _geometry.Source(normal.X, normal.Y);
        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            _tool.PickSource(point);
            _view.DustReviewStatus.Text = Loc.T("已设置源点，单击或拖动进行修复。");
        }
        else if (modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta))
            _tool.Select(_tool.HitTestSpot(vm.ManualSpots, point));
        else
        {
            _tool.BeginStroke(point, vm.DustBrushSize);
            Rebuild();
            return false;
        }
        _cursor = normal;
        Rebuild();
        return true;
    }

    public void Append(Point normal)
    {
        if (_tool.Anchor.HasValue && _geometry is { } geometry)
            _tool.AppendStrokePoint(geometry.Source(normal.X, normal.Y));
    }

    public void Finish(IReadOnlyList<Point> samples, bool erase)
    {
        if (samples.Count == 0 || Vm is not { } vm) return;
        if (erase && _geometry is { } geometry)
            vm.EraseManualDust(_tool, samples.Select(p => geometry.Source(p.X, p.Y)));
        else if (_tool.Anchor.HasValue)
        {
            vm.EditManualDust(_tool, _tool.CompleteStroke());
            _view.DustReviewStatus.Text = Loc.T("拖动修复划痕，Alt+单击取样，Ctrl+单击选择，Delete 删除，H 隐藏标记。");
        }
        Rebuild();
    }

    public bool KeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.A) Visualize(!_tool.VisualizeSpots);
        else if (!_enabled || _tool.Anchor.HasValue) return false;
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.H)
        {
            _tool.HideSpotMarkers = !_tool.HideSpotMarkers;
            Rebuild();
        }
        else if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets)
            _view.DustFeather.Value = Math.Clamp(_tool.Feather + (e.Key == Key.OemOpenBrackets ? -.05 : .05), .05, 1);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Delete or Key.Back && _tool.SelectedSpotIndex.HasValue)
            Vm?.EditManualDust(_tool, null, delete: true);
        else return false;
        return true;
    }
}
