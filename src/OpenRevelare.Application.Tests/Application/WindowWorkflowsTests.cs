using OpenRevelare.Application;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class WindowWorkflowsTests
{
    [Theory]
    [InlineData(UpdateCheckOutcomeKind.UpdateAvailable, "update")]
    [InlineData(UpdateCheckOutcomeKind.UpToDate, "current")]
    [InlineData(UpdateCheckOutcomeKind.NetworkUnavailable, "unavailable")]
    public async Task Detailed_manual_check_selects_the_correct_dialog(UpdateCheckOutcomeKind kind, string expected)
    {
        var workflow = new UpdateWorkflow<string>(new ExitSaveWorkflow());
        var calls = new List<string>();
        await workflow.RunManualCheckAsync(() => true, () => calls.Add("start"), () => calls.Add("finish"),
            () => Task.FromResult(new UpdateCheckOutcome<string>(kind, kind == UpdateCheckOutcomeKind.UpdateAvailable ? "version" : null)),
            () => { calls.Add("current"); return Task.CompletedTask; },
            () => { calls.Add("unavailable"); return Task.CompletedTask; },
            _ => { calls.Add("update"); return Task.CompletedTask; });
        Assert.Equal(["start", "finish", expected], calls);
        Assert.False(workflow.IsManualCheckPending);
    }

    [Fact]
    public async Task Detailed_manual_check_releases_guard_on_cancellation_and_blocks_reentry()
    {
        var workflow = new UpdateWorkflow<string>(new ExitSaveWorkflow());
        var pending = new TaskCompletionSource<UpdateCheckOutcome<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0, finishes = 0;
        Task Run() => workflow.RunManualCheckAsync(() => true, () => starts++, () => finishes++, () => pending.Task,
            () => Task.CompletedTask, () => Task.CompletedTask, _ => Task.CompletedTask);
        Task first = Run();
        await Run();
        Assert.Equal(1, starts);
        pending.SetCanceled();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(1, finishes);
        Assert.False(workflow.IsManualCheckPending);
    }
    [Fact]
    public async Task Successful_save_skips_the_failure_prompt()
    {
        var exit = new ExitSaveWorkflow();

        Assert.True(await exit.PrepareForExitAsync(true,
            () => Task.FromResult(true),
            _ => throw UnexpectedCall(),
            () => throw UnexpectedCall(),
            _ => throw UnexpectedCall()));
    }

    [Fact]
    public async Task Retry_repeats_the_save_until_it_succeeds()
    {
        var exit = new ExitSaveWorkflow();
        int saves = 0;
        int prompts = 0;

        Assert.True(await exit.PrepareForExitAsync(true,
            () => Task.FromResult(++saves >= 3),
            _ =>
            {
                prompts++;
                return Task.FromResult(ExitSaveDecision.Retry);
            },
            () => throw UnexpectedCall(),
            _ => throw UnexpectedCall()));
        Assert.Equal(3, saves);
        Assert.Equal(2, prompts);
    }

    [Theory]
    [InlineData(true, ExitSaveDecision.Discard, true)]
    [InlineData(false, ExitSaveDecision.Discard, false)]
    [InlineData(true, ExitSaveDecision.Cancel, false)]
    [InlineData(true, (ExitSaveDecision)99, false)]
    public async Task Discard_requires_permission_and_cancel_aborts(
        bool allowDiscard, ExitSaveDecision decision, bool expected)
    {
        var exit = new ExitSaveWorkflow();
        var calls = new List<string>();

        Assert.Equal(expected, await exit.PrepareForExitAsync(allowDiscard,
            () =>
            {
                calls.Add("save");
                return Task.FromResult(false);
            },
            canDiscard =>
            {
                Assert.Equal(allowDiscard, canDiscard);
                calls.Add("prompt");
                return Task.FromResult(decision);
            },
            () => throw UnexpectedCall(),
            _ => throw UnexpectedCall()));
        Assert.Equal(["save", "prompt"], calls);
    }

    [Fact]
    public async Task Cancelled_recovery_picker_and_failed_recovery_write_restart_the_save_loop()
    {
        var exit = new ExitSaveWorkflow();
        var paths = new Queue<string?>([null, "first.ncproj", "second.ncproj"]);
        var calls = new List<string>();

        Assert.True(await exit.PrepareForExitAsync(false,
            () =>
            {
                calls.Add("save");
                return Task.FromResult(false);
            },
            allowDiscard =>
            {
                Assert.False(allowDiscard);
                calls.Add("prompt");
                return Task.FromResult(ExitSaveDecision.SaveRecovery);
            },
            () =>
            {
                calls.Add("pick");
                return Task.FromResult(paths.Dequeue());
            },
            path =>
            {
                calls.Add(path);
                return Task.FromResult(path == "second.ncproj");
            }));

        Assert.Equal([
            "save", "prompt", "pick",
            "save", "prompt", "pick", "first.ncproj",
            "save", "prompt", "pick", "second.ncproj",
        ], calls);
    }

    [Fact]
    public async Task Pending_close_blocks_close_and_install_and_approval_fires_once()
    {
        var exit = new ExitSaveWorkflow();
        var save = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int approvals = 0;

        var closing = exit.TryBeginCloseAsync(() => save.Task,
            () =>
            {
                Assert.True(exit.CloseApproved);
                Assert.True(exit.IsClosePending);
                approvals++;
            },
            _ => throw UnexpectedCall(),
            () => throw UnexpectedCall());

        Assert.True(exit.IsClosePending);
        Assert.False(exit.CloseApproved);
        Assert.False(await TryCloseAgainAsync(exit));
        Assert.Null(await TryInstallAgainAsync(exit));

        save.SetResult(true);
        Assert.True(await closing);
        Assert.False(exit.IsClosePending);
        Assert.True(exit.CloseApproved);
        Assert.False(await TryCloseAgainAsync(exit));
        Assert.Equal(1, approvals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelled_close_resumes_after_reporting_any_save_error(bool saveThrows)
    {
        var exit = new ExitSaveWorkflow();
        var error = new InvalidOperationException("Save failed");
        var calls = new List<string>();

        Assert.False(await exit.TryBeginCloseAsync(
            () => saveThrows ? Task.FromException<bool>(error) : Task.FromResult(false),
            () => throw UnexpectedCall(),
            ex =>
            {
                Assert.Same(error, ex);
                Assert.True(exit.IsClosePending);
                calls.Add("error");
                return Task.CompletedTask;
            },
            () =>
            {
                Assert.False(exit.IsClosePending);
                Assert.False(exit.CloseApproved);
                calls.Add("resume");
            }));

        Assert.Equal(saveThrows ? ["error", "resume"] : new[] { "resume" }, calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Installation_approves_close_only_after_save_and_a_result_requesting_exit(
        bool saved, bool shouldExit)
    {
        var exit = new ExitSaveWorkflow();
        var installerResult = new object();
        var calls = new List<string>();

        var result = await exit.TryInstallAndExitAsync(
            () =>
            {
                Assert.True(exit.IsClosePending);
                calls.Add("save");
                return Task.FromResult(saved);
            },
            async () =>
            {
                Assert.True(exit.IsClosePending);
                Assert.False(await TryCloseAgainAsync(exit));
                Assert.Null(await TryInstallAgainAsync(exit));
                calls.Add("launch");
                return installerResult;
            },
            value =>
            {
                Assert.Same(installerResult, value);
                calls.Add("result");
                return shouldExit;
            },
            () =>
            {
                Assert.False(exit.IsClosePending);
                calls.Add("resume");
            });

        Assert.Same(saved ? installerResult : null, result);
        Assert.Equal(shouldExit, exit.CloseApproved);
        Assert.False(exit.IsClosePending);
        if (shouldExit)
        {
            Assert.Equal(["save", "launch", "result"], calls);
            Assert.Null(await TryInstallAgainAsync(exit));
            Assert.False(await TryCloseAgainAsync(exit));
        }
        else
        {
            Assert.Equal(saved ? ["save", "launch", "result", "resume"] : new[] { "save", "resume" }, calls);
        }
    }

    [Fact]
    public async Task Installer_exception_clears_pending_state_and_resumes_the_session()
    {
        var exit = new ExitSaveWorkflow();
        var error = new InvalidOperationException("Launch failed");
        int cancellations = 0;

        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(
            () => exit.TryInstallAndExitAsync(
                () => Task.FromResult(true),
                () => Task.FromException<object>(error),
                _ => throw UnexpectedCall(),
                () => cancellations++)));
        Assert.Equal(1, cancellations);
        Assert.False(exit.IsClosePending);
        Assert.False(exit.CloseApproved);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("closing")]
    [InlineData("approved")]
    [InlineData("manual check")]
    [InlineData("open dialog")]
    public async Task Background_check_rechecks_window_state_after_the_delay(string blocker)
    {
        var exit = new ExitSaveWorkflow();
        var updates = new UpdateWorkflow<string>(exit);
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        bool visible = true;

        var backgroundCheck = updates.RunBackgroundCheckAsync(
            () => calls.Add("cleanup"),
            () =>
            {
                calls.Add("delay");
                return delay.Task;
            },
            () => visible,
            () => throw UnexpectedCall(),
            _ => throw UnexpectedCall());
        Assert.Equal(["cleanup", "delay"], calls);

        Task blockerTask = Task.CompletedTask;
        switch (blocker)
        {
            case "hidden":
                visible = false;
                break;
            case "closing":
                blockerTask = exit.TryBeginCloseAsync(() => release.Task,
                    () => throw UnexpectedCall(), _ => throw UnexpectedCall(), () => { });
                break;
            case "approved":
                await exit.TryBeginCloseAsync(() => Task.FromResult(true),
                    () => { }, _ => throw UnexpectedCall(), () => throw UnexpectedCall());
                break;
            case "manual check":
                blockerTask = updates.RunManualCheckAsync(() => true, () => { }, () => { },
                    async () => { await release.Task; return null; },
                    () => Task.CompletedTask, _ => throw UnexpectedCall());
                break;
            case "open dialog":
                blockerTask = updates.ShowDialogAsync(() => true, () => release.Task, () => throw UnexpectedCall());
                break;
        }

        delay.SetResult();
        try { await backgroundCheck; }
        finally { release.SetResult(false); }
        await blockerTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Background_result_is_shown_only_if_no_manual_check_is_pending(bool startManualCheck)
    {
        var updates = new UpdateWorkflow<string>(new ExitSaveWorkflow());
        var backgroundResult = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manualResult = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var displayed = new List<string>();

        var backgroundCheck = updates.RunBackgroundCheckAsync(
            () => { }, () => Task.CompletedTask, () => true, () => backgroundResult.Task,
            info =>
            {
                displayed.Add(info);
                return Task.CompletedTask;
            });

        Task manualCheck = startManualCheck
            ? updates.RunManualCheckAsync(() => true, () => { }, () => { },
                () => manualResult.Task, () => Task.CompletedTask, _ => throw UnexpectedCall())
            : Task.CompletedTask;

        backgroundResult.SetResult("update");
        try
        {
            await backgroundCheck;
            Assert.Equal(startManualCheck ? [] : new[] { "update" }, displayed);
        }
        finally { manualResult.SetResult(null); }
        await manualCheck;
    }

    [Theory]
    [InlineData(null, true, "up to date")]
    [InlineData("update", true, "update")]
    [InlineData("update", false, null)]
    public async Task Manual_check_blocks_reentry_and_only_presents_results_while_interactive(
        string? info, bool interactiveAfterCheck, string? expectedDisplay)
    {
        var updates = new UpdateWorkflow<string>(new ExitSaveWorkflow());
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        bool interactive = true;

        var manualCheck = updates.RunManualCheckAsync(
            () => interactive,
            () => calls.Add("start"),
            () => calls.Add("finish"),
            () => result.Task,
            () =>
            {
                calls.Add("up to date");
                return Task.CompletedTask;
            },
            update =>
            {
                calls.Add(update);
                return Task.CompletedTask;
            });

        Assert.True(updates.IsManualCheckPending);
        await updates.RunManualCheckAsync(() => throw UnexpectedCall(),
            () => throw UnexpectedCall(), () => throw UnexpectedCall(), () => throw UnexpectedCall(),
            () => throw UnexpectedCall(), _ => throw UnexpectedCall());

        interactive = interactiveAfterCheck;
        result.SetResult(info);
        await manualCheck;
        Assert.False(updates.IsManualCheckPending);
        Assert.Equal(expectedDisplay is null ? ["start", "finish"] : new[] { "start", "finish", expectedDisplay }, calls);
    }

    [Fact]
    public async Task Failed_manual_check_notifies_finished_once_before_clearing_pending_state()
    {
        var updates = new UpdateWorkflow<string>(new ExitSaveWorkflow());
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = new IOException("Update check failed.");
        int finished = 0;

        var manualCheck = updates.RunManualCheckAsync(
            () => true, () => { },
            () =>
            {
                Assert.True(updates.IsManualCheckPending);
                finished++;
            },
            () => result.Task, () => throw UnexpectedCall(), _ => throw UnexpectedCall());
        Assert.True(updates.IsManualCheckPending);

        result.SetException(error);
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => manualCheck));
        Assert.Equal(1, finished);
        Assert.False(updates.IsManualCheckPending);
    }

    [Fact]
    public async Task Inactive_window_skips_manual_check_and_modal()
    {
        var updates = new UpdateWorkflow<string>(new ExitSaveWorkflow());

        await updates.RunManualCheckAsync(() => false,
            () => throw UnexpectedCall(), () => throw UnexpectedCall(), () => throw UnexpectedCall(),
            () => throw UnexpectedCall(), _ => throw UnexpectedCall());
        await updates.ShowDialogAsync(() => false, () => throw UnexpectedCall(), () => throw UnexpectedCall());

        Assert.False(updates.IsManualCheckPending);
        Assert.False(updates.IsDialogOpen);
    }

    [Fact]
    public async Task Installer_approval_requests_window_close_after_the_modal_finishes()
    {
        var exit = new ExitSaveWorkflow();
        var updates = new UpdateWorkflow<string>(exit);
        var closeModal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int closeRequests = 0;

        var dialog = updates.ShowDialogAsync(() => true, () => closeModal.Task,
            () =>
            {
                Assert.False(updates.IsDialogOpen);
                closeRequests++;
            });

        Assert.True(updates.IsDialogOpen);
        Assert.False(updates.CanShowDialog(true));
        await updates.ShowDialogAsync(() => true, () => throw UnexpectedCall(), () => throw UnexpectedCall());
        await exit.TryInstallAndExitAsync(
            () => Task.FromResult(true), () => Task.FromResult("launched"), _ => true, () => throw UnexpectedCall());
        Assert.True(exit.CloseApproved);
        Assert.Equal(0, closeRequests);

        closeModal.SetResult();
        await dialog;
        Assert.Equal(1, closeRequests);
        Assert.False(updates.CanShowDialog(true));
    }

    private static Task<bool> TryCloseAgainAsync(ExitSaveWorkflow exit)
        => exit.TryBeginCloseAsync(() => throw UnexpectedCall(), () => throw UnexpectedCall(),
            _ => throw UnexpectedCall(), () => throw UnexpectedCall());

    private static Task<object?> TryInstallAgainAsync(ExitSaveWorkflow exit)
        => exit.TryInstallAndExitAsync<object>(() => throw UnexpectedCall(), () => throw UnexpectedCall(),
            _ => throw UnexpectedCall(), () => throw UnexpectedCall());

    private static InvalidOperationException UnexpectedCall() => new("This callback should have been skipped.");
}
