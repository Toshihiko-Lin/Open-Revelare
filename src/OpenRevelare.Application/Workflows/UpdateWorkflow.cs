namespace OpenRevelare.Application;

/// <summary>Coordinates update checks and dialog presentation on the caller's owning context.</summary>
public sealed class UpdateWorkflow<TUpdateInfo> where TUpdateInfo : class
{
    private readonly ExitSaveWorkflow _exitSave;

    public UpdateWorkflow(ExitSaveWorkflow exitSave) => _exitSave = exitSave;

    public bool IsDialogOpen { get; private set; }
    public bool IsManualCheckPending { get; private set; }

    public bool CanShowDialog(bool isWindowInteractive)
        => isWindowInteractive && !_exitSave.IsClosePending && !_exitSave.CloseApproved && !IsDialogOpen;

    public async Task RunBackgroundCheckAsync(
        Action cleanupOldDownloads,
        Func<Task> delayAsync,
        Func<bool> isWindowVisible,
        Func<Task<TUpdateInfo?>> checkAsync,
        Func<TUpdateInfo, Task> showUpdateDialogAsync)
    {
        cleanupOldDownloads();
        await delayAsync();
        if (!CanShowDialog(isWindowVisible()) || IsManualCheckPending) return;

        var info = await checkAsync();
        if (info is not null && !IsManualCheckPending)
            await showUpdateDialogAsync(info);
    }

    public async Task RunManualCheckAsync(
        Func<bool> isWindowInteractive,
        Action onCheckStarted,
        Action onCheckFinished,
        Func<Task<TUpdateInfo?>> checkAsync,
        Func<Task> showUpToDateAsync,
        Func<TUpdateInfo, Task> showUpdateDialogAsync)
    {
        if (IsManualCheckPending || !CanShowDialog(isWindowInteractive())) return;

        IsManualCheckPending = true;
        onCheckStarted();
        try
        {
            TUpdateInfo? info;
            try
            {
                info = await checkAsync();
            }
            finally
            {
                onCheckFinished();
            }
            if (!CanShowDialog(isWindowInteractive())) return;

            if (info is null) await showUpToDateAsync();
            else await showUpdateDialogAsync(info);
        }
        finally
        {
            IsManualCheckPending = false;
        }
    }

    public async Task ShowDialogAsync(
        Func<bool> isWindowInteractive,
        Func<Task> showModalAsync,
        Action onCloseApproved)
    {
        if (!CanShowDialog(isWindowInteractive())) return;

        IsDialogOpen = true;
        try
        {
            await showModalAsync();
        }
        finally
        {
            IsDialogOpen = false;
        }

        if (_exitSave.CloseApproved) onCloseApproved();
    }
}
