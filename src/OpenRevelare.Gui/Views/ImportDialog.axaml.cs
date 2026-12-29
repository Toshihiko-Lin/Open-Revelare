using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

/// <summary>
/// Collect source files and film type before the first render and automatic analysis.
/// </summary>
public partial class ImportDialog : Window
{
    /// <summary>Scanner rolls remember the user's choice. RAW splitting is opt-in per roll.</summary>
    private static readonly HashSet<string> ScanExt = new(StringComparer.OrdinalIgnoreCase)
    { ".tif", ".tiff" };

    /// <summary>
    /// Use the decoder's content sniffing to distinguish scanner FFF and DNG from camera RAW.
    /// </summary>
    public static bool IsScan(string path)
    {
        if (ScanExt.Contains(System.IO.Path.GetExtension(path)) || RasterInput.IsPhoto(path)) return true;
        return RawDecode.HasRawExtension(path) && !RawDecode.IsRawExtension(path);
    }

    internal static readonly string[] FormatPresets =
    {
        "135", "135 Half-frame", "APS",
        "120 (645)", "120 (6x6)", "120 (6x7)", "120 (6x9)", "120 (6x12)", "120 (6x17)",
        "4x5", "5x7", "8x10",
    };

    public AvaloniaList<string> Files { get; } = new();
    public ImportConfig? Result { get; private set; }
    private bool? _acceptedDestination;
    public bool AddToCurrent => _acceptedDestination ?? CurrentRollChoice.IsChecked == true;
    public static readonly FuncValueConverter<string, string> RemoveName =
        new(path => Loc.T("移除文件") + " · " + Path.GetFileName(path));
    private bool UsesRgbLight => LightSourceChoice.SelectedIndex == 1;

    public static readonly FuncValueConverter<string, string> FileName = new(path => Path.GetFileName(path) ?? "");
    public static readonly FuncValueConverter<string, string> Folder = new(path => Path.GetDirectoryName(path) ?? "");
    public static readonly FuncValueConverter<string, string> Extension = new(path => Path.GetExtension(path)?.TrimStart('.').ToUpperInvariant() ?? "");

    internal int FilmTypeChoice => Film1.IsChecked == true ? 1 : Film2.IsChecked == true ? 2 : Film3.IsChecked == true ? 3 : 0;
    private enum CalState { Idle, Checking, Valid, Invalid }
    private CalState _calState;
    private int _calRequestGen;
    private string? _calPendingFolder;
    private string? _calMessage;
    internal Func<string, Task<(string R, string G, string B)>> IdentifyRgbAsync { get; set; } =
        dir => Task.Run(() => DecoupleCalibration.FindRgbCalFiles(dir));

    public ImportDialog() : this(Array.Empty<string>(), false) { }

    public ImportDialog(IEnumerable<string> initialPaths, bool canAddToCurrent)
        : this(initialPaths, canAddToCurrent, new ImportLensPreview()) { }

