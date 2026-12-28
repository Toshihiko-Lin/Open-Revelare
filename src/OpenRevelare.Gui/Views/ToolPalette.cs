using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace OpenRevelare.Gui.Views;

// The placement belongs to the floating shell, independent of where its content lives.
internal sealed class ToolPalette
{
    private readonly MainWindow _owner;
    private readonly Border _shell, _header, _body, _dockHeader;
    private readonly Button _collapse;
    private Point? _position;
    private Point _offset;
    private IPointer? _pointer;
    private bool _collapsed;

    public ToolPalette(MainWindow owner, Border shell, Border header, Border body, Border dockHeader, Button collapse)
    {
        (_owner, _shell, _header, _body, _dockHeader, _collapse) = (owner, shell, header, body, dockHeader, collapse);
        owner.DustFloatingHost.SizeChanged += (_, _) => Layout();
        owner.PreviewViewport.SizeChanged += (_, _) => Layout();
        shell.SizeChanged += (_, _) => Layout();
        header.PointerPressed += (_, e) =>
        {
            if (_pointer != null || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed ||
                (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null) return;
            _offset = e.GetPosition(shell);
            _pointer = e.Pointer;
            e.Pointer.Capture(header);
            e.Handled = true;
        };
        header.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _pointer) return;
            _position = e.GetPosition(owner.DustFloatingHost) - _offset;
            Layout();
            e.Handled = true;
        };
        header.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _pointer) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        header.PointerCaptureLost += (_, _) => _pointer = null;
        collapse.Click += (_, _) =>
        {
            _collapsed = !_collapsed;
            SetBodyVisible(!_collapsed);
            RefreshLabel();
        };
    }

    public void RefreshLabel()
    {
        string label = Loc.T(_collapsed ? "展开面板" : "收起面板");
        ToolTip.SetTip(_collapse, label);
        AutomationProperties.SetName(_collapse, label);
    }

    public void Show(bool active, bool cinema, bool detached)
    {
        bool floating = active && !cinema && !detached;
        if (!floating) _pointer?.Capture(null);
        _shell.IsVisible = _header.IsVisible = floating;
        _dockHeader.IsVisible = detached;
        SetBodyVisible(!floating || !_collapsed);
        if (!floating) _body.MaxHeight = double.PositiveInfinity;
        Layout();
    }

    private void SetBodyVisible(bool visible)
    {
        WorkbenchSuspensionController.SetActive(_body, visible);
        _body.IsVisible = visible;
    }

    private void Layout()
    {
        var host = _owner.DustFloatingHost;
        var area = host.Bounds.Size;
        if (!_shell.IsVisible || area.Width <= 0 || area.Height <= 0) return;
        _body.MaxHeight = Math.Clamp(area.Height - 140, 0, 560);
        if (_position is not { } position)
        {
            var viewport = _owner.PreviewViewport;
            if (viewport.Bounds.Width <= 0 ||
                viewport.TranslatePoint(new Point(viewport.Bounds.Width, 0), host) is not { } edge) return;
            position = new Point(edge.X - _shell.Width - 14, edge.Y + 14);
        }
        double x = Math.Clamp(position.X, 8, Math.Max(8, area.Width - _shell.Width - 8));
        double y = Math.Clamp(position.Y, 8, Math.Max(8, area.Height - _shell.Bounds.Height - 8));
        if (_position.HasValue) _position = new Point(x, y);
        Canvas.SetLeft(_shell, x);
        Canvas.SetTop(_shell, y);
    }
}
