using CommunityToolkit.Mvvm.ComponentModel;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.ViewModels;

public partial class MainViewModel
{
    private bool _declaredPathA;
    [ObservableProperty] private ProjectSaveState _saveState;
    public bool HasSaveStatus => SaveState != ProjectSaveState.None;
    public bool SaveNeedsAttention => SaveState == ProjectSaveState.Failed;

    public string SaveStatusText => SaveState switch
    {
        ProjectSaveState.Pending => Loc.T("待保存"),
        ProjectSaveState.Saving => Loc.T("保存中 …"),
        ProjectSaveState.Saved => Loc.T("已保存"),
        ProjectSaveState.Failed => Loc.T("保存失败 · 点击重试"),
        _ => "",
    };
    public string SaveStatusDetail => string.Join("\n", new[]
    {
        _roll?.ProjectPath ?? "",
        _projectSession.LastSaved is { } time ? Loc.F($"最后保存：{time:HH:mm:ss}") : "",
        _projectSession.SaveError,
    }.Where(s => s.Length > 0));

    private void OnProjectSaveStateChanged()
    {
        SaveState = _projectSession.SaveState;
        OnPropertyChanged(nameof(HasSaveStatus));
        OnPropertyChanged(nameof(SaveNeedsAttention));
        OnPropertyChanged(nameof(SaveStatusText));
        OnPropertyChanged(nameof(SaveStatusDetail));
        OnPropertyChanged(nameof(HasTaskCenterContent));
        OnPropertyChanged(nameof(TaskCenterSummary));
    }

    public string ProjectDependencyWarning => DependencyWarning(Frames, null);

    private string DependencyWarning(IReadOnlyList<RollFrame> targets, ExportDeliveryIntent? intent)
    {
        var missing = new List<string>();
        int absent = targets.Select(f => f.Path).Distinct().Count(p => !File.Exists(p));
        if (absent > 0) missing.Add(Loc.F($"{absent} 个原片不可用"));
        if (_declaredPathA && (_decoupleMatrix is null || !CalibrationSources.IsCurrent(_decoupleMatrix)
            || _calRgbPaths is not { Length: 3 } || _calRgbPaths.Any(p => !File.Exists(p))))
            missing.Add(Loc.T("Path A 校正参考不可用"));
        if (LccEnabled && (!LccAvailable || !File.Exists(_lccSourcePath) || !CalibrationSources.IsCurrent(_lccFlatField)))
            missing.Add(Loc.T("已启用的 LCC 平场参考不可用"));
        foreach (var p in targets.Select(f => f.Params).Where(p => intent is { } delivery
            ? ExportDependencyCheck.RequiresPrintLut(p, _colorPipelineVersion, delivery)
            : p.AllowsPrintLut(_colorPipelineVersion)).DistinctBy(p => (p.PrintLut, p.CinemaDiSettings.ExternalContract)))
        {
            if (string.IsNullOrWhiteSpace(p.PrintLut))
            {
                if (_colorPipelineVersion == ColorPipelineVersion.DiV3) missing.Add(Loc.T("拷贝片不可用，请重新链接。"));
                continue;
            }
            if (!PrintLuts.IsCurrent(p.PrintLut) || (p.CinemaDiSettings.ExternalContract is { } contract &&
                PrintLuts.Resolve(p.PrintLut)?.FileSha256 != contract.FileSha256))
                missing.Add(Loc.T("LUT 不可用：") + Path.GetFileName(p.PrintLut));
        }
        if (intent is null or ExportDeliveryIntent.Finished)
        {
            foreach (var di in targets.Select(f => f.Params).Where(p => p.UsesCreativeLut(_colorPipelineVersion))
                .Select(p => p.CinemaDiSettings).DistinctBy(d => (d.DigitalCreativeLut, d.DigitalCreativeContract)))
            {
                if (!PrintLuts.IsCreativeCurrent(di.DigitalCreativeLut, di.DigitalCreativeContract))
                    missing.Add(Loc.T("LUT 不可用：") + Path.GetFileName(di.DigitalCreativeLut));
            }
        }
        return string.Join("；", missing);
    }
    public bool HasProjectDependencyWarning => ProjectDependencyWarning.Length > 0;
    public bool CanRestoreProjectReferences => HasProjectDependencyWarning && !HasLongTask;
    public bool CanInspectProjectDependencies => Frames.Count > 0 && !HasLongTask;

