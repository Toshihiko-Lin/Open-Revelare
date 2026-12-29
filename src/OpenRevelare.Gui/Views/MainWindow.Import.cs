using Avalonia.Input;
using Avalonia.Platform.Storage;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;

namespace OpenRevelare.Gui.Views;

public partial class MainWindow
{
    internal void RollbackCapture(Models.ImportConfig config)
    {
        if (config.CaptureWorkflow is not { } run || ReferenceEquals(Vm?.ActiveCaptureWorkflow, run)) return;
        CaptureWorkflow.CleanupRun(run);
        config.CaptureWorkflow = null;
        config.Paths.Clear();
        config.Paths.AddRange(run.Sources.Select(s => s.OriginalPath));
    }

    internal async Task<bool> PrepareCaptureWorkflowAsync(Models.ImportConfig config)
    {
        if (Vm is not { } vm || config.CaptureProfile is not { } profile) return true;
        var engine = vm.PresentationColorManagement;
        vm.IsBusy = true;
        vm.StatusText = Loc.T("正在准备采集校准输入…");
        try
        {
            string directory = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(config.Paths[0]))!, "OpenRevelare-capture");
            var run = await Task.Run(() => CaptureWorkflow.Prepare(profile, config.CaptureMode,
                config.Paths, directory, engine, (done, count) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    vm.StatusText = Loc.F($"正在准备采集校准输入：{done}/{count}")), isPositiveFilm: config.IsPositiveFilm));
            config.CaptureWorkflow = run;
            if (run.Mode is CaptureWorkflowMode.CameraTransmission or CaptureWorkflowMode.ScannerInputIcc)
            {
                config.Paths.Clear(); config.Paths.AddRange(run.Sources.Select(s => s.WorkingPath));
                config.TiffInputAssumption = TiffInputAssumption.Linear;
                // The open gate owns spatial correction. Neither active mode can use raw-domain optics.
                config.LccEnabled = false;
                config.LccPath = null;
                config.PathA = false;
                config.CalDir = null;
                config.CalRgbPaths = null;
            }
            return true;
        }
        catch (Exception ex)
        {
            RollbackCapture(config);
            await new InfoDialog(Loc.T("采集校准准备失败"), ex.Message).ShowDialog(this);
            return false;
        }
        finally { vm.IsBusy = false; vm.StatusText = ""; }
    }

    private readonly ImportWorkflow _importWorkflow = new();

    private void SetUpDropImport()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            bool accept = _importWorkflow.CanAcceptDrop(
                Vm is { HasLongTask: false } && !_exitSave.IsClosePending, e.Data.Contains(DataFormats.Files));
            e.DragEffects = accept ? DragDropEffects.Copy : DragDropEffects.None;
            DropNotice.IsVisible = accept;
            e.Handled = true;
        }, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropNotice.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnFilesDropped, handledEventsToo: true);
    }

    private async void OnFilesDropped(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        DropNotice.IsVisible = false;
        if (Vm is not { } vm || !_importWorkflow.CanAcceptDrop(
                !vm.HasLongTask && !_exitSave.IsClosePending, e.Data.Contains(DataFormats.Files))) return;
        var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
        var (luts, others) = ImportFiles.PartitionLuts(paths);
        if (luts.Length > 0) vm.ImportDroppedLuts(luts, others.Length > 0);
        if (others.Length == 0) return;
        await _importWorkflow.HandleDropAsync<Models.ImportConfig>(
            others,
            () => !vm.HasLongTask && !_exitSave.IsClosePending,
            rawPaths => Task.Run(() => ImportFiles.Collect(rawPaths)),
            () => new InfoDialog(Loc.T("打开工程"), Loc.T("请单独拖入一个工程；图像可另行加入卷。"))
                .ShowDialog(this),
            async project =>
            {
                await vm.OpenProjectAsync(project);
                vm.EnterDevelop();
            },
            rejected => new InfoDialog(Loc.T("部分文件未加入"),
                Loc.T("支持 RAW、TIFF、8 位 JPEG / BMP / PNG、工程，或包含图像的文件夹。")
                + "\n\n" + string.Join("\n", rejected.Select(System.IO.Path.GetFileName)))
                .ShowDialog(this),
            async images =>
            {
                var dialog = new ImportDialog(images, canAddToCurrent: vm.HasImage);
                bool accepted = await dialog.ShowDialog<bool>(this);
                return new(accepted, dialog.AddToCurrent, dialog.Result);
            },
            async config =>
            {
                if (!await StripWorkflowCoordinator.PrepareImportAsync(this, vm, config, append: true)) return;
                try { await vm.AddImagesAsync(config.Paths, config.AppendSplitMargin); }
                finally { vm.SetSplitPlans(Array.Empty<(string, IReadOnlyList<OpenRevelare.Core.SplitFrameSpec>)>()); }
            },
            ImportConfigurationAsync,
            ex => vm.StatusText = Loc.T("导入失败：") + ex.Message,
            () => new InfoDialog(Loc.T("未找到可导入图像"), Loc.T("拖入的位置未发现支持的图像或工程文件（支持 RAW、TIFF、8 位 JPEG / BMP / PNG 或工程）。")).ShowDialog(this));
    }
}
