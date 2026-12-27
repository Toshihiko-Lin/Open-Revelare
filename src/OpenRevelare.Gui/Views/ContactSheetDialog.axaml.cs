using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

/// <summary>
/// Contact-sheet preview. The roll is processed to thumbnails first and shown here for approval;
/// only then does the caller ask for a filename. Processing costs a pass over the whole roll, so
/// committing to a save path before seeing the result is the wrong way round — and a bad frame is
/// far easier to spot on the sheet than in the film strip.
///
/// This is also where the roll's identification fields and the sheet's light/dark look are set,
/// because both are printed into the exported image. The preview re-composes as you type.
///
/// Dialog result: 导出印样… → true; 关闭/Esc → false.
/// </summary>
public partial class ContactSheetDialog : Window
{
    private readonly IReadOnlyList<ImageBuffer> _thumbs = new List<ImageBuffer>();
    private readonly bool _hdrAvailable;
    private readonly RollNotes? _notes;
    private bool _ready;
    private readonly DispatcherTimer _footerTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private int _zoom;
    private Point? _wheelAnchor;
    private Point _panStart;
    private Vector _panOffset;
    private ContactSheet.Layout? _layout;

    private const int PreviewWidth = 1000;
    private const int MatInset = 16;

    /// <summary>The look the user settled on — read by the caller to export with.</summary>
    public SheetTemplate SelectedTemplate { get; private set; } = Settings.Current.SheetTemplate;
    public SheetStyle Style { get; private set; } = Settings.Current.SheetStyle;

    /// <summary>The page proportion the user settled on — likewise read back for the export.</summary>
    public SheetAspect Aspect { get; private set; } = Settings.Current.SheetAspect;

    /// <summary>Which way round that proportion is read.</summary>
    public SheetOrientation Orientation { get; private set; } = Settings.Current.SheetOrientation;

    public SheetExportSize ExportSize { get; private set; } = Settings.Current.SheetExportSize;

    /// <summary>
    /// Write the HDR sheet (D-031): the frames at the roll's HDR target, the paper at SDR white —
    /// a gain-map JPEG or a float32 TIFF. Its own switch rather than the roll's, because the sheet
    /// is a deliverable of its own: a lab print of an HDR roll is a perfectly good thing to want.
    /// Follows the roll on opening; not remembered, since it is a per-roll fact and not a taste.
    /// The preview here is an SDR surface and shows the SDR sheet either way — the switch changes
    /// what the FILE is.
    /// </summary>
    public bool WriteHdr { get; private set; }

    public ContactSheetDialog()
    {
        InitializeComponent();
        PaneGrip.Attach(ContactSheetSplitter, Dock.Right, () => SettingsPanel.Width, width =>
        {
            Settings.Current.ContactSheetPanelWidth = width;
            ArrangeSettings(Bounds.Width < 900);
        });
        SizeChanged += (_, _) => ArrangeSettings(Bounds.Width < 900);
        Mat.SizeChanged += (_, _) => SizePaper();
        Mat.AddHandler(PointerWheelChangedEvent, OnZoomWheel, RoutingStrategies.Tunnel);
        _footerTimer.Tick += (_, _) =>
        {
            _footerTimer.Stop();
            if (_notes is null || _layout is null || Disp.Source is not RenderTargetBitmap page) return;
            SheetComposer.RedrawMetadata(page, _layout, _notes, Options);
            Disp.InvalidateVisual();
        };
    }

    private void ArrangeSettings(bool narrow)
    {
        DrawerToggle.IsVisible = narrow;
        ContactSheetSplitter.IsVisible = !narrow;
        Grid.SetColumnSpan(Mat, narrow ? 3 : 1);
        double available = Bounds.Width - 40 - 16 - ContactSheetSplitter.Width - 380;
        SettingsHeader.Width = SettingsPanel.Width = narrow ? 308 : Math.Min(Settings.Current.ContactSheetPanelWidth ?? 308, available);
        Grid.SetRow(SettingsHeader, narrow ? 2 : 0);
        SettingsHeader.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(16, 0, 0, 14);
        Grid.SetRowSpan(SettingsPanel, narrow ? 1 : 2);
        SettingsPanel.Padding = narrow ? new Thickness(12) : default;
        SettingsPanel.IsVisible = !narrow || DrawerToggle.IsChecked == true;
    }

