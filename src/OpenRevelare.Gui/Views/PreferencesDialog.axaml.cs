using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using OpenRevelare.Core;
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
    private TextBox _sheetDir = new();
    private ComboBox _sheetBudget = new();
    private TextBlock _sheetNote = new();
    private CheckBox _dustTrainingOn = new();
    private TextBox _dustTrainingDir = new();
    private ComboBox _dustTrainingBudget = new();
    private TextBlock _dustTrainingNote = new();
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
        Closed += (_, _) => { if (!_accepted) { App.ApplyTheme(); Loc.Apply(); } };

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
        _sheetNote = Note();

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
                Row(Loc.T("缓存上限"), _cacheBudget),
                Details(Loc.T("缓存位置与占用"), _cacheNote)),
            PreferenceCard(Loc.T("图库缩略图（印样）"),
                sheetRow,
                Row(Loc.T("存放上限"), _sheetBudget),
                Details(Loc.T("印样缓存详情"), _sheetNote)),
            BuildDustTrainingCard(v));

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
        if (_cacheOn.IsChecked != true)
        {
            _cacheNote.Text = Loc.T("已关闭：每次解码都会重跑 Adobe 转换（60MP 约 3.5 秒/次），"
                                    + "放大查看时也无法只解码局部。");
            return;
        }
        int gb = CacheBudgets[Math.Clamp(_cacheBudget.SelectedIndex, 0, CacheBudgets.Length - 1)];
        string where = string.IsNullOrWhiteSpace(_cacheDir.Text)
            ? Loc.T(@"跟随源文件：<素材目录>\.revelare-cache\（不会写系统盘）")
            : _cacheDir.Text!.Trim() + @"\.revelare-cache\";
        bool persist = _cachePersist.IsChecked == true;
        _cacheNote.Text =
            Loc.F($"位置：{where}") + Environment.NewLine +
            Loc.F($"每帧约 349 MB（60MP）；上限 {gb} GB ≈ {gb * 1024 / 349} 帧，超出按最近最少使用淘汰。") + Environment.NewLine +
            Loc.F($"当前占用 {DngCache.CurrentBytes() / 1048576.0:F0} MB。") + Environment.NewLine +
            (persist
                ? Loc.T("跨会话保留：重开应用直接命中缓存（命中 418 毫秒 vs 未命中 6.1 秒/帧），"
                        + "上限与淘汰照常生效，随时可关掉或手动删除 .revelare-cache 目录。")
                : Loc.T("仅本次会话：退出时自动删除，异常退出留下的目录会在下次启动时清掉——"
                        + "代价是每次重开应用、重开卷都要重付一遍 Adobe 转换。"));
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
        int gb = SheetBudgets[Math.Clamp(_sheetBudget.SelectedIndex, 0, SheetBudgets.Length - 1)];
        string where = string.IsNullOrWhiteSpace(_sheetDir.Text)
            ? @"%LOCALAPPDATA%\OpenRevelare\sheets\"
            : _sheetDir.Text!.Trim();
        _sheetNote.Text =
            Loc.F($"位置：{where}") + Environment.NewLine +
            Loc.F($"每卷一张印样（2048 长边 JPEG），约 300 KB；上限 {gb} GB ≈ {gb * 1024 * 1024 / 300} 卷，超出按最早写入淘汰，被淘汰的卷下次打开自动重画。") + Environment.NewLine +
            Loc.F($"当前占用 {SheetStore.TotalBytes() / 1048576.0:F1} MB。可安全删除——只是封面，不含任何调整。");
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
            _dustTrainingOn, DirectoryRow(_dustTrainingDir, browse, reset),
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
