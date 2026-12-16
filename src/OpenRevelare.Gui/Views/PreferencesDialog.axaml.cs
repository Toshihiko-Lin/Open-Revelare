using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OpenRevelare.Core;
using OpenRevelare.DeepWb.Onnx;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

/// <summary>偏好设置 — port of Python's 设置 → 偏好设置. Persists via <see cref="Settings"/>.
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
    internal const int StorageCategory = 2;
    private readonly Func<string, Task> _clearDustTrainingAsync;
    private readonly DispatcherTimer _storageTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private Action? _refreshStorage;
    private bool _accepted;
    private ComboBox _backend = new();
    private ComboBox _fbdd = new();
    private ComboBox _theme = new();
    private ComboBox _language = new();
    private ComboBox _concurrency = new();
    private ComboBox _exportConcurrency = new();
    private ComboBox _gpu = new();
    private ListBox _category = new();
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

    /// <summary>Index 0 is 自动; index N is a manual limit of N. Mirrors ImageIo's HardCap.</summary>
    private const int MaxConcurrency = 8;

    /// <summary>Everything the user can have changed but not yet saved.</summary>
    private sealed record State(int Backend, int Fbdd, int Theme, int Language, int Concurrency,
                                bool CacheOn, bool CachePersist, string CacheDir, int CacheBudget,
                                string SheetDir, int SheetBudget, bool DustTrainingOn, string DustTrainingDir,
                                int DustTrainingBudget, bool AutoInvert, int Gpu, bool CameraColor,
                                int Category, bool SequentialExport);

    public PreferencesDialog(Func<Task>? clearDustTrainingAsync = null, int initialCategory = 0)
        : this(initialCategory, directory => clearDustTrainingAsync is not null && DustTrainingStore.SameDirectory(directory, DustTrainingStore.CurrentDir)
            ? clearDustTrainingAsync() : Task.Run(() => new DustTrainingStore(directory).Clear()))
    {
    }

    internal PreferencesDialog(int initialCategory, Func<string, Task> clearDustTrainingAsync)
    {
        _clearDustTrainingAsync = clearDustTrainingAsync;
        Classes.Add("dialog");
        Width = 760; MinWidth = 640; MinHeight = 480;
        Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Title-bar close, Escape and Cancel all discard the same preview (D08).
        _storageTimer.Tick += (_, _) => _refreshStorage?.Invoke();
        Closed += (_, _) =>
        {
            _storageTimer.Stop();
            if (!_accepted) { App.ApplyTheme(); Loc.Apply(); }
        };

        Settings.Model s = Settings.Current;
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
            Gpu: s.GpuMode == GpuAccelerationMode.Off ? 1 : 0,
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
        CameraColor: _cameraColor.IsChecked ?? false,
        Category: Math.Max(0, _category.SelectedIndex),
        SequentialExport: _exportConcurrency.SelectedIndex == 1);

    private void Build(State v)
    {
        Title = Loc.T("偏好设置");
        _cameraColor = new CheckBox { Content = Loc.T("使用相机色彩显示 RAW 底片（仅影响查看）"), IsChecked = v.CameraColor };
        ToolTip.SetTip(_cameraColor, Loc.T("采用相机矩阵与拍摄白平衡显示底片；不改变片基采样、反相或导出。缺少有效矩阵时保留原显示。"));

        _backend = Combo(new[] { Loc.T("自动（LibRaw；打不开的文件才用 DNG Converter）"), "LibRaw", "Adobe DNG Converter" }, v.Backend);
        _fbdd = Combo(new[] { Loc.T("关闭", "FBDD"), Loc.T("轻度"), Loc.T("完全") }, v.Fbdd);
        _theme = Combo(new[] { Loc.T("深色"), Loc.T("浅色") }, v.Theme);
        _gpu = Combo(new[] { Loc.T("自动（按实测选择 CPU 或 GPU）"), Loc.T("关闭", "GPU") }, v.Gpu);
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

        _concurrency.SelectionChanged += (_, _) => UpdateConcurrencyNote();
        _cacheOn.IsCheckedChanged += (_, _) => UpdateCacheNote();
        _cachePersist.IsCheckedChanged += (_, _) => UpdateCacheNote();
        _cacheBudget.SelectionChanged += (_, _) => UpdateCacheNote();
        _cacheDir.TextChanged += (_, _) => UpdateCacheNote();
        _sheetBudget.SelectionChanged += (_, _) => UpdateSheetNote();
        _sheetDir.TextChanged += (_, _) => UpdateSheetNote();
        UpdateConcurrencyNote();
        UpdateCacheNote();
        UpdateSheetNote();

        var browse = new Button { Content = Loc.T("浏览…"), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = Loc.T("选择缓存目录"), AllowMultiple = false });
            if (dirs.FirstOrDefault()?.TryGetLocalPath() is { } d) { _cacheDir.Text = d; UpdateCacheNote(); }
        };
        var clear = new Button { Content = Loc.T("恢复默认"), Margin = new Thickness(6, 0, 0, 0) };
        clear.Click += (_, _) => { _cacheDir.Text = ""; UpdateCacheNote(); };
        var dirRow = DirectoryRow(_cacheDir, browse, clear);

        _autoInvert.SetValue(ToolTip.TipProperty, Loc.T("设置下次导入的默认选项；每次仍可在导入窗口修改。"));

        var sheetBrowse = new Button { Content = Loc.T("浏览…"), Margin = new Thickness(6, 0, 0, 0) };
        sheetBrowse.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions { Title = Loc.T("选择印样存放目录"), AllowMultiple = false });
            if (dirs.FirstOrDefault()?.TryGetLocalPath() is { } d) { _sheetDir.Text = d; UpdateSheetNote(); }
        };
        var sheetClear = new Button { Content = Loc.T("恢复默认"), Margin = new Thickness(6, 0, 0, 0) };
        sheetClear.Click += (_, _) => { _sheetDir.Text = ""; UpdateSheetNote(); };
        var sheetRow = DirectoryRow(_sheetDir, sheetBrowse, sheetClear);

        var cacheDetails = Details(Loc.T("缓存位置与占用"), _cacheNote);
        cacheDetails.Expanded += (_, _) => UpdateCacheNote();
        var sheetDetails = Details(Loc.T("印样缓存详情"), _sheetNote);
        sheetDetails.Expanded += (_, _) => UpdateSheetNote();
        var cacheActions = CacheClearControls(() =>
        {
            string? directory = _cacheDir.Text;
            bool persistent = _cachePersist.IsChecked == true;
            return () => DngCache.Clear(directory, persistent);
        }, UpdateCacheNote);
        var sheetActions = CacheClearControls(() =>
        {
            string? directory = _sheetDir.Text;
            return () => SheetStore.Clear(directory);
        }, UpdateSheetNote);
        var models = BuildModelStorageCard(out var refreshModels);
        var tempNote = Note();
        bool measuring = false;
        _refreshStorage = async () =>
        {
            if (measuring) return;
            measuring = true;
            try
            {
                var temp = AppTempStorage.Default;
                long bytes = await Task.Run(temp.TotalBytes);
                tempNote.Text = StorageReadout(temp.Root, bytes);
                refreshModels();
            }
            finally { measuring = false; }
        };

        // Preferences are grouped by the question the user is trying to answer, rather than by
        // implementation type. This keeps the common appearance/import choices away from RAW
        // internals and puts every directory/budget in one predictable place.
        Control general = CategoryPage(
            Loc.T("通用"),
            Loc.T("界面外观、语言和每次导入时采用的默认行为。"),
            PreferenceCard(Loc.T("外观与语言"),
                Row(Loc.T("界面主题"), _theme),
                // Deliberately bilingual and NOT translated: this is the row you have to find
                // when the UI is in a language you cannot read.
                Row("界面语言 / Language", _language)),
            PreferenceCard(Loc.T("导入默认值"),
                _autoInvert,
                Description(Loc.T("只设置下一次导入的默认状态；导入窗口仍可逐次修改。"))));

        Control imaging = CategoryPage(
            Loc.T("图像与性能"),
            Loc.T("控制 RAW 解码质量、并发数量以及可用的硬件加速。"),
            PreferenceCard(Loc.T("RAW 解码"),
                Row(Loc.T("RAW 解码后端"), _backend),
                _dngNote,
                Row(Loc.T("FBDD 色度降噪（去马赛克前）"), _fbdd),
                _cameraColor),
            PreferenceCard(Loc.T("性能"),
                Row(Loc.T("GPU 加速"), _gpu),
                Description(Loc.T("加速大图缩放与输出锐化；设备不可用或没有提速时自动使用 CPU。Windows 和 macOS 均支持。")),
                Row(Loc.T("RAW 并发解码数"), _concurrency),
                Details(Loc.T("解码资源详情"), _concurrencyNote)),
            PreferenceCard(Loc.T("照片导出"),
                Row(Loc.T("导出处理方式"), _exportConcurrency),
                Description(Loc.T("照片始终逐张导出。串行模式用一个线程处理像素和 TIFF 压缩，可能较慢。"))));

        Control storage = CategoryPage(
            Loc.T("存储"),
            Loc.T("管理转换缓存、图库缩略图和除尘训练样本的位置与空间上限。"),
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
            BuildDustTrainingCard(v), models,
            PreferenceCard(Loc.T("临时工作区"), tempNote,
                Description(Loc.T("审阅草稿和转换临时文件会在使用结束、关闭应用或下次启动时自动清理。"))));

        Control[] pages = { general, imaging, storage };
        var pageHost = new Grid();
        foreach (Control page in pages) pageHost.Children.Add(page);

        _category = new ListBox
        {
            ItemsSource = new[] { Loc.T("通用"), Loc.T("图像与性能"), Loc.T("存储") },
            SelectedIndex = Math.Clamp(v.Category, 0, pages.Length - 1),
            Classes = { "preferencesNav" },
        };
        void ShowCategory()
        {
            int selected = Math.Clamp(_category.SelectedIndex, 0, pages.Length - 1);
            for (int i = 0; i < pages.Length; i++) pages[i].IsVisible = i == selected;
            if (selected == StorageCategory)
            {
                UpdateCacheNote();
                UpdateSheetNote();
                _refreshStorage?.Invoke();
                _storageTimer.Start();
            }
            else _storageTimer.Stop();
        }
        _category.SelectionChanged += (_, _) => ShowCategory();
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

        var contentGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("148,1,*") };
        contentGrid.Children.Add(_category);
        var divider = new Border { Background = App.Current?.FindResource("BorderSoftBrush") as IBrush };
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

        var heading = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 16) };
        heading.Children.Add(new TextBlock { Text = Loc.T("偏好设置"), Classes = { "dialogTitle" }, Margin = new Thickness(0) });
        heading.Children.Add(Description(Loc.T("应用级设置；不会改变当前卷的校准、成片调整或导出参数。")));

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        Control actions = DialogLayout.Actions(cancel, save);
        actions.Margin = new Thickness(0, 16, 0, 0);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(contentGrid);
        Content = root;
    }

    private static ComboBox Combo(string[] items, int index) =>
        new() { ItemsSource = items, SelectedIndex = Math.Clamp(index, 0, items.Length - 1) };

    private static TextBlock Note() => new() { Classes = { "dialogNote" } };

    private static TextBlock Description(string text) => new()
    {
        Text = text,
        Classes = { "dialogNote" },
    };

    private static StackPanel CategoryPage(string title, string description, params Control[] sections)
    {
        var page = new StackPanel { Spacing = 10 };
        page.Children.Add(new TextBlock { Text = title, Classes = { "preferenceCategoryTitle" } });
        page.Children.Add(Description(description));
        foreach (Control section in sections) page.Children.Add(section);
        return page;
    }

    private static Border PreferenceCard(string title, params Control[] content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = title, Classes = { "sectionHead" } });
        foreach (Control item in content) panel.Children.Add(item);
        return new Border { Child = panel, Classes = { "preferenceCard" } };
    }

    private static Expander Details(string title, Control content) => new()
    {
        Header = title, Content = content, Margin = new Thickness(0, 0, 0, 8),
    };

    private static Grid DirectoryRow(Control path, Button browse, Button clear)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        Grid.SetColumn(browse, 1); Grid.SetColumn(clear, 2);
        row.Children.Add(path); row.Children.Add(browse); row.Children.Add(clear);
        return row;
    }

    /// <summary>Show what the current choice actually means — for 自动 that is a live number,
    /// and without it the setting is a black box the user has no way to sanity-check.</summary>
    private void UpdateConcurrencyNote()
    {
        var (autoPreview, autoFull, free) = ImageIo.AutoConcurrencyInfo();
        string freeText = free is long f
            ? Loc.F($"当前可用内存 {f / 1073741824.0:F1} GB")
            : Loc.T("本平台无法读取可用内存，退回按总内存估算");

        // One interpolated literal apiece, not a concatenation: `$"…" + "…"` collapses to a plain
        // string before Loc.F could see the composite format, and the overload would not bind.
        _concurrencyNote.Text = _concurrency.SelectedIndex <= 0
            ? Loc.F($"{freeText}。按典型 RAW 估计，预览可同时解码 {autoPreview} 张，全尺寸 {autoFull} 张。实际并发随文件尺寸和可用内存调整。")
            : Loc.F($"并发上限为 {_concurrency.SelectedIndex} 张。{freeText}。实际并发仍随文件尺寸和可用内存调整。");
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
        var lines = new List<string>
        {
            StorageReadout(where, DngCache.CurrentBytes(_cacheDir.Text, persist)),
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
            Loc.F($"每卷一张印样（2048 长边 JPEG），约 300 KB；上限 {gb} GB ≈ {gb * 1024 * 1024 / 300} 卷，超出按最早写入淘汰，被淘汰的卷下次打开自动重画。") + Environment.NewLine +
            Loc.F($"当前占用 {SheetStore.TotalBytes(_sheetDir.Text) / 1048576.0:F1} MB。可安全删除——只是封面，不含任何调整。");
    }

    private static string StorageReadout(string location, long bytes)
    {
        double mb = bytes / 1048576.0;
        string usage = mb < 1024 ? Loc.F($"{mb:F1} MB") : Loc.F($"{mb / 1024:F1} GB");
        return Loc.F($"位置：{location}") + Environment.NewLine + Loc.F($"当前占用 {usage}。");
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
        return new StackPanel { Spacing = 4, Children = { clear, feedback } };
    }

    private static Border BuildModelStorageCard(out Action refresh)
    {
        var pureNeg = Note();
        var deepWb = Note();
        var pureNegFeedback = Note();
        var deepWbFeedback = Note();
        var removePureNeg = new Button { Content = Loc.T("删除组件"), IsEnabled = false };
        var removeDeepWb = new Button { Content = Loc.T("删除模型"), IsEnabled = false };
        bool removingPureNeg = false, removingDeepWb = false;

        void Refresh()
        {
            bool pureNegInstalled = PureNegComponent.IsInstalled;
            bool pureNegInUse = PureNegComponent.IsInUse;
            long pureNegBytes = PureNegComponent.InstalledBytes();
            string pureNegStatus = pureNegInUse ? Loc.T("正在使用")
                : pureNegInstalled ? Loc.T("已安装到用户目录") : Loc.T("未安装");
            pureNeg.Text = $"PURE Neg · {pureNegStatus}" + Environment.NewLine +
                StorageReadout(PureNegComponent.InstalledDirectory, pureNegBytes);
            if (PureNegComponent.BundledNativePath is { } addon)
                pureNeg.Text += Environment.NewLine + Loc.F($"随应用提供的加速库会保留：{addon}");
            removePureNeg.IsEnabled = (pureNegInstalled || pureNegBytes > 0) && !pureNegInUse && !removingPureNeg;

            bool userModel = DeepWbModel.IsUserInstalled;
            string deepWbStatus = userModel ? Loc.T("已安装到用户目录")
                : DeepWbModel.IsBundledOnly ? Loc.T("随应用提供，无法在此删除") : Loc.T("未安装");
            deepWb.Text = $"Deep-WB · {deepWbStatus}" + Environment.NewLine +
                StorageReadout(DeepWbModel.DefaultPath, DeepWbModel.InstalledBytes());
            removeDeepWb.IsEnabled = userModel && !DeepWbModel.IsInstalling && !removingDeepWb;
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
            finally { removingPureNeg = false; Refresh(); }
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
            finally { removingDeepWb = false; Refresh(); }
        };
        refresh = Refresh;
        return PreferenceCard(Loc.T("AI 组件与模型"), pureNeg, removePureNeg, pureNegFeedback,
            deepWb, removeDeepWb, deepWbFeedback);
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
                UpdateDustTrainingNote();
            }
        };

        _dustTrainingOn.IsCheckedChanged += (_, _) => UpdateDustTrainingNote();
        _dustTrainingDir.TextChanged += (_, _) => { _dustTrainingFeedback.Text = null; UpdateDustTrainingNote(); };
        _dustTrainingBudget.SelectionChanged += (_, _) => UpdateDustTrainingNote();
        var details = Details(Loc.T("训练样本位置与占用"), _dustTrainingNote);
        details.Expanded += (_, _) => UpdateDustTrainingNote();
        UpdateDustTrainingNote();

        return PreferenceCard(Loc.T("PURE Neg 除尘训练样本"),
            _dustTrainingOn, DirectoryRow(_dustTrainingDir, browse, reset), _dustTrainingMoveNote,
            Row(Loc.T("存放上限"), _dustTrainingBudget), details, clear, _dustTrainingFeedback);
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

        double mb = DustTrainingStore.TotalBytes(where) / (double)(1L << 20);
        string usage = mb < 1024 ? Loc.F($"{mb:F1} MB") : Loc.F($"{mb / 1024:F1} GB");
        _dustTrainingNote.Text = string.Join(Environment.NewLine, status, Loc.F($"位置：{where}"),
            Loc.F($"上限 {SelectedDustTrainingBudget} GB。超出时优先移除最早保存的样本。正在使用的样本和最新样本会保留。"),
            Loc.F($"当前占用 {usage}。"));
    }

    private int SelectedDustTrainingBudget =>
        DustTrainingBudgets[Math.Clamp(_dustTrainingBudget.SelectedIndex, 0, DustTrainingBudgets.Length - 1)];

    private static Control Row(string label, Control control)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("152,*"), Margin = new Thickness(0, 6, 0, 0) };
        // Wraps: an English label ("FBDD chroma noise reduction (pre-demosaic)") is three times
        // the width of its Chinese original, and this column is what is left of 460px after the
        // control's 220.
        var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center,
                                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(t, 0);
        control.MinWidth = 0;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(control, 1);
        g.Children.Add(t);
        g.Children.Add(control);
        return g;
    }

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
        s.GpuMode = _gpu.SelectedIndex == 1 ? GpuAccelerationMode.Off : GpuAccelerationMode.Auto;
        GpuAcceleration.Mode = s.GpuMode;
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