    private void OnDrawerChanged(object? sender, RoutedEventArgs e) =>
        SettingsPanel.IsVisible = !DrawerToggle.IsVisible || DrawerToggle.IsChecked == true;

    private void OnTabClick(object? sender, RoutedEventArgs e)
    {
        if (DrawerToggle.IsVisible) DrawerToggle.IsChecked = true;
    }

    private void OnArchiveChanged(object? sender, RoutedEventArgs e)
    {
        if (ArchiveTab.IsChecked == true) OnTabClick(sender, e);
    }

    /// <param name="hdrAvailable">Whether the caller can write an HDR sheet at all — an HDR roll
    /// with its extended cells rendered. Off, the switch is hidden rather than greyed: on an SDR
    /// roll there is nothing to explain.</param>
    public ContactSheetDialog(IReadOnlyList<ImageBuffer> thumbs, RollNotes notes, bool hdrAvailable = false) : this()
    {
        _thumbs = thumbs;
        _notes = notes;
        _hdrAvailable = hdrAvailable;
        DataContext = notes;

        HdrPanel.IsVisible = hdrAvailable;
        WriteHdr = hdrAvailable;
        HdrBox.IsChecked = WriteHdr;

        if (!Enum.IsDefined(SelectedTemplate)) SelectedTemplate = SheetTemplate.ClassicArchival;
        ((RadioButton)TemplatePanel.Children[(int)SelectedTemplate]).IsChecked = true;
        if (Style == SheetStyle.Light) StyleLight.IsChecked = true; else StyleDark.IsChecked = true;
        if (!Enum.IsDefined(Aspect)) Aspect = SheetAspect.Auto;
        ((RadioButton)AspectPanel.Children[(int)Aspect]).IsChecked = true;
        if (!Enum.IsDefined(ExportSize)) ExportSize = SheetExportSize.Medium;
        ((RadioButton)SizePanel.Children[(int)ExportSize]).IsChecked = true;
        if (Orientation == SheetOrientation.Landscape) OrientWide.IsChecked = true;
        else OrientTall.IsChecked = true;
        SyncOrientEnabled();
        _ready = true;

        notes.PropertyChanged += OnNotesChanged;
        Recompose();
    }

    private void OnNotesChanged(object? sender, PropertyChangedEventArgs e)
    {
        _footerTimer.Stop();
        _footerTimer.Start();
    }

