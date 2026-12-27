using System.Collections.ObjectModel;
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

    public ObservableCollection<string> Files { get; } = new();
    public ImportConfig? Result { get; private set; }
    public bool AddToCurrent => CurrentRollChoice.IsChecked == true;
    private bool UsesRgbLight => LightSourceChoice.SelectedIndex == 1;

    public static readonly FuncValueConverter<string, string> FileName = new(path => Path.GetFileName(path) ?? "");
    public static readonly FuncValueConverter<string, string> Folder = new(path => Path.GetDirectoryName(path) ?? "");
    public static readonly FuncValueConverter<string, string> Extension = new(path => Path.GetExtension(path)?.TrimStart('.').ToUpperInvariant() ?? "");

    internal int FilmTypeChoice => Film1.IsChecked == true ? 1 : Film2.IsChecked == true ? 2 : Film3.IsChecked == true ? 3 : 0;
    private bool _calValid;
    private bool _calChecking;

    public ImportDialog() : this(Array.Empty<string>(), false) { }

    public ImportDialog(IEnumerable<string> initialPaths, bool canAddToCurrent)
    {
        InitializeComponent();
        RawFormatsHint.Text = string.Join(" · ", RawDecode.RawExtensions
            .OrderBy(extension => extension, StringComparer.Ordinal)
            .Select(extension => extension.ToUpperInvariant()));
        FileList.ItemsSource = Files;
        SetUpLensDetection();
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
        foreach (string path in initialPaths) Files.Add(path);
        UpdateFilesUi();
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
        UpdateReadyUi();
    }

    private void OnWorkflowChanged(object? sender, RoutedEventArgs e) => UpdateReadyUi();

    private void OnDestinationChanged(object? sender, RoutedEventArgs e)
    {
        if (ImportProcessingOptions is null) return;
        ImportProcessingOptions.IsVisible = !AddToCurrent;
        UpdateReadyUi();
    }

    private async Task AddPathsAsync(IEnumerable<string> paths)
    {
        var selection = await Task.Run(() => ImportFiles.Collect(paths));
        var existing = new HashSet<string>(Files, OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string path in selection.Images)
            if (existing.Add(path)) Files.Add(path);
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
        string issue = !AddToCurrent && UsesRgbLight && !_calValid
            ? _calChecking ? Loc.T("正在查找 RGB 校正图…") : Loc.T("请选择包含 RGB 校正图的文件夹。")
            : "";
        AdvancedOpticsExpander.Header = UsesRgbLight ? Loc.T("翻拍光源 · RGB 合成光") : Loc.T("翻拍光源 · 白光");
        if (UsesRgbLight) AdvancedOpticsExpander.IsExpanded = true;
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
        OkBtn.IsEnabled = Files.Count > 0 && issue.Length == 0;
        ReadyHint.Text = issue;
        ReadyHint.IsVisible = issue.Length > 0;
    }

    private void OnLightSourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CalRow is null) return;
        CalRow.IsVisible = UsesRgbLight;
        UpdateReadyUi();
    }

    private async void OnPickCal(object? sender, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("选择 RGB 校正图文件夹") });
        if (dirs.FirstOrDefault()?.TryGetLocalPath() is not { } dir) return;
        CalEdit.Text = dir;
        CalDetect.Text = Loc.T("识别中 …");
        CalDetect.IsVisible = true;
        _calValid = false;
        _calChecking = true;
        UpdateReadyUi();
        try
        {
            var r = await Task.Run(() => DecoupleCalibration.AutoIdentifyRgbFiles(dir));
            _calValid = true;
            CalDetect.Text = Loc.F($"识别到  R: {Path.GetFileName(r.R)}   G: {Path.GetFileName(r.G)}   B: {Path.GetFileName(r.B)}");
        }
        catch (Exception ex) { CalDetect.Text = Loc.T("识别失败：") + ex.Message; }
        finally { _calChecking = false; UpdateReadyUi(); }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private bool _acceptingImport;
    private async void OnAcceptClick(object? sender, RoutedEventArgs e)
    {
        if (_acceptingImport) return;
        _acceptingImport = true;
        try { await AcceptImportAsync(); }
        finally { _acceptingImport = false; }
    }

    private async Task AcceptImportAsync()
    {
        UpdateReadyUi();
        if (!OkBtn.IsEnabled) return;
        // Scanner and camera calibration remain separate even when splitting both.
        int scans = Files.Count(IsScan);
        if (scans > 0 && scans < Files.Count)
        {
            await new InfoDialog(Loc.T("不能混合扫描件和 RAW"),
                    Loc.T("请将扫描件和相机 RAW 分卷导入。"))
                .ShowDialog(this);
            return;
        }

        // Complete only the same first-file metadata read already started in the background.
        // An early click must not silently import without the default automatic correction.
        var lensDetection = await FinishLensDetectionAsync();
        if (!lensDetection.Current) return;
        var cfg = new ImportConfig
        {
            PathA = UsesRgbLight,
            CalDir = UsesRgbLight ? CalEdit.Text : null,
            IsPositiveFilm = FilmTypeChoice is 1 or 3,
            Monochrome = FilmTypeChoice is 2 or 3,
            Lensfun = lensDetection.Calibration,
            LensfunEnabled = lensDetection.Calibration is not null,
            AutoInvert = FilmTypeChoice is not (1 or 3) && AutoInvertChk.IsChecked == true,
            SplitStrips = SplitChk.IsChecked == true,
            // Left at Unspecified on purpose: that is now "detect", not "unanswered".
        };
        // The dialog's choices become the new defaults, so the next import opens on them.
        if (!AddToCurrent && (Settings.Current.AutoInvertOnImport != cfg.AutoInvert
            || !_rawRoll && Settings.Current.SplitStripsOnImport != cfg.SplitStrips))
        {
            if (!cfg.IsPositiveFilm) Settings.Current.AutoInvertOnImport = cfg.AutoInvert;
            if (!_rawRoll) Settings.Current.SplitStripsOnImport = cfg.SplitStrips;
            Settings.Save();
        }
        cfg.Paths.AddRange(Files);
        Result = cfg;
        Close(true);
    }
}
