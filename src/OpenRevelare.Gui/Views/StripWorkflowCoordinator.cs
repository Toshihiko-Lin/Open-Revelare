using Avalonia.Controls;
using OpenRevelare.Application;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;

namespace OpenRevelare.Gui.Views;

internal static class StripWorkflowCoordinator
{
    public static async Task<bool> PrepareImportAsync(Window owner, MainViewModel vm, ImportConfig cfg, bool append = false)
    {
        vm.SetSplitPlans(Array.Empty<(string, IReadOnlyList<SplitFrameSpec>)>());
        if (!cfg.SplitStrips || cfg.Paths.Count == 0) return true;
        var format = StripSplitOptions.ParseFormat(append ? vm.Notes.Format : cfg.Notes.Format);
        var plans = new List<StripPlan>();
        vm.StatusText = Loc.T("正在识别底片分割 …");
        try
        {
            var source = append ? vm.StripSource
                : new StripSource(ColorPipelineVersion.ManagedV2, vm.PresentationColorManagement, cfg.TiffInputAssumption);
            foreach (string path in cfg.Paths)
                plans.AddRange(await LoadPlansAsync(vm, source, path, format, []));
            vm.StatusText = "";
            if (cfg.Paths.All(ImportDialog.IsScan) &&
                !ImportWorkflow.ShouldOfferSplitDialog(plans, p => p.Path, p => p.FrameCount)) return true;

            var dialog = new SplitDialog(plans, source, isReSplit: false, append ? vm.SplitMargin : .15);
            if (!await dialog.ShowDialog<bool>(owner) || dialog.Result is not { } result) return false;
            if (append) cfg.AppendSplitMargin = dialog.SplitMargin;
            else vm.SplitMargin = dialog.SplitMargin;
            vm.SetSplitPlans(result.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1 || !group.First().Skipped)
                .Select(group => (group.Key, (IReadOnlyList<SplitFrameSpec>)group.SelectMany(p => p.ToFrameSpecs()).ToArray())));
            return true;
        }
        catch (Exception ex)
        {
            vm.StatusText = "";
            string trace = ex.ToString();
            if (trace.Length > 1500) trace = trace[..1500] + " …";
            await new InfoDialog(Loc.T("分割识别失败"),
                Loc.F($"识别底片分割时出错，这一卷会按整张导入（每个文件一帧）。\n\n{trace}")).ShowDialog(owner);
            return true;
        }
        finally { ReleasePreviews(plans); }
    }

    public static async Task EditAsync(Window owner, MainViewModel vm, RollFrame frame)
    {
        IReadOnlyList<StripPlan> plans = [];
        try
        {
            var source = vm.StripSource;
            var existing = vm.ExistingStripParams(frame.Path);
            var stamp = SourceStamp.Capture(frame.Path);
            plans = await LoadPlansAsync(vm, source, frame.Path, StripSplitOptions.ParseFormat(vm.Notes.Format), existing);
            if (!vm.Frames.Contains(frame)) return;
            var dialog = new SplitDialog(plans, source, isReSplit: true, vm.SplitMargin);
            if (!await dialog.ShowDialog<bool>(owner) || dialog.Result is not { } result || !vm.Frames.Contains(frame)) return;
            stamp.RequireCurrent();
            vm.ReplaceStrip(frame.Path, result.All(p => p.Skipped)
                ? null : result.SelectMany(p => p.ToFrameSpecs()).ToArray(), dialog.SplitMargin);
        }
        catch (Exception ex)
        {
            await new InfoDialog(Loc.T("分割识别失败"), ex.Message).ShowDialog(owner);
        }
        finally { ReleasePreviews(plans); }
    }

    private static async Task<IReadOnlyList<StripPlan>> LoadPlansAsync(MainViewModel vm, StripSource source,
        string path, StripFormatPreset format, FrameParams[] existing)
    {
        var (plans, pixels) = await Task.Run(() =>
        {
            var (preview, w, h) = source.Preview(path);
            var detected = existing.Any(p => p.IsSplitFrame)
                ? StripPlan.FromExistingFrames(path, w, h, existing)
                : StripPlan.Detect(path, preview.Pixels, new(format));
            return (detected, preview.Pixels);
        });
        var bitmap = vm.BuildTransientNegativeFallback(pixels);
        foreach (var plan in plans)
        {
            plan.Format = format;
            plan.Preview = bitmap;
        }
        return plans;
    }

    private static void ReleasePreviews(IEnumerable<StripPlan> plans)
    {
        foreach (var bitmap in plans.Select(p => p.Preview).Distinct()) bitmap?.Dispose();
    }
}
