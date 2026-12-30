using System.ComponentModel;
using Avalonia.Media.Imaging;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private double[] _diBalanceShadows = [0, 0], _diBalanceMidtones = [0, 0], _diBalanceHighlights = [0, 0];

    public double[] DiBalanceShadows => _diBalanceShadows;
    public double[] DiBalanceMidtones => _diBalanceMidtones;
    public double[] DiBalanceHighlights => _diBalanceHighlights;
    public bool HasDiShadowsBalance => ModernModeSettings.HasShift(_diBalanceShadows);
    public bool HasDiMidtonesBalance => ModernModeSettings.HasShift(_diBalanceMidtones);
    public bool HasDiHighlightsBalance => ModernModeSettings.HasShift(_diBalanceHighlights);
    public bool HasDiColorBalance => HasDiShadowsBalance || HasDiMidtonesBalance || HasDiHighlightsBalance;
    public string DiBalanceShadowsReadout => ColorBalanceWheelMath.Readout(_diBalanceShadows[0], _diBalanceShadows[1]);
    public string DiBalanceMidtonesReadout => ColorBalanceWheelMath.Readout(_diBalanceMidtones[0], _diBalanceMidtones[1]);
    public string DiBalanceHighlightsReadout => ColorBalanceWheelMath.Readout(_diBalanceHighlights[0], _diBalanceHighlights[1]);

    private double[]? DiBalanceZone(int zone) => zone switch
    {
        0 => _diBalanceShadows,
        1 => _diBalanceMidtones,
        2 => _diBalanceHighlights,
        _ => null,
    };

    public void SetDiColorBalance(int zone, double warmth, double tint)
    {
        if (!IsCinemaDiWorkflow || Monochrome || !_paramsLoaded || !double.IsFinite(warmth) || !double.IsFinite(tint)
            || DiBalanceZone(zone) is not { } balance) return;
        (warmth, tint) = ColorBalanceWheelMath.Clamp(warmth, tint);
        if (balance[0] == warmth && balance[1] == tint) return;
        (balance[0], balance[1]) = (warmth, tint);
        NotifyDiColorBalance();
        ScheduleRender(singleFrameEdit: true);
    }

    public void ResetDiColorBalance(int? zone = null)
    {
        if (!IsCinemaDiWorkflow || Monochrome || !_paramsLoaded || !HasDiColorBalance) return;
        var balance = zone is int i ? DiBalanceZone(i) : null;
        if (zone.HasValue && (balance is null || !ModernModeSettings.HasShift(balance))) return;
        CommitUndo();
        if (balance is not null) Array.Clear(balance);
        else
        {
            Array.Clear(_diBalanceShadows);
            Array.Clear(_diBalanceMidtones);
            Array.Clear(_diBalanceHighlights);
        }
        NotifyDiColorBalance();
        ScheduleRender(singleFrameEdit: true);
        CommitUndo();
    }

    private void LoadDiColorBalance(FinishAdjustments finish)
    {
        _diBalanceShadows = [.. finish.ColorBalanceShadows];
        _diBalanceMidtones = [.. finish.ColorBalanceMidtones];
        _diBalanceHighlights = [.. finish.ColorBalanceHighlights];
        NotifyDiColorBalance();
    }

    private void NotifyDiColorBalance()
    {
        OnPropertyChanged(nameof(DiBalanceShadows));
        OnPropertyChanged(nameof(DiBalanceMidtones));
        OnPropertyChanged(nameof(DiBalanceHighlights));
        OnPropertyChanged(nameof(DiBalanceShadowsReadout));
        OnPropertyChanged(nameof(DiBalanceMidtonesReadout));
        OnPropertyChanged(nameof(DiBalanceHighlightsReadout));
        OnPropertyChanged(nameof(HasDiShadowsBalance));
        OnPropertyChanged(nameof(HasDiMidtonesBalance));
        OnPropertyChanged(nameof(HasDiHighlightsBalance));
        OnPropertyChanged(nameof(HasDiColorBalance));
    }

    public bool IsFilmPrint => IsCinemaDiWorkflow && _cinemaDiSettings.RenderBranch == CinemaDiRenderBranch.FilmPrint;
    public bool ShowLegacyDigitalNotice => IsCinemaDiWorkflow && !IsFilmPrint &&
        _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.ClassicV1;

    public bool ShowAces2Controls => IsCinemaDiWorkflow && ShowDigitalInfo &&
        _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1;
    public bool IsAces2ModernDisplay => Aces2Reference == Aces2ReferenceMode.ModernDisplay;
    public bool IsAces2CinemaReference => Aces2Reference == Aces2ReferenceMode.CinemaReference;

    public Aces2ReferenceMode Aces2Reference
    {
        get => _cinemaDiSettings.Aces2Reference;
        set
        {
            if (!IsCinemaDiWorkflow || !_paramsLoaded || CurrentFrame is not { } frame ||
                !Enum.IsDefined(value) || value == Aces2Reference) return;
            CommitUndo();
            _cinemaDiSettings.Aces2Reference = value;
            frame.Params.CinemaDiSettings.Aces2Reference = _cinemaDiSettings.Aces2Reference;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAces2ModernDisplay));
            OnPropertyChanged(nameof(IsAces2CinemaReference));
            InvalidatePositiveThumbnail(frame);
            ScheduleRender(singleFrameEdit: true);
            CommitUndo();
            ScheduleGallery();
        }
    }

    public void UpgradeLegacyDigitalToAces2() => UpgradeDigital(wholeRoll: false);
    public void UpgradeRollLegacyDigitalToAces2() => UpgradeDigital(wholeRoll: true);

    private void UpgradeDigital(bool wholeRoll)
    {
        if (!IsCinemaDiWorkflow || !_paramsLoaded || CurrentFrame is not { } current) return;
        CommitLiveParams(current);
        var targets = Frames.Where(f => (wholeRoll || f == current) && f.Params.CinemaDiSettings is
            { RenderBranch: CinemaDiRenderBranch.DigitalCinema, DigitalDrt: DigitalCinemaDrt.ClassicV1 }).ToArray();
        if (targets.Length == 0) return;

        CommitUndo();
        foreach (var frame in targets)
        {
            var settings = frame.Params.CinemaDiSettings;
            settings.DigitalDrt = DigitalCinemaDrt.Aces2V1;
            settings.DigitalInitialized = true;
            settings.LegacyDigital = false;
            InvalidatePositiveThumbnail(frame);
        }
        if (targets.Contains(current)) LoadParams(current.Params);
        MarkEdit();
        CommitUndo();
        if (wholeRoll) RestartThumbnails();
    }

    public CodeHistogram? PlacementBefore { get; private set; }
    public CodeHistogram? PlacementAfter { get; private set; }
    public string PlacementSummary { get; private set; } = "";

    public void RefreshPlacement()
    {
        if (!IsCinemaDiWorkflow || !_paramsLoaded) return;
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        var samples = CineonPlacement.Samples(film);
        PlacementBefore = CineonPlacement.Histogram(samples);
        PlacementAfter = CineonPlacement.Histogram(samples,p);
        static string Percentiles(CodeHistogram h) => string.Join(" / ",h.Percentiles.Select(v => $"{v:F1}"));
        PlacementSummary = $"P0.1 / 1 / 50 / 99 / 99.9\n{Percentiles(PlacementBefore)} →\n{Percentiles(PlacementAfter)}" +
            $"\n{Loc.T("超出范围")} {PlacementAfter.OutsideFraction:P2} · Δ1023 {1023-PlacementAfter.Percentiles[4]:F1}";
        OnPropertyChanged(nameof(PlacementBefore));
        OnPropertyChanged(nameof(PlacementAfter));
        OnPropertyChanged(nameof(PlacementSummary));
    }

    public void PlaceCinemaPatch((double X,double Y,double W,double H) rect, int aim)
    {
        if (!IsCinemaDiWorkflow || !_paramsLoaded) return;
        var p = ForPreview(BuildParams());
        if (CurrentFilm(p) is not { } film) return;
        var patch = CineonPlacement.Samples(film,rect);
        if (patch.Length == 0) { StatusText = Loc.T("有效像素不足，请选择更大的中性区域。"); return; }
        double ev;
        string diagnostics = "";
        if (aim == 0)
        {
            var match = CineonPlacement.AutoMatchMidGreyToPrint(p,patch,ColorManagement,frame:CineonPlacement.Samples(film));
            ev = match.Exposure;
            diagnostics = $" · ΔY {match.Residual:F5} · Δxy {match.ChromaticityShift:F5}";
            if (!match.CanApply)
            {
                StatusText = $"{Loc.T("请手动确认曝光")} {ev:+0.000;-0.000;0} EV{diagnostics}";
                return;
            }
        }
        else ev = CineonPlacement.PlacePatchAtCode(p,CineonPlacement.Histogram(patch,p).Percentiles[2],aim);
        if (ev is < -3 or > 3) { StatusText = Loc.T("超出范围") + $" {ev:F3} EV"; return; }
        CommitUndo();
        PrintExposureEv = ev;
        CommitUndo();
        RefreshPlacement();
        StatusText = $"ΔEV {ev-p.PrintExposureEv:+0.000;-0.000;0} · {Loc.T("超出范围")} {PlacementAfter?.Outside}{diagnostics}";
    }

    public CinemaDiRenderBranch CinemaBranch
    {
        get => _cinemaDiSettings.RenderBranch;
        set
        {
            if (!IsCinemaDiWorkflow || value == CinemaBranch || !Enum.IsDefined(value)) return;
            ChangeCinemaBranch(value);
        }
    }

    private CinemaDiModeSettings LiveCinemaSettings()
    {
        var copy = _cinemaDiSettings.Clone();
        if (IsModernWorkflow || IsDarkroomWorkflow) return copy;
        copy.PrintLut = _storedPrintLut;
        copy.PrintLutOutput = _storedPrintLutOutput;
        copy.PrintExposureEv = _printExposureEv;
        copy.PrinterLights = [.. _printerLights];
        copy.PrintContrast = _printContrast;
        if (IsFilmPrint) copy.PrintFinish = LiveFinish();
        else if (IsCinemaDiWorkflow) copy.Finish = LiveFinish();
        return copy;
    }

    private void ChangeCinemaBranch(CinemaDiRenderBranch branch, string? path = null,
        string? output = null, ExternalPrintContract? contract = null, ExternalCreativeLutContract? creative = null)
    {
        using var batch = BeginUiBatch();
        CancelLutImport();
        CommitLiveParams(CurrentFrame);
        CommitUndo();
        var settings = LiveCinemaSettings();
        settings.SwitchBranch(branch);
        if (branch == CinemaDiRenderBranch.FilmPrint && path == null && PrintLuts.Resolve(settings.PrintLut) == null)
        {
            StatusText = Loc.T("拷贝片不可用，请重新链接。");
            OnPropertyChanged(nameof(IsFilmPrint));
            return;
        }
        if (path != null && branch == CinemaDiRenderBranch.DigitalCinema)
        {
            settings.DigitalCreativeLut = path;
            settings.DigitalCreativeContract = creative;
            settings.DigitalCreativeLutStrength = 1;
        }
        else if (path != null)
        {
            settings.PrintLut = path;
            settings.PrintLutOutput = output ?? "";
            settings.ExternalContract = contract;
        }
        if (CurrentFrame is { } frame && _paramsLoaded)
        {
            frame.Params.CinemaDiSettings = settings;
            LoadParams(frame.Params);
            frame.RefreshText();
            InvalidatePositiveThumbnail(frame);
            MarkEdit();
            CommitUndo();
        }
        else
        {
            _cinemaDiSettings = settings;
            _storedPrintLut = settings.PrintLut;
            _storedPrintLutOutput = settings.PrintLutOutput;
            SyncPrintLut();
            NotifyDiControls();
        }
        if (path != null) RevealPickedLutCategory(path);
        NotifyProjectDependencies();
    }

    private static void CopyBranch(CinemaDiModeSettings source, CinemaDiModeSettings target)
    {
        target.SwitchBranch(source.RenderBranch);
        if (source.RenderBranch == CinemaDiRenderBranch.DigitalCinema)
        {
            target.DigitalDrt = source.DigitalDrt;
            target.Aces2Reference = source.Aces2Reference;
            target.LegacyDigital = source.LegacyDigital;
            target.DigitalCreativeLut = source.DigitalCreativeLut;
            target.DigitalCreativeLutStrength = source.DigitalCreativeLutStrength;
            target.DigitalCreativeContract = source.DigitalCreativeContract;
            return;
        }
        target.PrintLut = source.PrintLut;
        target.PrintLutOutput = source.PrintLutOutput;
        target.ExternalContract = source.ExternalContract;
    }

    private readonly CinemaGalleryCoordinator _cinemaGallery;
    private readonly CinemaNodePreviewCoordinator _cinemaNodePreviews;
    // The last scheduled task remains observable by the gallery lifecycle tests.
    private Task _galleryTask = Task.CompletedTask;
    internal CinemaStock[] CinemaStocks
    {
        get
        {
            var cards = new List<CinemaStock>();
            if (IsFilmPrint)
            {
                for (int i = 1; i < _printLutPaths.Count - 1; i++)
                    cards.Add(Card(_printLutPaths[i], i, PrintLutNames[i]));
            }
            else
            {
                cards.Add(new("", 0, _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1
                    ? Loc.T("无（纯 ACES 2）") : Loc.T("无（纯 Classic）"), LutAvailability.Ready, "__none__"));
                foreach (string path in _dropIns.Append(_cinemaDiSettings.DigitalCreativeLut)
                    .Where(p => p.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    cards.Add(Card(path, cards.Count, ""));
            }
            return cards.ToArray();
        }
    }

    private CinemaStock Card(string path, int index, string name)
    {
        if (PrintStockCatalog.Find(path) is { } stock)
            return stock.Group == "Historical"
                ? new(path, index, name, LutAvailability.Ready, "__builtin_historical__", Loc.T("历史拷贝片"))
                : new(path, index, name, LutAvailability.Ready, "__builtin_modern__", Loc.T("现代拷贝片"));
        if (PrintLuts.IsBuiltin(path))
            return new(path, index, name, LutAvailability.Ready, "__builtin_modern__", Loc.T("现代拷贝片"));
        var probe = PrintLutMetadata.Read(path);
        var state = PrintLutMetadata.EvaluateLutAvailability(probe, RenderWorkflowMode.CinemaDi, CinemaBranch, HdrEnabled);
        if (state.IsAvailable && path == ActiveCinemaLut)
        {
            if (!IsFilmPrint && _cinemaDiSettings.DigitalCreativeContract is { } look)
                state = CreativeBypassed ? PrintLutMetadata.EvaluateLutAvailability(
                    probe with { InputEncoding = Enum.Parse<LutInputEncoding>(look.Input) },
                    RenderWorkflowMode.CinemaDi, CinemaBranch, HdrEnabled) : LutAvailability.Ready;
            if (IsFilmPrint && _cinemaDiSettings.ExternalContract is { } print &&
                (HdrEnabled || print.Output != "Rec2020Pq" || print.DeriveSdr)) state = LutAvailability.Ready;
        }
        if (!_dropInCategories.TryGetValue(path, out var folder))
            return new(path, index, probe.Title, state, "__external__", Loc.T("外部文件"));
        return folder.Length == 0
            ? new(path, index, probe.Title, state, "__root__", Loc.T("我的 LUT"))
            : new(path, index, probe.Title, state, "folder:" + folder, folder);
    }

    public string LutTargetFrameLabel => CurrentFrame is { } frame ? Loc.F($"#{Frames.IndexOf(frame) + 1} · 仅本帧") : "";
    public string LutAcceptedInputBadge => IsFilmPrint ? Loc.T("输入：Cineon 全范围")
        : HdrEnabled ? Loc.T("输入：Rec.2020 PQ") : Loc.T("输入：Rec.709 γ2.4 / sRGB");

    public void ImportDroppedLut(string path)
    {
        if (IsCinemaDiWorkflow) SelectStock(path, CurrentFrame?.FrameId, creative: !IsFilmPrint);
    }

    internal void ImportDroppedLuts(string[] paths, bool mixed)
    {
        if (IsCinemaDiWorkflow && paths.Length == 1 && !mixed)
        {
            ImportDroppedLut(paths[0]);
            return;
        }
        int imported = 0;
        string? error = null;
        foreach (string path in paths)
        {
            try
            {
                var probe = PrintLutMetadata.Read(path);
                if (probe.Status != LutProbeStatus.Valid)
                {
                    error = probe.ErrorMessage ?? Path.GetFileName(path);
                    continue;
                }
                PrintLuts.PlaceLutInCategory(LutFolderPath, path, "", copy: true);
                imported++;
            }
            catch (Exception ex) { error = ex.Message; }
        }
        RefreshPrintLuts();
        StatusText = Loc.F($"已将 {imported} 个 .cube 加入用户 LUT 库。") + (error == null ? "" : " " + error);
    }

    public void RelinkCinemaLut(string oldPath, string newPath)
    {
        if (string.IsNullOrWhiteSpace(oldPath) || PrintLuts.IsBuiltin(oldPath)) return;
        bool Matches(string path) => string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase);
        try
        {
            var lut = PrintLuts.ReadDetached(newPath);
            if (lut.ImportError is { } error) throw new InvalidDataException(error);
            foreach (var settings in Frames.Select(f => f.Params.CinemaDiSettings).Append(_cinemaDiSettings))
            {
                if (Matches(settings.DigitalCreativeLut)) settings.DigitalCreativeContract?.Verify(lut, newPath);
                if (Matches(settings.PrintLut)) settings.ExternalContract?.Verify(lut, newPath, settings.PrintLutOutput);
            }
            PrintLuts.PublishImport(newPath, lut);
            UpdateLutReferences(path => Matches(path) ? newPath : path);
            RefreshPrintLuts();
            ScheduleRender(singleFrameEdit: true);
            RestartThumbnails();
        }
        catch (Exception ex) { StatusText = Loc.F($"无法载入 LUT：{ex.Message}"); }
    }

    private string _selectedLutCategoryKey = "";
    public string SelectedLutCategoryKey
    {
        get => _selectedLutCategoryKey;
        set
        {
            if (SetProperty(ref _selectedLutCategoryKey, value ?? ""))
                OnPropertyChanged(nameof(CopyImportedLutLabel));
        }
    }

    private string _lutSearchQuery = "";
    public bool HasLutSearchQuery => !string.IsNullOrWhiteSpace(LutSearchQuery);
    public string LutSearchQuery
    {
        get => _lutSearchQuery;
        set
        {
            if (SetProperty(ref _lutSearchQuery, value ?? "")) OnPropertyChanged(nameof(HasLutSearchQuery));
        }
    }

    internal IReadOnlyList<LutCategoryChip> LutCategories
    {
        get
        {
            var stocks = CinemaStocks.Where(s => s.CategoryKey != "__none__").ToArray();
            var chips = new List<LutCategoryChip> { new("", Loc.T("全部"), stocks.Length) };
            var categories = stocks.GroupBy(s => s.CategoryKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new LutCategoryChip(g.Key, g.First().CategoryLabel, g.Count()),
                    StringComparer.OrdinalIgnoreCase);
            foreach (string folder in _dropInFolders)
                categories.TryAdd("folder:" + folder, new("folder:" + folder, folder, 0));
            chips.AddRange(categories.Values
                .OrderBy(c => c.Key switch
                {
                    "__builtin_modern__" => 0, "__builtin_historical__" => 1,
                    "__root__" => 2, "__external__" => 4, _ => 3
                })
                .ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase));
            return chips;
        }
    }

    public bool ShowLutCategories => IsCinemaDiWorkflow && ShowStockCards;

    internal bool MatchesLutCategory(CinemaStock stock) => stock.CategoryKey == "__none__"
        || (SelectedLutCategoryKey.Length == 0
            || string.Equals(stock.CategoryKey, SelectedLutCategoryKey, StringComparison.OrdinalIgnoreCase))
        && (string.IsNullOrWhiteSpace(LutSearchQuery)
            || stock.Name.Contains(LutSearchQuery.Trim(), StringComparison.OrdinalIgnoreCase)
            || stock.CategoryLabel.Contains(LutSearchQuery.Trim(), StringComparison.OrdinalIgnoreCase));

    private void NotifyLutCategories()
    {
        ValidateSelectedLutCategory();
        OnPropertyChanged(nameof(CinemaStocks));
        OnPropertyChanged(nameof(LutCategories));
        OnPropertyChanged(nameof(ShowLutCategories));
        OnPropertyChanged(nameof(SelectedLutCategoryKey));
        OnPropertyChanged(nameof(UserLutFolders));
    }

    private void ValidateSelectedLutCategory()
    {
        if (SelectedLutCategoryKey.Length == 0) return;
        if (!LutCategories.Any(c => string.Equals(c.Key, SelectedLutCategoryKey, StringComparison.OrdinalIgnoreCase)))
            SelectedLutCategoryKey = "";
    }

    private void RevealPickedLutCategory(string path)
    {
        if (SelectedLutCategoryKey.Length != 0 && CinemaStocks.Any(s => s.Path == path
            && s.CategoryKey != "__none__"
            && !string.Equals(s.CategoryKey, SelectedLutCategoryKey, StringComparison.OrdinalIgnoreCase)))
            SelectedLutCategoryKey = "";
    }

    public IReadOnlyList<string> UserLutFolders => _dropInFolders;

    public string ResolveLutFolderDirectory(string categoryKey) => PrintLuts.ResolveCategoryDirectory(
        LutFolderPath, categoryKey.StartsWith("folder:", StringComparison.Ordinal) ? categoryKey[7..] : "");

    private bool IsPathUnderLutFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || PrintLuts.IsBuiltin(path)) return false;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LutFolderPath)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public bool CreateLutFolder(string name)
    {
        try
        {
            string created = PrintLuts.CreateCategoryFolder(LutFolderPath, name);
            RefreshPrintLuts(LutFolderPath);
            SelectedLutCategoryKey = "folder:" + created;
            StatusText = Loc.F($"已创建 LUT 文件夹：{created}");
            return true;
        }
        catch (Exception ex) { StatusText = ex.Message; return false; }
    }

    public bool RenameLutFolder(string oldCategory, string newName)
    {
        try
        {
            var renamed = PrintLuts.RenameCategoryFolder(LutFolderPath, oldCategory, newName);
            string prefix = renamed.OldDir + Path.DirectorySeparatorChar;
            UpdateLutReferences(path => !PrintLuts.IsBuiltin(path)
                && Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(renamed.NewDir, Path.GetRelativePath(renamed.OldDir, Path.GetFullPath(path))) : path);
            RefreshPrintLuts(LutFolderPath);
            SelectedLutCategoryKey = "folder:" + renamed.NewCategory;
            StatusText = Loc.F($"已重命名 LUT 文件夹：{renamed.NewCategory}");
            return true;
        }
        catch (Exception ex) { StatusText = ex.Message; return false; }
    }

    public bool DeleteEmptyLutFolder(string category)
    {
        try
        {
            PrintLuts.DeleteEmptyCategoryFolder(LutFolderPath, category);
            if (string.Equals(SelectedLutCategoryKey, "folder:" + category, StringComparison.OrdinalIgnoreCase))
                SelectedLutCategoryKey = "";
            RefreshPrintLuts(LutFolderPath);
            StatusText = Loc.F($"已删除空文件夹：{category}");
            return true;
        }
        catch (Exception ex) { StatusText = ex.Message; return false; }
    }

    public bool MoveOrCopyLutToCategory(string sourcePath, string targetCategory, bool copy)
    {
        try
        {
            string dest = PrintLuts.PlaceLutInCategory(LutFolderPath, sourcePath, targetCategory, copy);
            if (!copy)
            {
                string source = Path.GetFullPath(sourcePath);
                UpdateLutReferences(path => !PrintLuts.IsBuiltin(path)
                    && string.Equals(Path.GetFullPath(path), source, StringComparison.OrdinalIgnoreCase) ? dest : path);
            }
            RefreshPrintLuts(LutFolderPath);
            StatusText = copy ? Loc.F($"已复制 LUT：{dest}") : Loc.F($"已移动 LUT：{dest}");
            return true;
        }
        catch (Exception ex) { StatusText = ex.Message; return false; }
    }

    private void UpdateLutReferences(Func<string, string> relocate)
    {
        string Map(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            try { return relocate(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
        }

        bool changed = false;
        foreach (var frame in Frames)
        {
            var cinema = frame.Params.CinemaDiSettings;
            string print = Map(cinema.PrintLut);
            string creative = Map(cinema.DigitalCreativeLut);
            if (cinema.PrintLut == print && cinema.DigitalCreativeLut == creative) continue;
            cinema.PrintLut = print;
            cinema.DigitalCreativeLut = creative;
            frame.RefreshText();
            changed = true;
        }
        _storedPrintLut = Map(_storedPrintLut);
        _cinemaDiSettings.PrintLut = Map(_cinemaDiSettings.PrintLut);
        _cinemaDiSettings.DigitalCreativeLut = Map(_cinemaDiSettings.DigitalCreativeLut);
        if (_lutDraft is { } draft)
        {
            string path = Map(draft.Path);
            if (path != draft.Path) _lutDraft = draft with { Path = path, Lut = PrintLuts.ReadDetached(path) };
        }
        if (changed) MarkEdit();
        NotifyProjectDependencies();
    }

    internal bool HasModifiedCinemaImaging => IsFilmPrint
        ? !string.IsNullOrEmpty(ActiveCinemaLut)
        : _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.ClassicV1 || IsAces2CinemaReference ||
          (HasCreativeLook && !CreativeBypassed && DigitalCreativeLutStrength > 0);

    internal string ActiveCinemaLut => IsFilmPrint ? _storedPrintLut : _cinemaDiSettings.DigitalCreativeLut;

    internal void SelectCinemaCard(CinemaStock stock)
    {
        if (!stock.Availability.IsAvailable || !IsCinemaDiWorkflow) return;
        // A previously applied HDR stock can need SDR consent even when its index is unchanged.
        if (IsFilmPrint && stock.Availability.RequiresDerivedSdr)
            SelectStock(stock.Path, CurrentFrame?.FrameId);
        else if (IsFilmPrint) PrintLutIndex = stock.PickerIndex;
        else if (stock.Path.Length != 0) SelectStock(stock.Path, CurrentFrame?.FrameId, creative: true);
        else if (HasCreativeLook) ChangeCinemaBranch(CinemaDiRenderBranch.DigitalCinema, "");
    }

    public bool HasCreativeLook => IsCinemaDiWorkflow && !IsFilmPrint && _cinemaDiSettings.DigitalCreativeContract != null;
    public bool CreativeBypassed => _cinemaDiSettings.DigitalCreativeContract?.AppliesTo(HdrEnabled) == false;
    public bool ShowCreativeStrengthBar => HasCreativeLook;
    public bool ShowCreativeStrength => HasCreativeLook && !CreativeBypassed;
    public double DigitalCreativeLutStrength
    {
        get => _cinemaDiSettings.DigitalCreativeLutStrength;
        set
        {
            if (!HasCreativeLook || !double.IsFinite(value) || DigitalCreativeLutStrength == value) return;
            _cinemaDiSettings.DigitalCreativeLutStrength = Math.Clamp(value, 0, 1);
            OnPropertyChanged();
            OnPropertyChanged(nameof(DiSignalStatusText));
            ScheduleRender(singleFrameEdit: true);
        }
    }

    private void NotifyCreativeLook()
    {
        OnPropertyChanged(nameof(LutAcceptedInputBadge));
        OnPropertyChanged(nameof(HasCreativeLook));
        OnPropertyChanged(nameof(CreativeBypassed));
        OnPropertyChanged(nameof(ShowCreativeStrengthBar));
        OnPropertyChanged(nameof(ShowCreativeStrength));
        OnPropertyChanged(nameof(DigitalCreativeLutStrength));
        OnPropertyChanged(nameof(DiSignalStatusText));
        NotifyLutCategories();
    }

    public string ImagingStatus
    {
        get
        {
            string engine = _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1 ? "ACES 2" : Loc.T("Classic（旧版）");
            if (!IsFilmPrint && !HasCreativeLook) return engine;
            if (!IsFilmPrint && CreativeBypassed) return engine + " · " + Loc.T("LUT 不适用于当前模式");
            if (ActiveCinemaLut.Length == 0) return Loc.T("拷贝片不可用，请重新链接。");
            var probe = PrintLutMetadata.Read(ActiveCinemaLut);
            bool current = IsFilmPrint
                ? PrintLuts.IsCurrent(ActiveCinemaLut) && PrintLuts.Resolve(ActiveCinemaLut) is { } stock
                    && (_cinemaDiSettings.ExternalContract is not { } print || stock.FileSha256 == print.FileSha256)
                : PrintLuts.IsCreativeCurrent(ActiveCinemaLut, _cinemaDiSettings.DigitalCreativeContract);
            if (probe.Status != LutProbeStatus.Valid || !current)
                return Loc.T("LUT 不可用，请重新链接。");
            if (!IsFilmPrint) return engine + " · " + (DigitalCreativeLutStrength == 0 ? Loc.T("已旁路") : probe.Title);
            string name = HasPrintLut ? PrintLutNames[PrintLutIndex] : probe.Title;
            return name.StartsWith("Rec709 ", StringComparison.Ordinal) ? name[7..] : name;
        }
    }

    internal Bitmap?[] CinemaLutPreviews => _cinemaGallery.Previews;
    internal Bitmap?[] CinemaNodePreviews => _cinemaNodePreviews.Previews;
    internal bool IsCinemaStockGalleryVisible => _cinemaGallery.IsVisible;

    internal void SetCinemaNodePreviewsVisible(bool visible)
    {
        if (_cinemaNodePreviews.IsVisible == visible) return;
        _cinemaNodePreviews.SetVisible(visible);
        if (visible) ScheduleCinemaNodePreviews();
    }

    internal Task EnsureCinemaNodePreviewsForTestAsync()
    {
        ScheduleCinemaNodePreviews();
        return _cinemaNodePreviews.EnsureForTestAsync();
    }

    private void ScheduleCinemaNodePreviews()
    {
        if (_disposed || !IsCinemaDiWorkflow || !IsDevelopOpen || !HasImage ||
            CurrentFrame is null || _previewWorking is not { } source)
        {
            _cinemaNodePreviews.Clear();
            return;
        }

        if (!_cinemaNodePreviews.IsVisible || !_paramsLoaded || _interacting || _suppressRender) return;
        _cinemaNodePreviews.Schedule(source, CurrentFrame, ForPreview(BuildParams()), PreviewBypass, _colorPipelineVersion);
    }

    internal void SetCinemaStockGalleryVisible(bool visible)
    {
        if (IsCinemaStockGalleryVisible == visible) return;
        _cinemaGallery.SetVisible(visible);
        if (visible) ScheduleGallery();
    }

    private void PauseGallery() => _cinemaGallery.Pause();
    private void ClearGallery() => _cinemaGallery.Clear();

    internal Task EnsureCinemaLutPreviewsForTestAsync()
    {
        ScheduleGallery();
        return _cinemaGallery.EnsureForTestAsync();
    }

    private void ScheduleGallery()
    {
        if (_disposed || !IsCinemaDiWorkflow || !IsDevelopOpen || !HasImage ||
            _previewWorking is not { } source || _printLutPaths.Count < 2)
        {
            ClearGallery();
            return;
        }

        if (!IsCinemaStockGalleryVisible || _interacting || _suppressRender) return;

        // Keep the light grade, but compare stocks before any output trim or monitoring taps.
        var p = new CinemaDiBypassState(PreviewBypass.Lights, true).ApplyPreviewBypass(ForPreview(BuildParams()));
        _cinemaGallery.Schedule(source, CurrentFrame, p, _colorPipelineVersion, CinemaStocks);
        _galleryTask = _cinemaGallery.CurrentTask;
    }

    internal static RenderedFrame RenderStock(PreparedFilmFrame film, FrameParams grade,
        ColorPipelineVersion version, IColorManagementEngine cmm) =>
        CinemaGalleryCoordinator.RenderStock(film, grade, version, cmm);

    private int _selectedDiNode = 1;
    private bool _skipLights, _skipTrim, _skipAll;
    public int SelectedDiNode { get => _selectedDiNode; set => SetProperty(ref _selectedDiNode, Math.Clamp(value, 0, 3)); }
    internal CinemaDiBypassState DiStages => new(
        PrintExposureEv != 0 || PrintContrast != 0 || PrinterLightR != 0 || PrinterLightG != 0 || PrinterLightB != 0,
        Black != 0 || Shadows != 0 || Highlights != 0 || White != 0 || Saturation != 0 || HasDiCurveEdits
        || (!Monochrome && HasDiColorBalance));
    public bool CanBypassDiNode(DiNodeId node) => IsCinemaDiWorkflow && !IsFilmCalibrationOpen &&
        node <= DiMonitorNode && DiStages.IsStageBypassEligible(node, ObservationMode);
    public bool CanBypassAll => CanBypassDiNode(DiNodeId.PrinterLights) || CanBypassDiNode(DiNodeId.OutputTrim);
    public bool DiBypassNode01 { get => _skipLights; set => SetBypass(ref _skipLights, value && CanBypassDiNode(DiNodeId.PrinterLights)); }
    public bool DiBypassNode03 { get => _skipTrim; set => SetBypass(ref _skipTrim, value && CanBypassDiNode(DiNodeId.OutputTrim)); }
    public bool DiBypassAll { get => _skipAll; set => SetBypass(ref _skipAll, value && CanBypassAll); }

    internal CinemaDiBypassState PreviewBypass => new(
        (_skipAll || _skipLights) && CanBypassDiNode(DiNodeId.PrinterLights),
        (_skipAll || _skipTrim) && CanBypassDiNode(DiNodeId.OutputTrim));

    internal string DiCalibrationStatus => ActiveFilmSystemProfile != null ? Loc.T("已定 · 色卡已启用")
        : HasAnalyzedCalibration ? Loc.T("片基已定 · 已锁定") : Loc.T("底片校准 · 已锁定");

    internal string DiLightsStatus
    {
        get
        {
            var parts = new List<string>(3);
            if (PrintExposureEv != 0) parts.Add($"EV {PrintExposureEv:+0.00;-0.00;0}");
            if (PrinterLightR != 0 || PrinterLightG != 0 || PrinterLightB != 0)
                parts.Add($"{PrinterLightR:0.##}/{PrinterLightG:0.##}/{PrinterLightB:0.##}");
            if (PrintContrast != 0) parts.Add($"{Loc.T("反差")} {PrintContrast:+0.00;-0.00;0}");
            return string.Join(" · ", parts);
        }
    }

    internal string DiTrimStatus
    {
        get
        {
            var parts = new List<string>(4);
            if (Black != 0 || Shadows != 0 || Highlights != 0 || White != 0) parts.Add(Loc.T("光影"));
            if (HasDiCurveEdits) parts.Add(Loc.T("曲线"));
            if (!Monochrome && HasDiColorBalance) parts.Add(Loc.T("色彩平衡"));
            if (Saturation != 0) parts.Add($"{Loc.T("饱和")} {Saturation:+0.00;-0.00;0}");
            return string.Join(" · ", parts);
        }
    }

    public string DiSignalStatusText => ObservationMode switch
    {
        PreviewObservationMode.Negative => Loc.T("负片监看未经过"),
        PreviewObservationMode.BeforeEdits => Loc.T("调整前"),
        PreviewObservationMode.CineonLog when DiMonitorNode == DiNodeId.FilmCal => Loc.T("01 底片校准后 · 原始 Cineon 灰片"),
        PreviewObservationMode.CineonLog when DiMonitorNode == DiNodeId.PrinterLights => Loc.T("02 配光后 · Cineon 灰片")
            + (PreviewBypass.Lights ? " · " + Loc.T("已旁路") : ""),
        PreviewObservationMode.CineonLog => Loc.T("原始 Cineon 灰片"),
        _ when DiMonitorNode == DiNodeId.PrintFilm => Loc.T("03 成像后 · 不含输出微调"),
        _ => (IsFilmPrint && HasPrintLut ? PrintLutNames[PrintLutIndex] : Loc.T("现代数字电影"))
            + (IsFilmPrint ? " · " + (PrintStockCatalog.Find(_storedPrintLut) != null ? Loc.T("配对 HDR")
                : _printLutOutput == LutOutputEncoding.Rec2020Pq ? (HdrEnabled ? Loc.T("原生 HDR")
                    : _cinemaDiSettings.ExternalContract?.DeriveSdr == true ? Loc.T("派生 SDR") : Loc.T("旧版 SDR 替代"))
                : HdrEnabled ? Loc.T("SDR 印片 + HDR 肩部") : "SDR")
                : _cinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1 ? " · ACES 2" : "")
            + (DiStages.Lights && !PreviewBypass.Lights ? " · " + Loc.T("配光") : "")
            + (DiStages.Trim && !PreviewBypass.Trim ? " · " + Loc.T("输出微调") : "")
            + (PreviewBypass != default ? " · " + Loc.T("已旁路") : "")
    };

    public void ToggleDiBypass(int node)
    {
        if (_skipAll || !CanBypassDiNode((DiNodeId)node)) return;
        switch (node)
        {
            case 1: DiBypassNode01 = !_skipLights; break;
            case 3: DiBypassNode03 = !_skipTrim; break;
        }
    }

    private void SetBypass(ref bool field, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (!SetProperty(ref field, value, name)) return;
        OnPropertyChanged(nameof(DiSignalStatusText));
        ScheduleRender(markEdit: false);
    }

    private void TrackDiSignal(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CurrentFramePosition) or nameof(CurrentFrame))
            OnPropertyChanged(nameof(LutTargetFrameLabel));
        if (e.PropertyName is nameof(DiSignalStatusText) or nameof(CinemaStocks) or nameof(DigitalCreativeLutStrength))
            OnPropertyChanged(nameof(ImagingStatus));
        if (e.PropertyName is nameof(IsCinemaDiWorkflow) or nameof(IsDevelopOpen) or nameof(HasImage)
            or nameof(PreviewImage) or nameof(PrintLutIndex) or nameof(PrintLutOutputIndex) or nameof(CinemaStocks)) ScheduleGallery();
        if (e.PropertyName is nameof(IsCinemaDiWorkflow) or nameof(IsDevelopOpen) or nameof(HasImage)
            or nameof(PreviewImage) or nameof(PrintLutIndex) or nameof(PrintLutOutputIndex) or nameof(Aces2Reference)
            or nameof(DiSignalStatusText)) ScheduleCinemaNodePreviews();
        if (e.PropertyName == nameof(CurrentFrame)) ClearGallery();
        bool reset = e.PropertyName is nameof(CurrentFrame) or nameof(RenderWorkflow) or nameof(ActiveWorkbenchView);
        if (reset || e.PropertyName == nameof(HasImage)) NotifyDiMonitor();
        if (!reset && e.PropertyName is not (nameof(ObservationMode) or nameof(DiMonitorNode)
            or nameof(ActiveFilmSystemProfile) or nameof(HasAnalyzedCalibration) or nameof(CalibrationRevision)
            or nameof(HasNonNeutralDiPrintGrade)
            or nameof(HasPrintLut) or nameof(PrintLutIndex) or nameof(Black) or nameof(Shadows)
            or nameof(Highlights) or nameof(White) or nameof(Saturation) or nameof(HasDiCurveEdits)
            or nameof(HasDiColorBalance) or nameof(Monochrome))) return;
        // These changes already request a render. Never schedule another from a partial frame load.
        // A cut suspends downstream bypass controls without forgetting the user's switches.
        bool clear = reset || ObservationMode is PreviewObservationMode.Negative or PreviewObservationMode.BeforeEdits;
        if (clear || !DiStages.Lights) SetProperty(ref _skipLights, false, nameof(DiBypassNode01));
        if (clear || !DiStages.Trim) SetProperty(ref _skipTrim, false, nameof(DiBypassNode03));
        if (clear || !CanBypassAll && e.PropertyName is not (nameof(DiMonitorNode) or nameof(ObservationMode)))
            SetProperty(ref _skipAll, false, nameof(DiBypassAll));
        OnPropertyChanged(nameof(CanBypassAll));
        OnPropertyChanged(nameof(DiSignalStatusText));
    }
}
