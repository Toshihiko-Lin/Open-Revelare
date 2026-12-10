using System.Collections.ObjectModel;
using Avalonia.Controls;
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
    /// <summary>Scanner output — the inputs that may hold several negatives in one file and so
    /// go through the split pre-pass. Camera RAW is one frame per file and skips it.</summary>
    private static readonly HashSet<string> ScanExt = new(StringComparer.OrdinalIgnoreCase)
    { ".tif", ".tiff" };

    /// <summary>
    /// True when <paramref name="path"/> is scanner output rather than a camera RAW — i.e. a file
    /// that may hold a whole strip and so earns the split pre-pass.
    ///
    /// Extension settles it for TIFF, but <c>.fff</c> is written by BOTH a Flextight scanner and
    /// an Imacon digital back, and only one of those can hold several frames. That is the same
    /// split <see cref="RawDecode.IsRawExtension"/> already resolves by reading the file's
    /// photometric tag, so the answer is taken from there rather than decided a second time:
    /// whatever is NOT routed to LibRaw is, by definition, the scanner raster.
    /// </summary>
    public static bool IsScan(string path)
    {
        if (ScanExt.Contains(System.IO.Path.GetExtension(path)) || RasterInput.IsPhoto(path)) return true;
        // A RAW extension that content-sniffing rejected as RAW is a scanner export (today only
        // .fff and Epson VueScan .dng reach this). Anything the decoder still claims is one frame per file.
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
        AutoInvertChk.IsChecked = Settings.Current.AutoInvertOnImport;
        SplitChk.IsChecked = Settings.Current.SplitStripsOnImport;
        UpdateFilmTypeUi();
        Files.CollectionChanged += (_, _) => UpdateFilesUi();
        FileList.SelectionChanged += (_, _) => UpdateFileActions();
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

    private void UpdateFilesUi()
    {
        CountLbl.Text = Files.Count == 1 ? Loc.T("1 张") : Loc.F($"{Files.Count} 张");
        EmptyDropHint.IsVisible = Files.Count == 0;
        UpdateFileActions();
        UpdateReadyUi();
    }

    private void UpdateFileActions()
    {
        ClearBtn.IsEnabled = Files.Count > 0;
        RemoveBtn.IsEnabled = Files.Count > 0 && FileList.SelectedIndex >= 0;
    }

    private void OnFilmTypeChanged(object? sender, SelectionChangedEventArgs e) => UpdateFilmTypeUi();

    private void UpdateFilmTypeUi()
    {
        if (AutoInvertChk is null || PositiveImportHint is null) return;
        bool positive = FilmTypeChoice.SelectedIndex is 1 or 3;
        AutoInvertChk.IsVisible = !positive;
        PositiveImportHint.IsVisible = positive;
    }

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

    private void OnRemoveSelected(object? sender, RoutedEventArgs e)
    {
        foreach (var s in FileList.SelectedItems?.Cast<string>().ToList() ?? new()) Files.Remove(s);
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
        // Scans and camera RAW take different routes through the pipeline — a scan may hold a
        // whole strip and gets the split pre-pass, a RAW is one frame and does not — and a roll
        // mixing them would be half-processed either way. Rejecting the mix here is clearer than
        // silently treating one kind as the other.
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
            IsPositiveFilm = FilmTypeChoice.SelectedIndex is 1 or 3,
            Monochrome = FilmTypeChoice.SelectedIndex is 2 or 3,
            Lensfun = lensDetection.Calibration,
            LensfunEnabled = lensDetection.Calibration is not null,
            AutoInvert = FilmTypeChoice.SelectedIndex is not (1 or 3) && AutoInvertChk.IsChecked == true,
            SplitStrips = SplitChk.IsChecked == true,
            // Left at Unspecified on purpose: that is now "detect", not "unanswered".
        };
        // The dialog's choices become the new defaults, so the next import opens on them.
        if (!AddToCurrent && (Settings.Current.AutoInvertOnImport != cfg.AutoInvert
            || Settings.Current.SplitStripsOnImport != cfg.SplitStrips))
        {
            if (!cfg.IsPositiveFilm) Settings.Current.AutoInvertOnImport = cfg.AutoInvert;
            Settings.Current.SplitStripsOnImport = cfg.SplitStrips;
            Settings.Save();
        }
        cfg.Paths.AddRange(Files);
        Result = cfg;
        Close(true);
    }
}