    private void OnTemplateChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true } choice) return;
        SelectedTemplate = (SheetTemplate)TemplatePanel.Children.IndexOf(choice);
        Settings.Current.SheetTemplate = SelectedTemplate;
        Settings.Save();
        Recompose();
    }

    private void OnStyleChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true }) return;
        Style = sender == StyleLight ? SheetStyle.Light : SheetStyle.Dark;
        // Remembered across sessions: which look you print is a standing preference, not a
        // per-roll decision.
        Settings.Current.SheetStyle = Style;
        Settings.Save();
        Recompose();
    }

    private void OnAspectChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true } choice) return;
        Aspect = (SheetAspect)AspectPanel.Children.IndexOf(choice);
        Settings.Current.SheetAspect = Aspect;
        Settings.Save();
        SyncOrientEnabled();
        Recompose();
    }

    private void OnOrientChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true }) return;
        Orientation = sender == OrientTall
            ? SheetOrientation.Portrait : SheetOrientation.Landscape;
        Settings.Current.SheetOrientation = Orientation;
        Settings.Save();
        Recompose();
    }

    private void OnSizeChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true } choice) return;
        ExportSize = (SheetExportSize)SizePanel.Children.IndexOf(choice);
        Settings.Current.SheetExportSize = ExportSize;
        Settings.Save();
        UpdateInfo();
    }

    private void OnHdrChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        WriteHdr = _hdrAvailable && HdrBox.IsChecked == true;
        // Nothing to recompose: the page is the same, only the file changes. The label says which.
        UpdateInfo();
    }

    /// <summary>A square page is the same page either way round, so the choice is greyed there
    /// rather than left live and inert. The stored preference is untouched — switching back to
    /// 4:3 restores whichever way round the user last wanted it.</summary>
    private void SyncOrientEnabled() => OrientPanel.IsEnabled = Aspect != SheetAspect.Square;

    private void SizePaper()
    {
        if (Disp.Source is not { } page || Mat.Bounds.Width <= 0 || Mat.Bounds.Height <= 0) return;
        double inset = MatInset + PaperEdge.BorderThickness.Left;
        double scale = _zoom != 0 ? _zoom :
            Math.Min(Math.Max(1, Mat.Bounds.Width - 2 * inset) / page.Size.Width,
                     Math.Max(1, Mat.Bounds.Height - 2 * inset) / page.Size.Height);
        Disp.Width = page.Size.Width * scale;
        Disp.Height = page.Size.Height * scale;
    }

    private void OnViewChanged(object? sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { IsChecked: true }) return;
        var anchor = _wheelAnchor ?? new Point(Mat.Bounds.Width / 2, Mat.Bounds.Height / 2);
        var local = Mat.TranslatePoint(anchor, Disp) ?? default;
        double x = Math.Clamp(local.X / Math.Max(1, Disp.Bounds.Width), 0, 1);
        double y = Math.Clamp(local.Y / Math.Max(1, Disp.Bounds.Height), 0, 1);
        _zoom = sender == DetailView ? 1 : sender == DoubleView ? 2 : 0;
        Disp.Stretch = sender == DetailView ? Stretch.None : Stretch.Uniform;
        SizePaper();
        // Wait for the new extent before setting Offset, which ScrollViewer clamps immediately.
        Mat.UpdateLayout();
        Mat.Offset = new Vector(PaperEdge.BorderThickness.Left + x * Disp.Width - anchor.X,
                                PaperEdge.BorderThickness.Top + y * Disp.Height - anchor.Y);
    }

    private void OnZoomWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0) return;
        e.Handled = true;
        _wheelAnchor = e.GetPosition(Mat);
        var next = e.Delta.Y > 0 ? (FitView.IsChecked == true ? DetailView : DoubleView)
                                : (DoubleView.IsChecked == true ? DetailView : FitView);
        next.IsChecked = true;
        _wheelAnchor = null;
    }

    private void OnPanStart(object? sender, PointerPressedEventArgs e)
    {
        if (FitView.IsChecked == true || !e.GetCurrentPoint(Mat).Properties.IsLeftButtonPressed) return;
        _panStart = e.GetPosition(Mat);
        _panOffset = Mat.Offset;
        e.Pointer.Capture(Mat);
        e.Handled = true;
    }

    private void OnPanMove(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Captured == Mat && e.GetCurrentPoint(Mat).Properties.IsLeftButtonPressed)
            Mat.Offset = _panOffset + (_panStart - e.GetPosition(Mat));
    }

    private void OnPanEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == Mat) e.Pointer.Capture(null);
    }

    private SheetComposer.Options Options => new()
    {
        Template = SelectedTemplate, Style = Style, Aspect = Aspect, Orientation = Orientation,
    };

    private void Recompose()
    {
        _footerTimer.Stop();
        Mat.Classes.Set("darkPaper", Style == SheetStyle.Dark);
        if (_notes is null || _thumbs.Count == 0) return;
        var opt = Options;
        var grid = SheetComposer.BuildGrid(_thumbs, PreviewWidth, opt);
        _layout = grid.Layout;
        var old = Disp.Source as RenderTargetBitmap;
        Disp.Source = SheetComposer.Compose(grid, _notes, opt);
        old?.Dispose();
        SizePaper();
        UpdateInfo();
    }

    private void UpdateInfo()
    {
        if (_layout is null) return;
        // Report the size the export will be, not the preview's — planning only, no pixels.
        var opt = Options;
        int limit = SheetComposer.ExportGridLimit(_thumbs, opt, ExportSize);
        PixelSize size = SheetComposer.SizeFor(_thumbs, limit, opt);
        double megapixels = (double)size.Width * size.Height / 1_000_000;
        string text = Loc.F(
            $"{_thumbs.Count} 帧 · {_layout.Cols}×{_layout.Rows} · 导出 {size.Width}×{size.Height} · {megapixels:F1} MP");
        if (WriteHdr) text += " · HDR";
        InfoLbl.Text = text;
    }

    protected override void OnClosed(System.EventArgs e)
    {
        _footerTimer.Stop();
        if (_notes is not null) _notes.PropertyChanged -= OnNotesChanged;
        (Disp.Source as RenderTargetBitmap)?.Dispose();
        base.OnClosed(e);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnExportClick(object? sender, RoutedEventArgs e) => Close(true);
}