    public async Task<string?> ArchiveProjectAsync(string destination)
    {
        if (!CanInspectProjectDependencies || IsBusy) return null;
        CommitLiveParams(CurrentFrame);
        NotifyProjectDependencies();
        if (HasProjectDependencyWarning)
        {
            StatusText = Loc.T("归档前请恢复工程参考：") + ProjectDependencyWarning;
            return null;
        }
        Project.Data snapshot = BuildProjectData();
        if (!TryBeginLongTask(Loc.T("正在归档工程 …"), out var owner)) return null;
        try
        {
            var progress = new Progress<ProjectArchive.Progress>(p =>
            {
                if (ReferenceEquals(_longTaskCts, owner)) ReportLongTask(
                    Loc.F($"归档：{p.CompletedFiles}/{p.TotalFiles} 个文件 · {p.CopiedBytes / 1048576:N0}/{p.TotalBytes / 1048576:N0} MB"));
            });
            string result = await Task.Run(() => ProjectArchive.CreateAsync(snapshot, destination, progress, owner.Token));
            StatusText = Loc.T("工程已归档：") + result;
            return result;
        }
        catch (OperationCanceledException) { StatusText = Loc.T("归档已取消，未发布归档目录。"); return null; }
        catch (Exception ex) { StatusText = Loc.T("工程归档失败：") + ex.Message; return null; }
        finally { EndLongTask(owner); }
    }

    public Task<IReadOnlyList<ProjectDependencies.Entry>> InspectProjectDependenciesAsync()
    {
        Project.Data data = BuildProjectData();
        return Task.Run(() => ProjectDependencies.Inspect(data));
    }

    private void NotifyProjectDependencies()
    {
        OnPropertyChanged(nameof(ProjectDependencyWarning));
        OnPropertyChanged(nameof(HasProjectDependencyWarning));
        OnPropertyChanged(nameof(CanRestoreProjectReferences));
        OnPropertyChanged(nameof(CanInspectProjectDependencies));
    }

    private void RememberSourceFingerprints(Project.Data data)
    {
        if (data.LoadedFormatVersion == 7) _loadedFormatVersion = 7;
        var fingerprints = data.Frames.GroupBy(f => f.SourcePath).ToDictionary(g => g.Key, g => g.First().SourceFingerprint);
        foreach (var frame in Frames)
            if (fingerprints.TryGetValue(frame.Path, out string? fingerprint) && fingerprint is not null)
                frame.SourceFingerprint = fingerprint;
    }

    internal bool CanExportTargets(IReadOnlyList<RollFrame> targets, ExportDeliveryIntent intent, out string warning)
    {
        warning = DependencyWarning(targets, intent);
        return warning.Length == 0;
    }

    private bool CanExportProject()
    {
        CommitLiveParams(CurrentFrame);
        NotifyProjectDependencies();
        if (!HasProjectDependencyWarning) return true;
        StatusText = Loc.T("导出前请恢复工程参考：") + ProjectDependencyWarning;
        return false;
    }

    private bool CanExportProject(IReadOnlyList<RollFrame> targets, ExportOptions opt)
    {
        CommitLiveParams(CurrentFrame);
        if (targets.Count == 0) return false;
        var intent = opt.ResolveIntent(_colorPipelineVersion, targets[0].Params);
        if (CanExportTargets(targets, intent, out string warning)) return true;
        StatusText = Loc.T("导出前请恢复工程参考：") + warning;
        return false;
    }

    public async Task<bool> PrepareCloseAsync()
    {
        CancelRollAnalysis();
        _previewWarmup.Cancel();
        _thumbnails.CancelPasses();
        CancelLongTask();
        await WaitForLongTaskAsync();
        while (IsBusy) await Task.Delay(25);
        // FlushAsync serializes against the in-flight save. The window disables editing while
        // this runs, but a previously queued edit can still dirty the project during an await.
        return await _projectSession.FlushUntilProjectCleanAsync(FlushRollAsync);
    }

    public void ResumeAfterCancelledClose()
    {
        RestartThumbnails();
        StartRollWarmUp();
    }

