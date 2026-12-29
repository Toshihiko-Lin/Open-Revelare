namespace OpenRevelare.Application;

public sealed record CollectedImportFiles(string[] Images, string[] Projects, string[] Rejected);

public sealed record DropImportChoice<TConfig>(bool Accepted, bool AddToCurrent, TConfig? Config)
    where TConfig : class;

public sealed class ImportWorkflow
{
    public bool IsDropPending { get; private set; }

    public bool CanAcceptDrop(bool canRunImport, bool hasFiles) => !IsDropPending && canRunImport && hasFiles;

    public async Task HandleDropAsync<TConfig>(
        IReadOnlyList<string> rawPaths,
        Func<bool> canAcceptDrop,
        Func<IReadOnlyList<string>, Task<CollectedImportFiles>> collectFilesAsync,
        Func<Task> notifyMixedProjectDropAsync,
        Func<string, Task> openProjectAsync,
        Func<string[], Task> notifyRejectedFilesAsync,
        Func<string[], Task<DropImportChoice<TConfig>>> promptDropImportAsync,
        Func<TConfig, Task> addToCurrentAsync,
        Func<TConfig, Task> importNewRollAsync,
        Action<Exception> onError,
        Func<Task>? notifyNoSupportedImagesAsync = null) where TConfig : class
    {
        if (IsDropPending || !canAcceptDrop() || rawPaths.Count == 0) return;

        IsDropPending = true;
        try
        {
            var files = await collectFilesAsync(rawPaths);
            if (files.Projects.Length > 0)
            {
                if (files.Projects.Length != 1 || files.Images.Length > 0 || files.Rejected.Length > 0)
                    await notifyMixedProjectDropAsync();
                else
                    await openProjectAsync(files.Projects[0]);
                return;
            }

            if (files.Images.Length == 0 && files.Rejected.Length == 0)
            {
                if (notifyNoSupportedImagesAsync is not null) await notifyNoSupportedImagesAsync();
                else await notifyRejectedFilesAsync(files.Rejected);
                return;
            }
            if (files.Rejected.Length > 0)
                await notifyRejectedFilesAsync(files.Rejected);
            if (files.Images.Length == 0) return;

            var choice = await promptDropImportAsync(files.Images);
            if (!choice.Accepted || choice.Config is null) return;

            if (choice.AddToCurrent) await addToCurrentAsync(choice.Config);
            else await importNewRollAsync(choice.Config);
        }
        catch (Exception ex) { onError(ex); }
        finally { IsDropPending = false; }
    }

    public async Task<bool> RunImportConfigurationAsync<TConfig, TExistingRoll>(
        TConfig config,
        Func<TConfig, TExistingRoll?> findExistingRoll,
        Func<TExistingRoll, Task<bool>> confirmCreateNewOverExistingAsync,
        Func<TExistingRoll, Task> openExistingRollAsync,
        Func<TConfig, Task<bool>> prepareCaptureAsync,
        Func<TConfig, Task<bool>> runSplitPrePassAsync,
        Func<TConfig, Task> loadRollAsync,
        Action<TConfig>? onRollbackCapture = null) where TExistingRoll : class
    {
        if (findExistingRoll(config) is { } existing && !await confirmCreateNewOverExistingAsync(existing))
        {
            await openExistingRollAsync(existing);
            return false;
        }

        if (!await prepareCaptureAsync(config)) return false;
        bool loaded = false;
        try
        {
            if (!await runSplitPrePassAsync(config)) return false;
            await loadRollAsync(config);
            loaded = true;
            return true;
        }
        finally
        {
            if (!loaded) onRollbackCapture?.Invoke(config);
        }
    }

    public static bool ShouldOfferSplitDialog<TPlan>(
        IReadOnlyList<TPlan> plans, Func<TPlan, string> pathOf, Func<TPlan, int> frameCountOf) =>
        plans.GroupBy(pathOf).Any(group => group.Sum(frameCountOf) > 1);
}