    internal ImportDialog(IEnumerable<string> initialPaths, bool canAddToCurrent, ImportLensPreview lensPreview)
    {
        _lensPreview = lensPreview;
        InitializeComponent();
        RawFormatsHint.Text = string.Join(" · ", RawDecode.RawExtensions
            .OrderBy(extension => extension, StringComparer.Ordinal)
            .Select(extension => extension.ToUpperInvariant()));
        FileList.ItemsSource = Files;
        SetUpLensDetection();
        SetUpCaptureProfiles();
        // Opens on whatever the last import chose (OnAcceptClick writes them back).
        Film0.IsChecked = true;
        (Settings.Current.AutoInvertOnImport ? AutoInvertChk : Manual).IsChecked = true;
        (Settings.Current.SplitStripsOnImport ? SplitChk : KeepWhole).IsChecked = true;
        Files.CollectionChanged += (_, change) =>
        {
            if (change.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
                _scanCount += change.NewItems!.Cast<string>().Count(IsScan);
            else
                _scanCount = Files.Count(IsScan);
            UpdateFilesUi();
        };
        DestinationRow.IsVisible = canAddToCurrent;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
            DropZone.Classes.Set("dragOver", e.DragEffects == DragDropEffects.Copy);
            e.Handled = true;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropZone.Classes.Remove("dragOver"));
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            DropZone.Classes.Remove("dragOver");
            var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? Array.Empty<string>();
            await AddPathsAsync(paths);
        });
        CalEdit.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) _ = CheckCalibrationAsync();
        };
        Files.AddRange(initialPaths.ToArray());
        if (Files.Count == 0) UpdateFilesUi();
    }

    private int _scanCount;
    private bool _rawRoll;

    private void UpdateFilesUi()
    {
        bool raw = Files.Count > 0 && !IsScan(Files[0]);
        if (_rawRoll != raw)
        {
            _rawRoll = raw;
            (!raw && Settings.Current.SplitStripsOnImport ? SplitChk : KeepWhole).IsChecked = true;
        }
        EmptyDropHint.IsVisible = Files.Count == 0;
        FileTray.IsVisible = Files.Count > 0;
        RestoreCaptureChoice(raw);
    }

    private void OnWorkflowChanged(object? sender, RoutedEventArgs e)
    {
        if (CaptureModeChoice is not null && SelectedCaptureMode == CaptureWorkflowMode.CameraRgbLight
            && sender is RadioButton { GroupName: "film" })
            _ = CheckCaptureAsync();
        else UpdateReadyUi();
    }

    private void OnDestinationChanged(object? sender, RoutedEventArgs e)
    {
        if (ImportProcessingOptions is null) return;
        ImportProcessingOptions.IsVisible = !AddToCurrent;
        if (!AddToCurrent) QueueLensDetection();
        _ = CheckCaptureAsync();
        _ = CheckCalibrationAsync();
    }

    private async Task AddPathsAsync(IEnumerable<string> paths)
    {
        var selection = await Task.Run(() => ImportFiles.Collect(paths));
        var existing = new HashSet<string>(Files, OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Files.AddRange(selection.Images.Where(existing.Add).ToArray());
        if (selection.Rejected.Length + selection.Projects.Length > 0)
            await new InfoDialog(Loc.T("部分文件未加入"),
                Loc.T("支持相机 RAW、TIFF、FFF、兼容的扫描 DNG 及 8 位 JPEG、BMP、PNG。请从主窗口打开工程。") + "\n\n" +
                string.Join("\n", selection.Rejected.Concat(selection.Projects).Select(System.IO.Path.GetFileName)))
                .ShowDialog(this);
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("添加底片文件"),
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("支持的底片文件")) { Patterns = ImageIo.OpenPatterns },
                new FilePickerFileType(Loc.T("所有文件")) { Patterns = new[] { "*" } },
            },
        });
        await AddPathsAsync(picked.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private async void OnAddFolder(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("选择底片文件夹") });
        if (dirs.FirstOrDefault()?.TryGetLocalPath() is not { } dir) return;
        await AddPathsAsync(new[] { dir });
    }

    private void OnRemoveFile(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string path }) Files.Remove(path);
    }

    private void OnClear(object? sender, RoutedEventArgs e) => Files.Clear();

    /// <summary>
    /// A scanner roll no longer answers for its own colour encoding here. TiffInputDetector reads
    /// what the file declares, and the preview shows a correctable notice when it had to fall back
    /// on convention — a decision the user can actually judge, because by then the picture is on
    /// screen. Asking upfront taxed every import for a minority of files.
    /// </summary>
    private void UpdateReadyUi()
    {
        if (OkBtn is null || ReadyHint is null) return;
        AdvancedOpticsExpander.IsVisible = AllowsPathA;
        bool rgb = AllowsPathA && UsesRgbLight;
        string issue = !rgb || (_calState == CalState.Valid && _calPendingFolder == CalEdit.Text) ? ""
            : _calState == CalState.Checking ? Loc.T("正在查找 RGB 校正图…") : Loc.T("请选择包含 RGB 校正图的文件夹。");
        CalDetect.IsVisible = rgb;
        CalDetect.Text = _calMessage ?? issue;
        AdvancedOpticsExpander.Header = UsesRgbLight ? Loc.T("翻拍光源 · RGB 合成光") : Loc.T("翻拍光源 · 白光");
        if (rgb) AdvancedOpticsExpander.IsExpanded = true;
        if (!AddToCurrent && _captureBlocker.Length > 0) issue = _captureBlocker;
        if (_scanCount > 0 && _scanCount < Files.Count) issue = Loc.T("请将扫描件和相机 RAW 分卷导入。");

        bool positive = FilmTypeChoice is 1 or 3;
        CalibrationChoices.IsVisible = !positive;
        PositiveImportHint.IsVisible = positive;
        bool split = SplitChk.IsChecked == true;
        string count = Files.Count == 1 ? Loc.T("1 个文件") : Loc.F($"{Files.Count} 个文件");
        string step = split ? Loc.T("检测画格") : Loc.T("直接导入");
        Pipeline.Text = Files.Count == 0 ? "" : count + " → " + step;
        if (Files.Count > 0 && !AddToCurrent)
            Pipeline.Text += " → " + (!positive && AutoInvertChk.IsChecked == true ? Loc.T("整卷自动分析") : Loc.T("手动校准"));
        OkBtn.Content = Files.Count == 0 ? Loc.T("导入") : split ? Loc.T("分割…") :
            Files.Count == 1 ? Loc.T("导入 1 个文件") : Loc.F($"导入 {Files.Count} 个文件");
        OkBtn.IsEnabled = !_acceptingImport && Files.Count > 0 && issue.Length == 0;
        ReadyHint.Text = issue;
        ReadyHint.IsVisible = issue.Length > 0;
    }

    private void OnLightSourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CalRow is null) return;
        CalRow.IsVisible = UsesRgbLight;
        _ = CheckCalibrationAsync();
    }

    private async void OnPickCal(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("选择 RGB 校正图文件夹") });
        if (dirs.FirstOrDefault()?.TryGetLocalPath() is not { } dir) return;
        if (CalEdit.Text == dir) await CheckCalibrationAsync();
        else CalEdit.Text = dir;
    }

    private async Task CheckCalibrationAsync()
    {
        int generation = ++_calRequestGen;
        string? folder = _calPendingFolder = AddToCurrent || !UsesRgbLight ? null : CalEdit.Text;
        _calMessage = null;
        _calState = string.IsNullOrWhiteSpace(folder) ? CalState.Idle : CalState.Checking;
        UpdateReadyUi();
        if (string.IsNullOrWhiteSpace(folder)) return;

        bool Current() => !_lensClosed && generation == _calRequestGen && folder == _calPendingFolder;
        try
        {
            var r = await IdentifyRgbAsync(folder);
            if (!Current()) return;
            _calState = CalState.Valid;
            _calMessage = Loc.F($"识别到  R: {Path.GetFileName(r.R)}   G: {Path.GetFileName(r.G)}   B: {Path.GetFileName(r.B)}");
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            _calState = CalState.Invalid;
            _calMessage = Loc.T("识别失败：") + ex.Message;
        }
        UpdateReadyUi();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private sealed record Submission(string[] Paths, bool Append, int Film, bool Split, bool Auto, string? RgbFolder);
    private bool _acceptingImport;

    private async void OnAcceptClick(object? sender, RoutedEventArgs e)
    {
        UpdateReadyUi();
        if (!OkBtn.IsEnabled) return;
        var request = new Submission(Files.ToArray(), AddToCurrent, FilmTypeChoice, SplitChk.IsChecked == true,
            AutoInvertChk.IsChecked == true, AllowsPathA && UsesRgbLight ? _calPendingFolder : null);
        _acceptingImport = true;
        OkBtn.IsEnabled = false;
        try
        {
            // Append routes through AddImagesAsync, inheriting all processing and optics from the open roll.
            var cfg = new ImportConfig { SplitStrips = request.Split, AutoInvert = false };
            cfg.Paths.AddRange(request.Paths);
            if (!request.Append)
            {
                cfg.IsPositiveFilm = request.Film is 1 or 3;
                cfg.Monochrome = request.Film is 2 or 3;
                cfg.AutoInvert = !cfg.IsPositiveFilm && request.Auto;
                cfg.FilmSystemProfile = SelectedFilmSystemProfile;
                cfg.CaptureProfile = SelectedCaptureProfile;
                cfg.CaptureMode = SelectedCaptureMode;
                cfg.PathA = !cfg.IsPositiveFilm && request.RgbFolder is not null;
                cfg.CalDir = cfg.PathA ? request.RgbFolder : null;
                ApplyOpticalReferences(cfg);
                cfg.Lensfun = await FinishLensDetectionAsync(request.Paths[0]);
                if (_lensClosed) return;
                cfg.LensfunEnabled = cfg.Lensfun is not null;
                bool scan = IsScan(request.Paths[0]);
                var settings = Settings.Current;
                if (!cfg.IsPositiveFilm) settings.AutoInvertOnImport = cfg.AutoInvert;
                if (scan)
                {
                    settings.SplitStripsOnImport = cfg.SplitStrips;
                    settings.LastScannerCaptureProfileId = cfg.CaptureProfile?.Id;
                    settings.LastScannerCaptureMode = cfg.CaptureMode;
                }
                else
                {
                    settings.LastCameraCaptureProfileId = cfg.CaptureProfile?.Id;
                    settings.LastCameraCaptureMode = cfg.CaptureMode;
                }
                Settings.Save();
            }
            _acceptedDestination = request.Append;
            Result = cfg;
            Close(true);
        }
        finally
        {
            _acceptingImport = false;
            if (!_lensClosed) UpdateReadyUi();
        }
    }
}
