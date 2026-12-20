namespace OpenRevelare.Application;

public enum ExitSaveDecision { Cancel, Retry, Discard, SaveRecovery }

/// <summary>Coordinates saving and approving exit on the caller's owning context.</summary>
public sealed class ExitSaveWorkflow
{
    public bool CloseApproved { get; private set; }
    public bool IsClosePending { get; private set; }

    public async Task<bool> PrepareForExitAsync(
        bool allowDiscard,
        Func<Task<bool>> tryPrepareAndSaveAsync,
        Func<bool, Task<ExitSaveDecision>> promptSaveFailureAsync,
        Func<Task<string?>> pickRecoveryPathAsync,
        Func<string, Task<bool>> saveRecoveryCopyAsync)
    {
        while (true)
        {
            if (await tryPrepareAndSaveAsync()) return true;

            switch (await promptSaveFailureAsync(allowDiscard))
            {
                case ExitSaveDecision.Retry:
                    continue;
                case ExitSaveDecision.Discard:
                    return allowDiscard;
                case ExitSaveDecision.SaveRecovery:
                    var path = await pickRecoveryPathAsync();
                    if (path is not null && await saveRecoveryCopyAsync(path)) return true;
                    continue;
                default:
                    return false;
            }
        }
    }

    public async Task<bool> TryBeginCloseAsync(
        Func<Task<bool>> prepareExitAsync,
        Action onCloseApproved,
        Func<Exception, Task> onErrorAsync,
        Action onCancelled)
    {
        if (IsClosePending || CloseApproved) return false;

        IsClosePending = true;
        try
        {
            CloseApproved = await prepareExitAsync();
            if (CloseApproved) onCloseApproved();
        }
        catch (Exception ex)
        {
            await onErrorAsync(ex);
        }
        finally
        {
            IsClosePending = false;
            if (!CloseApproved) onCancelled();
        }

        return CloseApproved;
    }

    public async Task<TResult?> TryInstallAndExitAsync<TResult>(
        Func<Task<bool>> prepareExitAsync,
        Func<Task<TResult>> launchInstallerAsync,
        Func<TResult, bool> shouldExit,
        Action onCancelled) where TResult : class
    {
        if (IsClosePending || CloseApproved) return null;

        IsClosePending = true;
        try
        {
            if (!await prepareExitAsync()) return null;

            var result = await launchInstallerAsync();
            CloseApproved = shouldExit(result);
            return result;
        }
        finally
        {
            IsClosePending = false;
            if (!CloseApproved) onCancelled();
        }
    }
}