    public async Task RestoreProjectReferencesAsync(string folder)
    {
        if (_roll is null) return;
        if (!TryBeginLongTask(Loc.T("正在恢复工程参考 …"), out var owner)) return;
        try
        {
            CancelRollAnalysis();
            if (!await FlushRollAsync()) return;
            var originalRoll = _roll;
            string projectPath = _roll.ProjectPath;
            Project.Data data = BuildProjectData();
            long revision = _projectSession.Revision;
            int restored = await ApproveRelinkAsync(data, folder) ? Project.Relink(data, folder) : 0;
            string? Restore(string? path, bool unavailable = false)
            {
                if (string.IsNullOrEmpty(path)) return path;
                // A folder selected for one missing resource may contain unrelated, same-named
                // copies of other references. Never replace a reference that is still usable.
                if (!unavailable && File.Exists(path)) return path;
                string candidate = Path.Combine(folder, Path.GetFileName(path));
                if (!File.Exists(candidate)) return path;
                restored++;
                return candidate;
            }
            data.Meta.LccPath = Restore(data.Meta.LccPath, unavailable: !LccAvailable || !CalibrationSources.IsCurrent(_lccFlatField));
            if (data.Meta.CalRgbPaths is { } rgb)
                foreach (string channel in rgb.Keys.ToArray())
                    rgb[channel] = Restore(rgb[channel], unavailable: _decoupleMatrix is null || !CalibrationSources.IsCurrent(_decoupleMatrix))!;
            if (data.Meta.SourcePath == "A" && data.Meta.CalRgbPaths is null)
            {
                try
                {
                    var (r, g, b) = await Task.Run(() => DecoupleCalibration.FindRgbCalFiles(folder));
                    data.Meta.CalSourcePath = folder;
                    data.Meta.CalRgbPaths = new() { ["R"] = r, ["G"] = g, ["B"] = b };
                    restored++;
                }
                catch (IOException) { /* no matching RGB set; retain the original declaration */ }
                catch (InvalidOperationException) { }
            }
            var recoveredLuts = new HashSet<string>();
            foreach (Project.Frame frame in data.Frames)
                if (!string.IsNullOrWhiteSpace(frame.Params.PrintLut) && !PrintLuts.IsBuiltin(frame.Params.PrintLut))
                {
                    string oldPath = frame.Params.PrintLut;
                    bool unavailable = !PrintLuts.IsCurrent(oldPath);
                    frame.Params.CinemaDiSettings.PrintLut = Restore(oldPath, unavailable) ?? "";
                    if (frame.Params.PrintLut.Length > 0 && File.Exists(frame.Params.PrintLut)
                        && (unavailable || frame.Params.PrintLut != oldPath)) recoveredLuts.Add(frame.Params.PrintLut);
                }
            foreach (var di in data.Frames.Select(f => f.Params.CinemaDiSettings))
            {
                string oldPath = di.DigitalCreativeLut;
                if (oldPath.Length == 0) continue;
                if (PrintLuts.IsCreativeCurrent(oldPath, di.DigitalCreativeContract)) continue;
                di.DigitalCreativeLut = Restore(oldPath, true) ?? "";
                if (File.Exists(di.DigitalCreativeLut)) recoveredLuts.Add(di.DigitalCreativeLut);
            }
            if (restored == 0) { StatusText = Loc.T("所选目录中没有找到可恢复的参考文件。"); return; }
            owner.Token.ThrowIfCancellationRequested();
            ReportLongTask(Loc.T("正在校验恢复的参考 …"));
            string? originalLccPath = _lccSourcePath;
            bool hadLcc = LccAvailable && CalibrationSources.IsCurrent(_lccFlatField);
            TiffInputAssumption inputAssumption = _tiffInputAssumption;
            await Task.Run(() =>
            {
                if (data.Meta.LccPath is { } lcc && (lcc != originalLccPath || !hadLcc) && File.Exists(lcc))
                    LoadLccField(lcc, data.ColorPipelineVersion, inputAssumption, data.Meta.InputType == "raw", data.Meta.CaptureWorkflow);
                foreach (string path in recoveredLuts)
                {
                    var lut = PrintLuts.ReadDetached(path);
                    foreach (var di in data.Frames.Select(f => f.Params.CinemaDiSettings).Where(d => d.DigitalCreativeLut == path))
                        di.DigitalCreativeContract?.Verify(lut, path);
                    foreach (var f in data.Frames.Where(f => f.Params.PrintLut == path))
                    {
                        var di = f.Params.CinemaDiSettings;
                        if (lut.InputEncoding != LutInputEncoding.Cineon)
                            throw new InvalidDataException(Loc.T("模拟拷贝片仅支持 Cineon 输入，请切至「现代数字电影」使用显示域 LUT。"));
                        di.ExternalContract?.Verify(lut, path, di.PrintLutOutput);
                    }
                }
            });
            owner.Token.ThrowIfCancellationRequested();
            if (_roll != originalRoll || _projectSession.Revision != revision)
            {
                StatusText = Loc.T("恢复期间工程已更改，保留最新编辑；请重新执行参考恢复。");
                return;
            }
            await _projectSession.SaveCheckedSnapshotAsync(projectPath, data, owner.Token);
            if (_roll != originalRoll)
            {
                StatusText = Loc.T("恢复期间工程已更改，保留最新编辑；请重新执行参考恢复。");
                return;
            }
            if (_projectSession.Revision != revision)
            {
                // A programmatic edit can still arrive even when the owning window is disabled.
                // Reassert the latest in-memory revision before returning, rather than loading the
                // earlier recovery snapshot over it or letting that snapshot win a writer race.
                MarkRollDirty();
                await FlushRollAsync();
                StatusText = Loc.T("恢复期间工程已更改，保留最新编辑；请重新执行参考恢复。");
                return;
            }
            foreach (string lut in recoveredLuts) PrintLuts.Forget(lut);
            await OpenProjectAsync(projectPath);
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested)
        { StatusText = Loc.T("参考恢复已取消，原工程保持不变。"); }
        catch (Exception ex) { StatusText = Loc.T("参考恢复失败：") + ex.Message; }
        finally { EndLongTask(owner); }
    }
}
