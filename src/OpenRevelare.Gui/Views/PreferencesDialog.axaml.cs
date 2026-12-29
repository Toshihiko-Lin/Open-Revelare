using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.DeepWb.Onnx;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

/// <summary>偏好设置 — port of Python's 设置 / 偏好设置. Persists via <see cref="Settings"/>.
///
/// Only preferences with a working C# backend are exposed (RAW backend / FBDD / decode
/// concurrency / disk cache / theme / language). A setting that persists but drives nothing
/// is worse than a missing one — the user changes it, sees no effect, and stops trusting the
/// dialog — so 快速预览解码 was removed here when its last live call site disappeared (the roll
/// warm-up now shares one full-quality decode with the thumbnail pass).
///
/// The whole dialog is built in <see cref="Build"/> rather than in the constructor, and built
/// again whenever the language combo changes. Unlike the XAML windows, whose text is BOUND to
/// the translation table and re-labels itself, this one composes its strings in code — so the
/// only way to preview a language switch is to compose them again. <see cref="State"/> carries
/// the user's in-progress, not-yet-saved choices across the rebuild.</summary>
public sealed class PreferencesDialog : Window
{
    internal const int PerformanceCategory = 2;
    internal const int StorageCategory = 3;
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly int _initialGpu;
    private readonly Func<string, Task> _clearDustTrainingAsync;
    private readonly DispatcherTimer _storageTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private Action? _refreshStorage;
    private bool _measuringStorage;
    private bool _storageRefreshQueued;
    private StorageReading? _storageReading;
    private bool _accepted;
    private ComboBox _backend = new();
    private ComboBox _fbdd = new();
    private ComboBox _theme = new();
    private ComboBox _language = new();
    private ComboBox _memoryProfile = new();
    private TextBlock _memoryNote = new();
    private TextBlock _memoryDetailsNote = new();
    private ComboBox _concurrency = new();
    private ComboBox _exportConcurrency = new();
    private ComboBox _gpu = new();
    private ListBox _category = new();
    private Action? _updateCategoryLayout;
    private TextBlock _dngNote = new();
    private TextBlock _concurrencyNote = new();
    private CheckBox _autoInvert = new();
    private CheckBox _cameraColor = new();
    private CheckBox _cacheOn = new();
    private CheckBox _cachePersist = new();
    private TextBox _cacheDir = new();
    private ComboBox _cacheBudget = new();
    private TextBlock _cacheNote = new();
    private TextBlock _cacheMoveNote = new();
    private TextBox _sheetDir = new();
    private ComboBox _sheetBudget = new();
    private TextBlock _sheetNote = new();
    private TextBlock _sheetMoveNote = new();
    private CheckBox _dustTrainingOn = new();
    private TextBox _dustTrainingDir = new();
    private ComboBox _dustTrainingBudget = new();
    private TextBlock _dustTrainingNote = new();
    private TextBlock _dustTrainingMoveNote = new();
    private TextBlock _dustTrainingFeedback = new();

    /// <summary>Index 0 is 自动; index N is a manual limit of N.</summary>
    private const int MaxConcurrency = DecodeScheduler.HardCap;

    /// <summary>Everything the user can have changed but not yet saved.</summary>
    private sealed record State(int Backend, int Fbdd, int Theme, int Language, int Concurrency,
                                bool CacheOn, bool CachePersist, string CacheDir, int CacheBudget,
                                string SheetDir, int SheetBudget, bool DustTrainingOn, string DustTrainingDir,
                                int DustTrainingBudget, bool AutoInvert, int Gpu, bool CameraColor,
                                int Category, bool SequentialExport, MemoryProfile MemoryProfile);

    private readonly record struct StorageSelection(string? Cache, bool Persistent, string? Sheets, string? Dust);
    private sealed record ModelStorageReading(StoragePathEntry PureNeg, bool PureNegInstalled, bool PureNegInUse,
        string? BundledAddon, StoragePathEntry DeepWb, bool DeepWbUserInstalled, bool DeepWbBundledOnly, bool DeepWbInstalling);
    private sealed record StorageReading(StorageSelection Selection, DriveStorageBar[] Bars,
        long DngBytes, long SheetBytes, long DustBytes, StoragePathEntry Temp, ModelStorageReading Models);

    public PreferencesDialog(Func<Task>? clearDustTrainingAsync = null, int initialCategory = 0)
        : this(initialCategory, directory => clearDustTrainingAsync is not null && DustTrainingStore.SameDirectory(directory, DustTrainingStore.CurrentDir)
            ? clearDustTrainingAsync() : Task.Run(() => new DustTrainingStore(directory).Clear()))
    {
    }

