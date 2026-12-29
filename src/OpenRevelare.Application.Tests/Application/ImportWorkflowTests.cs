using OpenRevelare.Application;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class ImportWorkflowTests
{
    [Theory]
    [InlineData(0, "empty")]
    [InlineData(1, "rejected:notes.txt")]
    [InlineData(2, "rejected:notes.txt,prompt:scan.tiff")]
    public async Task Empty_rejected_and_mixed_drops_have_distinct_feedback(int scenario, string expected)
    {
        var files = new CollectedImportFiles(scenario == 2 ? ["scan.tiff"] : [], [], scenario == 0 ? [] : ["notes.txt"]);
        var drop = new DropScenario(files);
        await drop.RunWithEmptyNotificationAsync();
        Assert.Equal("collect," + expected, string.Join(',', drop.Calls));
    }
    [Fact]
    public async Task Single_project_opens_directly()
    {
        var drop = new DropScenario(new([], ["roll.ncproj"], []));

        await drop.RunAsync();

        Assert.Equal(["collect", "open:roll.ncproj"], drop.Calls);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Mixed_project_drop_only_shows_the_mixed_drop_warning(bool hasImage, bool hasSecondProject, bool hasRejected)
    {
        var drop = new DropScenario(new(hasImage ? ["scan.tiff"] : [],
            hasSecondProject ? ["roll.ncproj", "other.ncproj"] : ["roll.ncproj"], hasRejected ? ["notes.txt"] : []));

        await drop.RunAsync();

        Assert.Equal(["collect", "mixed"], drop.Calls);
    }

    [Theory]
    [InlineData(true, "add:config")]
    [InlineData(false, "new:config")]
    public async Task Valid_images_still_reach_the_dialog_after_rejected_files_are_reported(bool addToCurrent, string destination)
    {
        var drop = new DropScenario(new(["scan.tiff"], [], ["notes.txt"]), new(true, addToCurrent, "config"));

        await drop.RunAsync();

        Assert.Equal(["collect", "rejected:notes.txt", "prompt:scan.tiff", destination], drop.Calls);
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData(null)]
    public async Task No_images_only_shows_the_rejected_files_warning(string? rejected)
    {
        var drop = new DropScenario(new([], [], rejected is null ? [] : [rejected]));

        await drop.RunAsync();

        Assert.Equal(["collect", $"rejected:{rejected}"], drop.Calls);
    }

    [Theory]
    [InlineData(false, "config")]
    [InlineData(true, null)]
    public async Task Dismissed_or_incomplete_choice_skips_import(bool accepted, string? config)
    {
        var drop = new DropScenario(new(["scan.tiff"], [], []), new(accepted, false, config));

        await drop.RunAsync();

        Assert.Equal(["collect", "prompt:scan.tiff"], drop.Calls);
    }

    [Fact]
    public async Task Pending_drop_blocks_reentry_and_failure_releases_the_guard()
    {
        var drop = new DropScenario(new([], ["roll.ncproj"], []));
        var collect = new TaskCompletionSource<CollectedImportFiles>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("Collection failed");

        Task first = drop.RunAsync(collect.Task);
        Assert.True(drop.Workflow.IsDropPending);
        Assert.False(drop.Workflow.CanAcceptDrop(true, true));
        await drop.RunAsync();
        Assert.Equal(["collect"], drop.Calls);

        collect.SetException(failure);
        await first;
        Assert.Same(failure, drop.Error);
        Assert.False(drop.Workflow.IsDropPending);
        Assert.True(drop.Workflow.CanAcceptDrop(true, true));
        Assert.False(drop.Workflow.CanAcceptDrop(false, true));
        Assert.False(drop.Workflow.CanAcceptDrop(true, false));

        await drop.RunAsync();
        Assert.Equal(["collect", "error", "collect", "open:roll.ncproj"], drop.Calls);
    }

    [Theory]
    [InlineData(true, false, true, true, false, "find,confirm,open")]
    [InlineData(true, true, true, true, true, "find,confirm,capture,split,load")]
    [InlineData(false, false, false, true, false, "find,capture")]
    [InlineData(false, false, true, false, false, "find,capture,split")]
    [InlineData(false, false, true, true, true, "find,capture,split,load")]
    public async Task Import_runs_in_order_with_confirmation_and_cancellation(
        bool existing, bool createNew, bool capture, bool split, bool imported, string order)
    {
        var calls = new List<string>();
        var workflow = new ImportWorkflow();
        var config = new object();
        var roll = new object();

        Assert.Equal(imported, await workflow.RunImportConfigurationAsync<object, object>(config,
            value => { Assert.Same(config, value); calls.Add("find"); return existing ? roll : null; },
            value => { Assert.Same(roll, value); calls.Add("confirm"); return Task.FromResult(createNew); },
            value => { Assert.Same(roll, value); calls.Add("open"); return Task.CompletedTask; },
            value => { Assert.Same(config, value); calls.Add("capture"); return Task.FromResult(capture); },
            value => { Assert.Same(config, value); calls.Add("split"); return Task.FromResult(split); },
            value => { Assert.Same(config, value); calls.Add("load"); return Task.CompletedTask; }));
        Assert.Equal(order.Split(','), calls);
    }

    [Theory]
    [InlineData("split")]
    [InlineData("load")]
    public async Task Prepared_capture_is_rolled_back_once_on_failure(string stage)
    {
        var workflow = new ImportWorkflow();
        var config = new object();
        var failure = new IOException(stage);
        var rolledBack = new List<object>();
        var error = await Assert.ThrowsAsync<IOException>(() => workflow.RunImportConfigurationAsync<object, object>(
            config, _ => null, _ => Task.FromResult(true), _ => Task.CompletedTask, _ => Task.FromResult(true),
            _ => stage == "split" ? Task.FromException<bool>(failure) : Task.FromResult(true),
            _ => Task.FromException(failure), rolledBack.Add));
        Assert.Same(failure, error);
        Assert.Same(config, Assert.Single(rolledBack));
    }

    [Fact]
    public void Split_dialog_counts_frames_per_file_across_strips()
    {
        Assert.False(ShouldOffer(("one.tiff", 1)));
        Assert.True(ShouldOffer(("one.tiff", 1), ("one.tiff", 1)));
        Assert.False(ShouldOffer(("one.tiff", 1), ("two.tiff", 1)));
        Assert.True(ShouldOffer(("one.tiff", 2)));

        static bool ShouldOffer(params (string Path, int Frames)[] plans) =>
            ImportWorkflow.ShouldOfferSplitDialog(plans, plan => plan.Path, plan => plan.Frames);
    }

    private sealed class DropScenario(CollectedImportFiles files, DropImportChoice<string>? choice = null)
    {
        public ImportWorkflow Workflow { get; } = new();
        public List<string> Calls { get; } = [];
        public Exception? Error { get; private set; }

        public Task RunWithEmptyNotificationAsync() => Workflow.HandleDropAsync<string>(
            ["drop"], () => true, _ => { Calls.Add("collect"); return Task.FromResult(files); },
            () => Record("mixed"), path => Record($"open:{path}"),
            paths => Record($"rejected:{string.Join(',', paths)}"),
            paths => { Calls.Add($"prompt:{string.Join(',', paths)}"); return Task.FromResult(new DropImportChoice<string>(false, false, null)); },
            config => Record($"add:{config}"), config => Record($"new:{config}"),
            ex => { Error = ex; Calls.Add("error"); }, () => Record("empty"));

        public Task RunAsync(Task<CollectedImportFiles>? collection = null) => Workflow.HandleDropAsync<string>(
            ["drop"], () => true,
            paths => { Assert.Equal(["drop"], paths); Calls.Add("collect"); return collection ?? Task.FromResult(files); },
            () => Record("mixed"),
            path => Record($"open:{path}"),
            paths => Record($"rejected:{string.Join(',', paths)}"),
            paths =>
            {
                Calls.Add($"prompt:{string.Join(',', paths)}");
                return Task.FromResult(choice ?? new DropImportChoice<string>(false, false, null));
            },
            config => Record($"add:{config}"),
            config => Record($"new:{config}"),
            ex => { Error = ex; Calls.Add("error"); });

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }
}