    internal PreferencesDialog(int initialCategory, Func<string, Task> clearDustTrainingAsync)
    {
        _clearDustTrainingAsync = clearDustTrainingAsync;
        Classes.Add("dialog");
        this.Bind(BackgroundProperty, new DynamicResourceExtension("PanelBrush"));
        Width = 720; MinWidth = 560; MinHeight = 440;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeChanged += (_, _) => _updateCategoryLayout?.Invoke();
        // Title-bar close, Escape and Cancel all discard the same preview (D08).
        _storageTimer.Tick += (_, _) => _refreshStorage?.Invoke();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) UpdateMemoryTimer();
        };
        Closed += (_, _) =>
        {
            StopMemoryTimer();
            _storageTimer.Stop();
            _refreshStorage = null;
            if (!_accepted) { App.ApplyTheme(); Loc.Apply(); }
        };

        Settings.Model s = Settings.Current;
        _initialGpu = s.GpuMode == GpuAccelerationMode.Off ? 1 : 0;
        int cb = Array.IndexOf(CacheBudgets, s.CacheBudgetGb);
        int sb = Array.IndexOf(SheetBudgets, s.SheetCacheBudgetGb);
        int db = Array.IndexOf(DustTrainingBudgets, s.DustTrainingBudgetGb);
        Build(new State(
            Backend: (int)s.DecodeBackend,
            Fbdd: (int)s.FbddMode,
            Theme: s.Theme == "light" ? 1 : 0,
            Language: s.Language switch { "zh" => 1, "en" => 2, _ => 0 },
            Concurrency: Math.Clamp(s.DecodeConcurrency, 0, MaxConcurrency),
            CacheOn: s.CacheEnabled,
            CachePersist: s.CachePersistent,
            CacheDir: s.CacheDirectory,
            CacheBudget: cb >= 0 ? cb : Array.IndexOf(CacheBudgets, 5),
            SheetDir: s.SheetCacheDirectory,
            SheetBudget: sb >= 0 ? sb : Array.IndexOf(SheetBudgets, 1),
            DustTrainingOn: s.DustTrainingRetentionEnabled,
            DustTrainingDir: s.DustTrainingDirectory,
            DustTrainingBudget: db >= 0 ? db : Array.IndexOf(DustTrainingBudgets, 2),
            AutoInvert: s.AutoInvertOnImport,
            Gpu: _initialGpu,
            MemoryProfile: s.MemoryProfile,
            CameraColor: s.CharacterizeRawNegativeView,
            Category: initialCategory,
            SequentialExport: s.SequentialPhotoExport));
    }

    private State Snapshot() => new(
        Backend: Math.Max(0, _backend.SelectedIndex),
        Fbdd: Math.Max(0, _fbdd.SelectedIndex),
        Theme: Math.Max(0, _theme.SelectedIndex),
        Language: Math.Max(0, _language.SelectedIndex),
        Concurrency: Math.Max(0, _concurrency.SelectedIndex),
        CacheOn: _cacheOn.IsChecked ?? true,
        CachePersist: _cachePersist.IsChecked ?? false,
        CacheDir: _cacheDir.Text ?? "",
        CacheBudget: Math.Max(0, _cacheBudget.SelectedIndex),
        SheetDir: _sheetDir.Text ?? "",
        SheetBudget: Math.Max(0, _sheetBudget.SelectedIndex),
        DustTrainingOn: _dustTrainingOn.IsChecked == true,
        DustTrainingDir: _dustTrainingDir.Text ?? "",
        DustTrainingBudget: Math.Max(0, _dustTrainingBudget.SelectedIndex),
        AutoInvert: _autoInvert.IsChecked ?? true,
        Gpu: Math.Max(0, _gpu.SelectedIndex),
        MemoryProfile: SelectedMemoryProfile,
        CameraColor: _cameraColor.IsChecked ?? false,
        Category: Math.Max(0, _category.SelectedIndex),
        SequentialExport: _exportConcurrency.SelectedIndex == 1);

    private void Build(State v)
    {
        StopMemoryTimer();
        _refreshStorage = null;
        Title = Loc.T("偏好设置");
        _cameraColor = new CheckBox { Content = Loc.T("使用相机色彩显示 RAW 底片（仅影响查看）"), IsChecked = v.CameraColor };
        ToolTip.SetTip(_cameraColor, Loc.T("采用相机矩阵与拍摄白平衡显示底片；不改变片基采样、反相或导出。缺少有效矩阵时保留原显示。"));

        _backend = Combo(new[] { Loc.T("自动（LibRaw；打不开的文件才用 DNG Converter）"), "LibRaw", "Adobe DNG Converter" }, v.Backend);
        _fbdd = Combo(new[] { Loc.T("关闭", "FBDD"), Loc.T("轻度"), Loc.T("完全") }, v.Fbdd);
        _theme = Combo(new[] { Loc.T("深色"), Loc.T("浅色") }, v.Theme);
        _gpu = Combo(new[] { Loc.T("自动（CPU / GPU）"), Loc.T("关闭", "GPU") }, v.Gpu);
        _gpu.IsEnabled = !Settings.GpuControlledByEnvironment;
        _memoryProfile = Combo(new[] { Loc.T("自动（推荐）"), Loc.T("低内存"), Loc.T("高性能") }, (int)v.MemoryProfile);
        // Each language names ITSELF, untranslated — someone who lands in the wrong one has to be
        // able to find the way back out, and "Chinese" is no help if you only read 中文.
        _language = Combo(new[] { Loc.T("跟随系统"), "中文", "English" }, v.Language);

        var concurrencyItems = new string[MaxConcurrency + 1];
        concurrencyItems[0] = Loc.T("自动（按可用内存）");
        for (int i = 1; i <= MaxConcurrency; i++) concurrencyItems[i] = Loc.F($"{i} 张同时解码");
        _concurrency = Combo(concurrencyItems, v.Concurrency);
        _exportConcurrency = Combo(new[] { Loc.T("自动（按可用内存）"), Loc.T("串行（低内存）") },
            v.SequentialExport ? 1 : 0);

        _cacheBudget = Combo(CacheBudgets.Select(g => Loc.F($"{g} GB（约 {g * 1024 / 349} 帧 60MP）")).ToArray(), v.CacheBudget);
        _sheetBudget = Combo(SheetBudgets.Select(g => Loc.F($"{g} GB（约 {g * 1024 * 1024 / 300} 卷）")).ToArray(), v.SheetBudget);

        _dngNote = Note();
        _concurrencyNote = Note();
        _cacheNote = Note();
        _cacheMoveNote = Note();
        _sheetNote = Note();
        _sheetMoveNote = Note();

        _autoInvert = new CheckBox { Content = Loc.T("导入后自动整卷分析去色罩"), IsChecked = v.AutoInvert };
        _cacheOn = new CheckBox { Content = Loc.T("启用 DNG 转换磁盘缓存"), IsChecked = v.CacheOn };
        _cachePersist = new CheckBox { Content = Loc.T("跨会话保留（退出不删除，下次启动直接命中）"), IsChecked = v.CachePersist };
        _cacheDir = new TextBox { Watermark = Loc.T("留空 = 和源文件同目录"), Text = v.CacheDir };
        _sheetDir = new TextBox { Watermark = Loc.T(@"留空 = %LOCALAPPDATA%\OpenRevelare\sheets"), Text = v.SheetDir };

        _dngNote.Text = RawDecode.IsDngConverterAvailable()
            ? Loc.T("已检测到 Adobe DNG Converter。")
            : Loc.T("未检测到 Adobe DNG Converter（选 DNG 后端将回退到 LibRaw）。");

        _concurrency.SelectionChanged += (_, _) => RefreshMemory();
        _memoryProfile.SelectionChanged += (_, _) => RefreshMemory();
        _cacheOn.IsCheckedChanged += (_, _) => UpdateCacheNote();
        _cachePersist.IsCheckedChanged += (_, _) => { UpdateCacheNote(); _refreshStorage?.Invoke(); };
        _cacheBudget.SelectionChanged += (_, _) => UpdateCacheNote();
        _cacheDir.TextChanged += (_, _) => { UpdateCacheNote(); _refreshStorage?.Invoke(); };
        _sheetBudget.SelectionChanged += (_, _) => UpdateSheetNote();
        _sheetDir.TextChanged += (_, _) => { UpdateSheetNote(); _refreshStorage?.Invoke(); };
        UpdateCacheNote();
        UpdateSheetNote();

        var browse = new Button { Content = Loc.T("浏览…"), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = Loc.T("选择缓存目录"), AllowMultiple = false });
            if (dirs.FirstOrDefault()?.TryGetLocalPath() is { } d) _cacheDir.Text = d;
        };
        var clear = new Button { Content = Loc.T("恢复默认"), Margin = new Thickness(6, 0, 0, 0) };
        clear.Click += (_, _) => _cacheDir.Text = "";
        var dirRow = DirectoryRow(_cacheDir, browse, clear);

        _autoInvert.SetValue(ToolTip.TipProperty, Loc.T("设置下次导入的默认选项；每次仍可在导入窗口修改。"));

        var sheetBrowse = new Button { Content = Loc.T("浏览…"), Margin = new Thickness(6, 0, 0, 0) };
        sheetBrowse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = Loc.T("选择印样存放目录"), AllowMultiple = false });
            if (dirs.FirstOrDefault()?.TryGetLocalPath() is { } d) _sheetDir.Text = d;
        };
        var sheetClear = new Button { Content = Loc.T("恢复默认"), Margin = new Thickness(6, 0, 0, 0) };
        sheetClear.Click += (_, _) => _sheetDir.Text = "";
        var sheetRow = DirectoryRow(_sheetDir, sheetBrowse, sheetClear);

        var cacheDetails = Details(Loc.T("缓存位置与占用"), _cacheNote);
        cacheDetails.Expanded += (_, _) => _refreshStorage?.Invoke();
        var sheetDetails = Details(Loc.T("印样缓存详情"), _sheetNote);
        sheetDetails.Expanded += (_, _) => _refreshStorage?.Invoke();
        var cacheActions = CacheClearControls(() =>
        {
            string? directory = _cacheDir.Text;
            bool persistent = _cachePersist.IsChecked == true;
            return () => DngCache.Clear(directory, persistent);
        }, () => _refreshStorage?.Invoke());
        var sheetActions = CacheClearControls(() =>
        {
            string? directory = _sheetDir.Text;
            return () => SheetStore.Clear(directory);
        }, () => _refreshStorage?.Invoke());
        var dustTraining = BuildDustTrainingCard(v);
        var models = BuildModelStorageCard(out var refreshModels);
        var tempNote = Note();
        var overview = new StackPanel { Spacing = 10, Children = { Description(Loc.T("正在统计磁盘空间…")) } };
        DriveStorageBar[]? shownBars = null;
        void ApplyStorageReading(StorageReading reading)
        {
            _storageReading = reading;
            if (shownBars is null || !SameDriveBars(shownBars, reading.Bars))
            {
                RenderStorageOverview(overview, reading.Bars);
                shownBars = reading.Bars;
            }
            tempNote.Text = StorageReadout(reading.Temp.Path, reading.Temp.Bytes);
            refreshModels(reading.Models);
            UpdateCacheNote();
            UpdateSheetNote();
            UpdateDustTrainingNote();
        }

        async void RefreshStorage()
        {
            if (_category.SelectedIndex != StorageCategory) return;
            if (_measuringStorage)
            {
                _storageRefreshQueued = true;
                return;
            }

            _measuringStorage = true;
            _storageRefreshQueued = false;
            try
            {
                StorageSelection selection = CaptureStorageSelection();
                StorageReading reading = await Task.Run(() => MeasureStorage(selection));
                // A language rebuild or a path edit can outlive the scan that preceded it.
                if (_refreshStorage == RefreshStorage && selection == CaptureStorageSelection())
                    ApplyStorageReading(reading);
            }
            finally
            {
                _measuringStorage = false;
                if (_storageRefreshQueued) _refreshStorage?.Invoke();
            }
        }
        _refreshStorage = RefreshStorage;
        if (_storageReading is { } previous && previous.Selection == CaptureStorageSelection())
            ApplyStorageReading(previous);

        // Preferences are grouped by the question the user is trying to answer, rather than by
        // implementation type. This keeps the common appearance/import choices away from RAW
        // internals and puts every directory/budget in one predictable place.
        Control general = CategoryPage(
            Loc.T("通用"),
            PreferenceCard(Loc.T("外观与语言"),
                Row(Loc.T("界面主题"), _theme),
                // Deliberately bilingual and NOT translated: this is the row you have to find
                // when the UI is in a language you cannot read.
                Row("界面语言 / Language", _language)),
            PreferenceCard(Loc.T("导入默认值"), _autoInvert));

        Control imaging = CategoryPage(
            Loc.T("图像处理"),
            PreferenceCard(Loc.T("RAW 解码"),
                Row(Loc.T("RAW 解码后端"), _backend),
                _dngNote,
                Row(Loc.T("FBDD 色度降噪（去马赛克前）"), _fbdd),
                _cameraColor));

        var environmentNote = Description(Loc.T("由环境设置控制"));
        environmentNote.IsVisible = !_gpu.IsEnabled;
        Control performance = CategoryPage(
            Loc.T("性能"),
            BuildMemoryCard(),
            PreferenceCard(Loc.T("硬件与解码"),
                Row(Loc.T("GPU 加速"), _gpu),
                environmentNote,
                Description(Loc.T("加速预览渲染、大图缩放与输出锐化；设备不可用、内存不足或没有提速时自动使用 CPU。Windows 和 macOS 均支持。")),
                Row(Loc.T("图像解码并发上限"), _concurrency),
                Details(Loc.T("解码资源详情"), _concurrencyNote)),
            PreferenceCard(Loc.T("照片导出"),
                Row(Loc.T("导出处理方式"), _exportConcurrency),
                Description(Loc.T("照片逐张导出。串行模式限制像素处理和 TIFF 压缩的并发。"))));

        Control storage = CategoryPage(
            Loc.T("存储与组件"),
            PreferenceCard(Loc.T("磁盘空间概览"), overview),
            PreferenceCard(Loc.T("DNG 转换缓存"),
                _cacheOn,
                _cachePersist,
                dirRow,
                _cacheMoveNote,
                Row(Loc.T("缓存上限"), _cacheBudget),
                cacheDetails, cacheActions),
            PreferenceCard(Loc.T("图库缩略图（印样）"),
                sheetRow,
                _sheetMoveNote,
                Row(Loc.T("存放上限"), _sheetBudget),
                sheetDetails, sheetActions),
            BuildCaptureStorageCard(), BuildLutStorageCard(), dustTraining, models,
            PreferenceCard(Loc.T("临时工作区"), tempNote,
                Description(Loc.T("审阅草稿和转换临时文件会在使用结束、关闭应用或下次启动时自动清理。"))));

        Control[] pages = { general, imaging, performance, storage };
        var pageHost = new Grid();
        foreach (Control page in pages) pageHost.Children.Add(page);

        string[] categories = [Loc.T("通用"), Loc.T("图像处理"), Loc.T("性能"), Loc.T("存储与组件")];
        int initialCategory = Math.Clamp(v.Category, 0, pages.Length - 1);
        _category = new ListBox
        {
            Name = "CategorySidebar", Width = 164, ItemsSource = categories,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((label, _) =>
                new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }),
            SelectedIndex = initialCategory,
            Classes = { "preferencesNav" },
        };
        var compactPicker = new ComboBox
        {
            Name = "CompactCategoryPicker", ItemsSource = categories, SelectedIndex = initialCategory,
            Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Avalonia.Automation.AutomationProperties.SetName(compactPicker, Loc.T("首选项分类"));
        void ShowCategory()
        {
            int selected = Math.Clamp(_category.SelectedIndex, 0, pages.Length - 1);
            for (int i = 0; i < pages.Length; i++) pages[i].IsVisible = i == selected;
            UpdateMemoryTimer();
            if (selected == StorageCategory)
            {
                _refreshStorage?.Invoke();
                _storageTimer.Start();
            }
            else _storageTimer.Stop();
        }
        _category.SelectionChanged += (_, _) =>
        {
            if (_category.SelectedIndex >= 0) compactPicker.SelectedIndex = _category.SelectedIndex;
            ShowCategory();
        };
        compactPicker.SelectionChanged += (_, _) =>
        {
            if (compactPicker.SelectedIndex >= 0) _category.SelectedIndex = compactPicker.SelectedIndex;
        };
        ShowCategory();

        var save = new Button { Content = Loc.T("保存"), IsDefault = true, Classes = { "primary" } };
        var cancel = new Button { Content = Loc.T("取消"), IsCancel = true };
        save.Click += (_, _) =>
        {
            if (!TryDustTrainingDirectory(out _)) { _category.SelectedIndex = StorageCategory; return; }
            Persist();
            _accepted = true;
            Close();
        };
        // Cancel puts the previewed theme AND language back to what is on disk — otherwise
        // "取消" would leave the app in the state the user just backed out of.
        cancel.Click += (_, _) => Close();
        // Live theme preview as the user picks.
        _theme.SelectionChanged += (_, _) => App.ApplyTheme(_theme.SelectedIndex == 1 ? "light" : "dark");
        // …and the same for language. Everything already on screen re-labels itself; this dialog
        // has to be composed again, carrying the unsaved choices over.
        _language.SelectionChanged += (_, _) =>
        {
            Loc.Apply(_language.SelectedIndex switch { 1 => "zh", 2 => "en", _ => "auto" });
            Build(Snapshot());
        };

        var contentGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        contentGrid.Children.Add(_category);
        var divider = new Border { Width = 1 };
        divider.Bind(Border.BackgroundProperty, new DynamicResourceExtension("BorderSoftBrush"));
        Grid.SetColumn(divider, 1);
        contentGrid.Children.Add(divider);
        var pageScroll = new ScrollViewer
        {
            Content = pageHost,
            Margin = new Thickness(20, 0, 0, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        Grid.SetColumn(pageScroll, 2);
        contentGrid.Children.Add(pageScroll);

        var navigation = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        navigation.Children.Add(compactPicker);
        Grid.SetRow(contentGrid, 1);
        navigation.Children.Add(contentGrid);
        _updateCategoryLayout = () =>
        {
            double width = Bounds.Width > 0 ? Bounds.Width : Width;
            bool compact = width < 640;
            _category.IsVisible = divider.IsVisible = !compact;
            compactPicker.IsVisible = compact;
            pageScroll.Margin = compact ? default : new Thickness(20, 0, 0, 0);
        };
        _updateCategoryLayout();
        _category.SelectionChanged += (_, _) => pageScroll.Offset = default;
        Content = DialogLayout.Compose(navigation, DialogLayout.Actions(cancel, save), null, null, scrollBody: false);
    }

    private static StackPanel Immediate(Button action)
    {
        action.Classes.Add("destructive");
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                DialogLayout.Divider(),
                Description(Loc.T("更改立即生效")),
                action,
            },
        };
    }

    private static ComboBox Combo(string[] items, int index) =>
        new() { ItemsSource = items, SelectedIndex = Math.Clamp(index, 0, items.Length - 1) };

    private static TextBlock Note() => new() { Classes = { "dialogNote" } };

    private static TextBlock Description(string text) => new()
    {
        Text = text,
        Classes = { "dialogNote" },
    };

    private static StackPanel CategoryPage(string title, params Control[] sections)
    {
        var page = new StackPanel { Spacing = 10 };
        page.Children.Add(new TextBlock { Text = title, Classes = { "preferenceCategoryTitle" } });
        foreach (Control section in sections) page.Children.Add(section);
        return page;
    }

    private static Border PreferenceCard(string title, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "sectionHead" } });
        foreach (Control item in content) panel.Children.Add(item);
        var section = new Border { Child = panel, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 12) };
        section.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("BorderSoftBrush"));
        return section;
    }

    private StorageSelection CaptureStorageSelection() =>
        new(_cacheDir.Text, _cachePersist.IsChecked == true, _sheetDir.Text, _dustTrainingDir.Text);

    private static StorageReading MeasureStorage(StorageSelection selection)
    {
        var dng = DngCache.CurrentBreakdown(selection.Cache, selection.Persistent);
        var entries = dng.Select(entry => new StoragePathEntry(StorageSegmentKind.DngCache, entry.Path, entry.Bytes)).ToList();

        long sheetBytes = 0, dustBytes = 0;
        try
        {
            string path = SheetStore.ResolveDir(selection.Sheets);
            sheetBytes = SheetStore.TotalBytes(selection.Sheets);
            entries.Add(new(StorageSegmentKind.SheetCache, path, sheetBytes));
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }
        try
        {
            string path = Path.GetFullPath(DustTrainingStore.ResolveDir(selection.Dust));
            dustBytes = DustTrainingStore.TotalBytes(path);
            entries.Add(new(StorageSegmentKind.DustTraining, path, dustBytes));
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex)) { }

        var pureNeg = new StoragePathEntry(StorageSegmentKind.AiModels,
            PureNegComponent.InstalledDirectory, PureNegComponent.InstalledBytes());
        var deepWb = new StoragePathEntry(StorageSegmentKind.AiModels, DeepWbModel.DefaultPath, DeepWbModel.InstalledBytes());
        var models = new ModelStorageReading(pureNeg, PureNegComponent.IsInstalled, PureNegComponent.IsInUse,
            PureNegComponent.BundledNativePath, deepWb, DeepWbModel.IsUserInstalled, DeepWbModel.IsBundledOnly, DeepWbModel.IsInstalling);
        var tempStorage = AppTempStorage.Default;
        var temp = new StoragePathEntry(StorageSegmentKind.TempWorkspace, tempStorage.Root, tempStorage.TotalBytes());
        entries.AddRange([pureNeg, deepWb, temp]);

        return new(selection, StorageBreakdown.BuildDriveBars(entries), dng.Sum(entry => entry.Bytes),
            sheetBytes, dustBytes, temp, models);
    }

    private static bool SameDriveBars(DriveStorageBar[] first, DriveStorageBar[] second) =>
        first.Length == second.Length && first.Zip(second).All(pair =>
            (pair.First with { Segments = pair.Second.Segments }) == pair.Second &&
            pair.First.Segments.SequenceEqual(pair.Second.Segments));

    private static void RenderStorageOverview(StackPanel overview, DriveStorageBar[] bars)
    {
        overview.Children.Clear();
        foreach (var bar in bars) overview.Children.Add(BuildDriveBar(bar));

        var totals = bars.SelectMany(bar => bar.Segments).ToLookup(segment => segment.Kind);
        var legend = new WrapPanel { Orientation = Orientation.Horizontal };
        bool hasCapacity = bars.Any(bar => bar.TotalBytes.HasValue);
        foreach (var kind in Enum.GetValues<StorageSegmentKind>())
        {
            long bytes = totals[kind].Sum(segment => segment.Bytes);
            bool isDiskBucket = kind is StorageSegmentKind.OtherUsed or StorageSegmentKind.FreeSpace;
            string label = StorageSegmentLabel(kind);
            var text = new TextBlock
            {
                Text = !isDiskBucket || hasCapacity ? Loc.F($"{label} {StorageBreakdown.FormatBytes(bytes)}") : label,
                FontSize = 11,
            };
            text.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(
                !isDiskBucket && bytes == 0 ? "TextDimBrush" : "TextBrush"));

            var swatch = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2.5),
                VerticalAlignment = VerticalAlignment.Center, Background = StorageSegmentBrush(kind) };
            if (kind == StorageSegmentKind.FreeSpace)
            {
                swatch.BorderThickness = new Thickness(1);
                swatch.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GrooveBrush"));
                swatch.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("BorderSoftBrush"));
            }
            legend.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                Margin = new Thickness(0, 0, 12, 4), Children = { swatch, text } });
        }
        overview.Children.Add(legend);
    }

    private static Control BuildDriveBar(DriveStorageBar bar)
    {
        var title = new TextBlock
        {
            Text = Loc.F($"{bar.DisplayName} · 本应用占用 {StorageBreakdown.FormatBytes(bar.AppBytes)}"),
            FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0),
        };
        title.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextBrush"));
        ToolTip.SetTip(title, title.Text);
        var capacity = new TextBlock
        {
            Text = bar.TotalBytes is long total && bar.AvailableFreeBytes is long free
                ? Loc.F($"可用 {StorageBreakdown.FormatBytes(free)} / 共 {StorageBreakdown.FormatBytes(total)}")
                : Loc.T("无法读取磁盘容量"),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
        };
        capacity.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextDimBrush"));
        var header = new WrapPanel { Children = { title, capacity } };

        var grid = new Grid();
        var visible = bar.Segments.Where(segment => segment.DisplayFraction > 0).ToArray();
        var tooltips = new List<string>(visible.Length);
        for (int i = 0; i < visible.Length; i++)
        {
            var segment = visible[i];
            bool isFree = segment.Kind == StorageSegmentKind.FreeSpace;
            bool hasGap = !isFree && i + 1 < visible.Length && visible[i + 1].Kind != StorageSegmentKind.FreeSpace;
            double leftRadius = i == 0 ? 3 : 0;
            double rightRadius = i == visible.Length - 1 ? 3 : 0;
            var fill = new Border
            {
                Background = StorageSegmentBrush(segment.Kind),
                CornerRadius = new CornerRadius(leftRadius, rightRadius, rightRadius, leftRadius),
                Margin = new Thickness(0, 0, hasGap ? 1 : 0, 0),
            };
            string tooltip = Loc.F($"{StorageSegmentLabel(segment.Kind)}：{StorageBreakdown.FormatBytes(segment.Bytes)}（{FormatPercent(segment.ExactFraction)}）");
            ToolTip.SetTip(fill, tooltip);
            tooltips.Add(tooltip);
            grid.ColumnDefinitions.Add(new ColumnDefinition(segment.DisplayFraction, GridUnitType.Star));
            Grid.SetColumn(fill, i);
            grid.Children.Add(fill);
        }
        AutomationProperties.SetHelpText(title, string.Join(Environment.NewLine, tooltips));
        var track = new Border
        {
            Height = 18, CornerRadius = new CornerRadius(3), ClipToBounds = true, BorderThickness = new Thickness(1),
            Child = grid,
        };
        track.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GrooveBrush"));
        track.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("BorderSoftBrush"));
        return new StackPanel { Spacing = 4, Children = { header, track } };
    }

    private static string FormatPercent(double fraction) =>
        fraction <= 0 ? "0%" : fraction < 0.001 ? "<0.1%" : $"{fraction * 100:F1}%";

    private static string StorageSegmentLabel(StorageSegmentKind kind) => kind switch
    {
        StorageSegmentKind.OtherUsed => Loc.T("其他已用"),
        StorageSegmentKind.DngCache => Loc.T("DNG 转换缓存"),
        StorageSegmentKind.SheetCache => Loc.T("图库印样"),
        StorageSegmentKind.DustTraining => Loc.T("除尘训练样本"),
        StorageSegmentKind.AiModels => Loc.T("AI 组件与模型"),
        StorageSegmentKind.TempWorkspace => Loc.T("临时工作区"),
        StorageSegmentKind.FreeSpace => Loc.T("可用空间"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static IBrush StorageSegmentBrush(StorageSegmentKind kind) => kind switch
    {
        StorageSegmentKind.OtherUsed => new SolidColorBrush(Color.Parse("#5C626E")),
        StorageSegmentKind.DngCache => new SolidColorBrush(Color.Parse("#4E88C7")),
        StorageSegmentKind.SheetCache => new SolidColorBrush(Color.Parse("#5AA87A")),
        StorageSegmentKind.DustTraining => new SolidColorBrush(Color.Parse("#D49A3A")),
        StorageSegmentKind.AiModels => new SolidColorBrush(Color.Parse("#9A72C8")),
        StorageSegmentKind.TempWorkspace => new SolidColorBrush(Color.Parse("#D06B6B")),
        _ => Brushes.Transparent,
    };

    private static Expander Details(string title, Control content) => new()
    {
        Header = title, Content = content, Margin = new Thickness(0, 0, 0, 8),
    };

    private static StackPanel DirectoryRow(Control path, Button browse, Button clear)
    {
        browse.Margin = clear.Margin = default;
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                path,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { browse, clear } },
            },
        };
    }

    private MemoryProfile SelectedMemoryProfile => (MemoryProfile)Math.Max(0, _memoryProfile.SelectedIndex);

    private Border BuildMemoryCard()
    {
        _memoryNote = Note();
        _memoryDetailsNote = Note();
        var release = new Button { Content = Loc.T("立即释放运行时缓存") };
        var feedback = Note();
        feedback.IsVisible = false;
        release.Click += (_, _) =>
        {
            var result = RuntimeMemoryCoordinator.Shared.ReleaseRuntimeCaches();
            RefreshMemory();
            feedback.Text = Loc.F($"已移除缓存引用 {StorageBreakdown.FormatBytes(result.ReleasedEstimateBytes)}，另有 {result.ActiveInUseCount} 项正在使用");
            feedback.IsVisible = true;
        };
        return PreferenceCard(Loc.T("内存管理"),
            Row(Loc.T("内存模式"), _memoryProfile),
            Description(Loc.T("调整缓存、后台预热和解码并发。不会改变导出画质。")),
            _memoryNote,
            Details(Loc.T("运行时缓存明细"), _memoryDetailsNote),
            Immediate(release),
            Description(Loc.T("保留当前画面、编辑和撤销记录。不会删除磁盘缓存。")),
            feedback);
    }

    private void UpdateMemoryTimer()
    {
        if (!IsVisible || WindowState == WindowState.Minimized || _category.SelectedIndex != PerformanceCategory)
        {
            StopMemoryTimer();
            return;
        }
        if (_memoryTimer.IsEnabled) return;
        _memoryTimer.Tick += OnMemoryTick;
        _memoryTimer.Start();
        RefreshMemory();
    }

    private void StopMemoryTimer()
    {
        _memoryTimer.Stop();
        _memoryTimer.Tick -= OnMemoryTick;
    }

    private void OnMemoryTick(object? sender, EventArgs e) => RefreshMemory();

    private void RefreshMemory()
    {
        if (!_memoryTimer.IsEnabled) return;
        static string Bytes(long value) => StorageBreakdown.FormatBytes(value);

        // Only the saved policy is active. The decode details below preview the draft instead.
        var snapshot = RuntimeMemoryCoordinator.Shared.CaptureSnapshot();
        string profileLabel = snapshot.Profile switch
        {
            MemoryProfile.LowMemory => Loc.T("低内存"),
            MemoryProfile.HighPerformance => Loc.T("高性能"),
            _ => Loc.T("自动"),
        };
        int effectiveCap = DecodeScheduler.EffectiveConcurrencyCap(snapshot.Limits, Settings.Current.DecodeConcurrency);
        string available = snapshot.AvailableBytes is long free ? Bytes(free) : Loc.T("暂不可用");
        _memoryNote.Text = string.Join(Environment.NewLine,
            Loc.F($"当前生效模式为 {profileLabel}，最多同时解码 {effectiveCap} 张"),
            Loc.F($"系统可用 {available}，进程工作集 {Bytes(snapshot.WorkingSetBytes)}"),
            Loc.F($"托管堆估计 {Bytes(snapshot.EstimatedManagedBytes)}，其中上次 GC 后的固定对象堆为 {Bytes(snapshot.LastGcPinnedBytes)}"));

        string gpuStatus = snapshot.Pressure != MemoryPressureLevel.Normal ? Loc.T("内存不足，暂时使用 CPU")
            : !snapshot.Limits.AllowGpuResident ? Loc.T("当前内存模式下，预览使用 CPU")
            : snapshot.GpuState == "active" ? Loc.T("正在使用") : Loc.T("空闲");
        _memoryDetailsNote.Text = string.Join(Environment.NewLine,
            Loc.F($"预览 {Bytes(snapshot.Preview)}，小图 {Bytes(snapshot.Tile)}，成品 {Bytes(snapshot.Prepared)}，胶片 {Bytes(snapshot.Film)}"),
            Loc.F($"母图 {Bytes(snapshot.Parent)}，RAW 源数据 {Bytes(snapshot.RawSource)}，全图与区域 {Bytes(snapshot.FullAndRegion)}"),
            Loc.F($"正在解码 {snapshot.InFlightDecodeCount} 张，预计占用 {Bytes(snapshot.InFlightDecodeBytes)}"),
            Loc.F($"GPU 计算缓存估计 {Bytes(snapshot.GpuEstimatedBytes)}") + " · " + gpuStatus);
        UpdateConcurrencyNote(snapshot);
    }

    private void UpdateConcurrencyNote(RuntimeMemorySnapshot snapshot)
    {
        var limits = RuntimeMemoryPolicy.Resolve(SelectedMemoryProfile, snapshot.TotalBytes);
        var (autoPreview, autoFull) = DecodeScheduler.EstimateConcurrency(limits, snapshot.AvailableBytes, snapshot.TotalBytes);
        int cap = DecodeScheduler.EffectiveConcurrencyCap(limits, _concurrency.SelectedIndex);
        string freeText = snapshot.AvailableBytes is long f
            ? Loc.F($"当前可用内存 {f / 1073741824.0:F1} GB")
            : Loc.T("本平台无法读取可用内存，退回按总内存估算");

        // One interpolated literal apiece, not a concatenation: `$"…" + "…"` collapses to a plain
        // string before Loc.F could see the composite format, and the overload would not bind.
        _concurrencyNote.Text = _concurrency.SelectedIndex <= 0
            ? Loc.F($"{freeText}。按典型 RAW 估计，预览可同时解码 {autoPreview} 张，全尺寸 {autoFull} 张。实际并发随文件尺寸和可用内存调整。")
            : Loc.F($"并发上限为 {cap} 张。{freeText}。实际并发仍随文件尺寸和可用内存调整。");
    }

    private static readonly int[] CacheBudgets = { 2, 5, 10, 20, 50 };

    /// <summary>Show where the disk is going and how much of it — a cache the user cannot see
    /// the size or location of is exactly how a system drive fills up unnoticed.</summary>
    private void UpdateCacheNote()
    {
        UpdateMoveNote(_cacheMoveNote, _cacheDir.Text, Settings.Current.CacheDirectory);
        bool persist = _cachePersist.IsChecked == true;
        bool followsSource = string.IsNullOrWhiteSpace(_cacheDir.Text);
        string where;
        try
        {
            where = followsSource ? Loc.T("跟随源文件") : DngCache.ConfiguredDirectory(_cacheDir.Text!, persist);
        }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex))
        { _cacheNote.Text = Loc.T("请输入有效的缓存目录。"); return; }

        int gb = CacheBudgets[Math.Clamp(_cacheBudget.SelectedIndex, 0, CacheBudgets.Length - 1)];
        long? bytes = _storageReading is { } reading && reading.Selection.Cache == _cacheDir.Text &&
            reading.Selection.Persistent == persist ? reading.DngBytes : null;
        var lines = new List<string>
        {
            StorageReadout(where, bytes),
            Loc.F($"每帧约 349 MB（60MP）；上限 {gb} GB ≈ {gb * 1024 / 349} 帧，超出按最近最少使用淘汰。"),
            persist ? Loc.T("跨会话保留：重开应用可继续使用此缓存。")
                : Loc.T("仅本次会话：退出时清理，异常退出后会在再次使用该缓存目录时清理。"),
        };
        if (followsSource) lines.Add(Loc.T("跟随源文件时，占用统计和清理仅涵盖本次会话使用过的源目录。"));
        if (_cacheOn.IsChecked != true) lines.Add(Loc.T("缓存已关闭，已有文件仍可清理。"));
        _cacheNote.Text = string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Say what this number actually is, because the obvious reading of it is wrong. It looks like
    /// a saturation knob and is not one: it sets which stock's colour rendering the inversion
    /// treats as the reference, so moving it shifts the whole calibration baseline. Anyone who
    /// wants "richer" wants the SceneBase saturation slider, and the note has to send them there
    /// rather than let them discover it by pushing this to 6.0.
    /// </summary>
    private static readonly int[] SheetBudgets = { 1, 2, 5, 10 };
    private static readonly int[] DustTrainingBudgets = { 1, 2, 5, 10, 20 };

    /// <summary>The catalog's own footprint, stated in rolls rather than bytes — one contact
    /// sheet per roll is a number the user can reason about; "MB" is not.</summary>
    private void UpdateSheetNote()
    {
        UpdateMoveNote(_sheetMoveNote, _sheetDir.Text, Settings.Current.SheetCacheDirectory);
        int gb = SheetBudgets[Math.Clamp(_sheetBudget.SelectedIndex, 0, SheetBudgets.Length - 1)];
        string where;
        try { where = SheetStore.ResolveDir(_sheetDir.Text); }
        catch (Exception ex) when (StoragePaths.IsFileSystemError(ex))
        { _sheetNote.Text = Loc.T("请输入有效的缓存目录。"); return; }
        _sheetNote.Text =
            Loc.F($"位置：{where}") + Environment.NewLine +
            Loc.F($"每卷一张印样（2048 长边 JPEG），约 300 KB；上限 {gb} GB ≈ {gb * 1024 * 1024 / 300} 卷，超出按最早写入淘汰，被淘汰的卷下次打开自动重画。");
        if (_storageReading is { } reading && reading.Selection.Sheets == _sheetDir.Text)
            _sheetNote.Text += Environment.NewLine +
                Loc.F($"当前占用 {reading.SheetBytes / 1048576.0:F1} MB。可安全删除——只是封面，不含任何调整。");
    }

    private static string StorageReadout(string location, long? bytes)
    {
        string text = Loc.F($"位置：{location}");
        return bytes is long measured
            ? text + Environment.NewLine + Loc.F($"当前占用 {StorageBreakdown.FormatBytes(measured)}。")
            : text;
    }

    private static void UpdateMoveNote(TextBlock note, string? current, string? saved)
    {
        note.IsVisible = !StoragePaths.PathComparer.Equals(current?.Trim() ?? "", saved?.Trim() ?? "");
        note.Text = note.IsVisible ? Loc.T("旧目录中的文件不会自动迁移或删除。可切回旧目录清理，也可稍后手动删除。") : null;
    }

    private static Control CacheClearControls(Func<Func<int>> captureClear, Action update)
    {
        var clear = new Button { Content = Loc.T("清理缓存") };
        var feedback = Note();
        clear.Click += async (_, _) =>
        {
            clear.IsEnabled = false;
            feedback.Text = null;
            try
            {
                int count = await Task.Run(captureClear());
                feedback.Text = Loc.F($"已清理 {count} 个文件。正在使用的文件会保留。");
            }
            catch (Exception ex) when (StoragePaths.IsFileSystemError(ex))
            { feedback.Text = Loc.F($"无法清理缓存：{ex.Message}"); }
            finally { clear.IsEnabled = true; update(); }
        };
        return new StackPanel { Spacing = 4, Children = { Immediate(clear), feedback } };
    }

    private Border BuildLutStorageCard()
    {
        var note = Note();
        void Refresh()
        {
            int files = PrintLuts.ScanUserFolder(Settings.LutDir).Count;
            int folders = PrintLuts.ScanUserFolders(Settings.LutDir).Count;
            note.Text = Loc.F($"{files} 个 .cube · {folders} 个文件夹");
        }
        Refresh();
        var open = new Button { Content = Loc.T("打开文件夹") };
        open.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Settings.LutDir);
                System.Diagnostics.Process.Start(ShellFolderLauncher.Create(Settings.LutDir));
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        var manage = new Button { Name = "PreferencesManageLutLibraryButton", Content = Loc.T("管理 LUT 库…") };
        manage.Click += async (_, _) =>
        {
            await new LutLibraryDialog(Settings.LutDir, false, canSwitchToCinemaDi: false).ShowDialog(this);
            (Owner?.DataContext as ViewModels.MainViewModel)?.RefreshPrintLuts();
            Refresh();
        };
        return PreferenceCard(Loc.T("用户 LUT 资源库"), Description(Settings.LutDir), note, DialogLayout.Actions(open, manage));
    }

    private Border BuildCaptureStorageCard()
    {
        var inspect = new Button { Content = Loc.T("检查占用") };
        var clean = new Button { Content = Loc.T("清理未引用副本"), IsEnabled = false };
        var note = Description(Loc.T("检查图库中各卷的 OpenRevelare-capture 文件夹。保留工程、原片和正在使用的副本。"));
        async Task Refresh(bool remove)
        {
            clean.IsEnabled = inspect.IsEnabled = false;
            try
            {
                if (remove)
                {
                    bool confirmed = false;
                    await new InfoDialog(Loc.T("清理未引用副本"), Loc.T("仅检查本机图库。请确认其他工程未使用这些副本，删除后无法恢复。"))
                        .WithAction(Loc.T("清理未引用副本"), Loc.T("取消"), () => confirmed = true, isDefault: false).ShowDialog(this);
                    if (!confirmed) { clean.IsEnabled = true; return; }
                }
                var active = (Owner?.DataContext as ViewModels.MainViewModel)?.Frames.Select(f => f.Path).ToArray() ?? [];
                var reading = await Task.Run(() => CaptureStorage.Measure(Catalog.Rolls.Select(r => r.ProjectPath), active, remove));
                note.Text = Loc.F($"共 {reading.Runs} 组 · {StorageBreakdown.FormatBytes(reading.Bytes)} · 可清理 {reading.Orphans} 组 · 已清理 {reading.Removed} 组");
                clean.IsEnabled = reading.Orphans > 0 && reading.Complete;
                if (!reading.Complete) note.Text += Loc.T(" · 部分工程无法读取，已停用清理。");
            }
            catch (Exception ex) { note.Text = ex.Message; }
            finally { inspect.IsEnabled = true; }
        }
        inspect.Click += async (_, _) => await Refresh(false);
        clean.Click += async (_, _) => await Refresh(true);
        return PreferenceCard(Loc.T("采集工作副本管理"), note, DialogLayout.Actions(inspect, clean));
    }

    private Border BuildModelStorageCard(out Action<ModelStorageReading> refresh)
    {
        var pureNeg = Note();
        var deepWb = Note();
        var pureNegFeedback = Note();
        var deepWbFeedback = Note();
        var removePureNeg = new Button { Content = Loc.T("删除组件"), IsEnabled = false };
        var removeDeepWb = new Button { Content = Loc.T("删除模型"), IsEnabled = false };
        bool removingPureNeg = false, removingDeepWb = false;

        void Refresh(ModelStorageReading reading)
        {
            string pureNegStatus = reading.PureNegInUse ? Loc.T("正在使用")
                : reading.PureNegInstalled ? Loc.T("已安装到用户目录") : Loc.T("未安装");
            pureNeg.Text = $"PURE Neg · {pureNegStatus}" + Environment.NewLine +
                StorageReadout(reading.PureNeg.Path, reading.PureNeg.Bytes);
            if (reading.BundledAddon is { } addon)
                pureNeg.Text += Environment.NewLine + Loc.F($"随应用提供的加速库会保留：{addon}");
            removePureNeg.IsEnabled = (reading.PureNegInstalled || reading.PureNeg.Bytes > 0)
                && !reading.PureNegInUse && !removingPureNeg;

            string deepWbStatus = reading.DeepWbUserInstalled ? Loc.T("已安装到用户目录")
                : reading.DeepWbBundledOnly ? Loc.T("随应用提供，无法在此删除") : Loc.T("未安装");
            deepWb.Text = $"Deep-WB · {deepWbStatus}" + Environment.NewLine +
                StorageReadout(reading.DeepWb.Path, reading.DeepWb.Bytes);
            removeDeepWb.IsEnabled = reading.DeepWbUserInstalled && !reading.DeepWbInstalling && !removingDeepWb;
        }

        removePureNeg.Click += async (_, _) =>
        {
            removingPureNeg = true;
            removePureNeg.IsEnabled = false;
            try
            {
                pureNegFeedback.Text = await Task.Run(PureNegComponent.Uninstall)
                    ? Loc.T("已删除 PURE Neg 组件。正在使用的旧版本会保留。")
                    : Loc.T("无法删除组件。请等待检测、修复或安装结束，并关闭其他应用实例后重试。");
            }
            finally { removingPureNeg = false; _refreshStorage?.Invoke(); }
        };
        removeDeepWb.Click += async (_, _) =>
        {
            removingDeepWb = true;
            removeDeepWb.IsEnabled = false;
            try
            {
                deepWbFeedback.Text = await Task.Run(DeepWbModel.Uninstall) ? Loc.T("已删除用户安装的模型。")
                    : Loc.T("无法删除模型。请等待下载结束或关闭正在使用该文件的应用后重试。");
            }
            finally { removingDeepWb = false; _refreshStorage?.Invoke(); }
        };
        refresh = Refresh;
        return PreferenceCard(Loc.T("AI 组件与模型"), pureNeg, Immediate(removePureNeg), pureNegFeedback,
            deepWb, Immediate(removeDeepWb), deepWbFeedback);
    }

    private Border BuildDustTrainingCard(State v)
    {
        _dustTrainingOn = new CheckBox
        {
            Content = new TextBlock
            {
                Text = Loc.T("自动保留 PURE Neg 除尘训练样本（供后续导出分享）"),
                TextWrapping = TextWrapping.Wrap,
            },
            IsChecked = v.DustTrainingOn,
        };
        _dustTrainingDir = new TextBox { Watermark = Loc.F($"留空 = {DustTrainingStore.DefaultDir}"), Text = v.DustTrainingDir };
        _dustTrainingBudget = Combo(DustTrainingBudgets.Select(g => Loc.F($"{g} GB")).ToArray(), v.DustTrainingBudget);
        _dustTrainingNote = Note();
        _dustTrainingMoveNote = Note();
        _dustTrainingFeedback = Note();

        var browse = new Button { Content = Loc.T("浏览…"), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = Loc.T("选择训练样本存放目录"), AllowMultiple = false });
            if (dirs.FirstOrDefault()?.TryGetLocalPath() is { } path) _dustTrainingDir.Text = path;
        };
        var reset = new Button { Content = Loc.T("恢复默认"), Margin = new Thickness(6, 0, 0, 0) };
        reset.Click += (_, _) => _dustTrainingDir.Text = "";
        var clear = new Button { Content = Loc.T("清除已保留样本") };
        clear.Click += async (_, _) =>
        {
            if (!TryDustTrainingDirectory(out string directory)) return;
            clear.IsEnabled = false;
            try
            {
                await _clearDustTrainingAsync(directory);
                _dustTrainingFeedback.Text = Loc.T("已清除所选目录中的保留样本。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { _dustTrainingFeedback.Text = Loc.F($"无法清除已保留样本：{ex.Message}"); }
            finally
            {
                clear.IsEnabled = true;
                _refreshStorage?.Invoke();
            }
        };

        _dustTrainingOn.IsCheckedChanged += (_, _) => UpdateDustTrainingNote();
        _dustTrainingDir.TextChanged += (_, _) =>
        {
            _dustTrainingFeedback.Text = null;
            UpdateDustTrainingNote();
            _refreshStorage?.Invoke();
        };
        _dustTrainingBudget.SelectionChanged += (_, _) => UpdateDustTrainingNote();
        var details = Details(Loc.T("训练样本位置与占用"), _dustTrainingNote);
        details.Expanded += (_, _) => _refreshStorage?.Invoke();
        UpdateDustTrainingNote();

        return PreferenceCard(Loc.T("PURE Neg 除尘训练样本"),
            _dustTrainingOn, DirectoryRow(_dustTrainingDir, browse, reset), _dustTrainingMoveNote,
            Row(Loc.T("存放上限"), _dustTrainingBudget), details, Immediate(clear), _dustTrainingFeedback);
    }

    private bool TryDustTrainingDirectory(out string directory)
    {
        directory = DustTrainingStore.ResolveDir(_dustTrainingDir.Text);
        try { directory = Path.GetFullPath(directory); return true; }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            _dustTrainingFeedback.Text = Loc.T("请输入有效的训练样本存放目录。");
            return false;
        }
    }

    private void UpdateDustTrainingNote()
    {
        UpdateMoveNote(_dustTrainingMoveNote, _dustTrainingDir.Text, Settings.Current.DustTrainingDirectory);
        string status = _dustTrainingOn.IsChecked == true
            ? Loc.T("已开启自动保留。应用修复时会在本机保存全分辨率副本，供后续导出。")
            : Loc.T("已关闭自动保留。应用修复时不会保存额外副本，已有样本仍可导出或清除。");
        if (!TryDustTrainingDirectory(out string where)) { _dustTrainingNote.Text = status; return; }

        _dustTrainingNote.Text = string.Join(Environment.NewLine, status, Loc.F($"位置：{where}"),
            Loc.F($"上限 {SelectedDustTrainingBudget} GB。超出时优先移除最早保存的样本。正在使用的样本和最新样本会保留。"));
        if (_storageReading is { } reading && reading.Selection.Dust == _dustTrainingDir.Text)
            _dustTrainingNote.Text += Environment.NewLine + Loc.F($"当前占用 {StorageBreakdown.FormatBytes(reading.DustBytes)}。");
    }

    private int SelectedDustTrainingBudget =>
        DustTrainingBudgets[Math.Clamp(_dustTrainingBudget.SelectedIndex, 0, DustTrainingBudgets.Length - 1)];

    private static Control Row(string label, Control control) => DialogLayout.SettingRow(label, control);

    private void Persist()
    {
        Settings.Model s = Settings.Current;
        s.DecodeBackend = (RawDecode.RawBackend)Math.Max(0, _backend.SelectedIndex);
        s.FbddMode = (RawDecode.FbddMode)Math.Max(0, _fbdd.SelectedIndex);
        s.CharacterizeRawNegativeView = _cameraColor.IsChecked ?? false;
        s.Theme = _theme.SelectedIndex == 1 ? "light" : "dark";
        s.Language = _language.SelectedIndex switch { 1 => "zh", 2 => "en", _ => "auto" };
        s.DecodeConcurrency = Math.Max(0, _concurrency.SelectedIndex);
        s.SequentialPhotoExport = _exportConcurrency.SelectedIndex == 1;
        s.MemoryProfile = SelectedMemoryProfile;
        RuntimeMemoryCoordinator.Shared.ApplyProfile(s.MemoryProfile);
        // On shares the Auto row. Even assigning the same mode clears workload calibration.
        if (!Settings.GpuControlledByEnvironment && _gpu.SelectedIndex != _initialGpu)
        {
            s.GpuMode = _gpu.SelectedIndex == 1 ? GpuAccelerationMode.Off : GpuAccelerationMode.Auto;
            if (GpuAcceleration.Mode != s.GpuMode) GpuAcceleration.Mode = s.GpuMode;
        }
        s.AutoInvertOnImport = _autoInvert.IsChecked ?? true;
        s.CacheEnabled = _cacheOn.IsChecked ?? true;
        s.CachePersistent = _cachePersist.IsChecked ?? false;
        s.CacheDirectory = (_cacheDir.Text ?? "").Trim();
        s.CacheBudgetGb = CacheBudgets[Math.Clamp(_cacheBudget.SelectedIndex, 0, CacheBudgets.Length - 1)];
        s.SheetCacheDirectory = (_sheetDir.Text ?? "").Trim();
        s.SheetCacheBudgetGb = SheetBudgets[Math.Clamp(_sheetBudget.SelectedIndex, 0, SheetBudgets.Length - 1)];
        s.DustTrainingRetentionEnabled = _dustTrainingOn.IsChecked == true;
        s.DustTrainingDirectory = (_dustTrainingDir.Text ?? "").Trim();
        s.DustTrainingBudgetGb = SelectedDustTrainingBudget;
        Settings.Save();
        App.ApplyTheme(s.Theme);
        Loc.Apply(s.Language);
    }
}
