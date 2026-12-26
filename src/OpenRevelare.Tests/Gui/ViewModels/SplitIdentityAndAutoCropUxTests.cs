using System.Text.Json.Nodes;
using OpenRevelare.Core;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using Xunit;
using Rect = (double X, double Y, double W, double H);

namespace OpenRevelare.Tests;

public sealed class SplitIdentityAndAutoCropUxTests : IDisposable
{
    private static readonly Rect LeftCell = (0, 0, .5, 1);
    private static readonly Rect RightCell = (.5, 0, .5, 1);
    private readonly string _directory = Directory.CreateDirectory(
        Path.Combine(TestDataIsolation.Root, $"split-identity-{Guid.NewGuid():N}")).FullName;
    private readonly IDisposable _renderScope = TestSkiaScope.Enter();

    public void Dispose() => _renderScope.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cropped_virtual_copy_reopens_as_an_ordinary_frame(bool beforeExplicitFlag)
    {
        string source = WriteSource();
        string original = WriteProject("original", new Project.Frame { SourcePath = source });
        string copy = Path.Combine(_directory, "copy.ncproj");
        Rect crop = (.125, .25, .5, .5);
        using (var vm = new MainViewModel())
        {
            await vm.OpenProjectAsync(original);
            await WhenReady(vm);
            vm.CreateVirtualCopies();
            await WhenReady(vm);
            Assert.Same(vm.Frames[1], vm.CurrentFrame);
            vm.SetCrop(crop);
            Assert.True(await vm.SaveProjectAsync(copy), vm.StatusText);
        }
        if (beforeExplicitFlag) RemoveSplitKeys(copy, removeCell: false);

        using var reopened = new MainViewModel();
        await reopened.OpenProjectAsync(copy);
        await WhenReady(reopened);
        Assert.Equal(2, reopened.Frames.Count);
        Assert.Null(reopened.Frames[0].Params.CropRect);
        Assert.True(reopened.Frames[1].IsVirtual);
        Assert.Equal(crop, reopened.Frames[1].Params.CropRect);
        foreach (var frame in reopened.Frames)
        {
            reopened.CurrentFrame = frame;
            await WhenReady(reopened);
            Assert.False(reopened.IsCurrentFrameSplit);
            Assert.False(reopened.HasSplitCell);
            Assert.Null(frame.Params.SplitCell);
            Assert.True(reopened.CanAutoCropCurrent);
            Assert.True(reopened.CanAutoCropBatch);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_identity_survives_cleared_crops_and_reopening(bool beforeExplicitFlag)
    {
        string source = WriteSource();
        string project = Path.Combine(_directory, "cleared.ncproj");
        using (var vm = new MainViewModel())
        {
            vm.SetSplitPlans([(source, new[] { LeftCell, RightCell })]);
            await vm.LoadRollAsync([source]);
            await WhenReady(vm);
            foreach (var frame in vm.Frames)
            {
                vm.CurrentFrame = frame;
                await WhenReady(vm);
                vm.ClearCrop();
                Assert.Null(vm.CurrentCrop);
            }
            Assert.True(await vm.SaveProjectAsync(project), vm.StatusText);
        }
        if (beforeExplicitFlag) RemoveSplitKeys(project, removeCell: false);

        using var reopened = new MainViewModel();
        await reopened.OpenProjectAsync(project);
        await WhenReady(reopened);
        Assert.All(reopened.Frames, frame =>
        {
            Assert.Null(frame.Params.CropRect);
            Assert.True(frame.Params.IsSplitFrame);
        });
        Assert.Equal(new Rect?[] { LeftCell, RightCell }, reopened.Frames.Select(f => f.Params.SplitCell));
        Assert.True(reopened.CanResetCropToSplitCell);
        Assert.False(reopened.CanAutoCropBatch);
        reopened.ResetCropToSplitCell();
        Assert.NotNull(reopened.CurrentCrop);
        reopened.Undo();
        Assert.Null(reopened.CurrentCrop);
    }

    [Fact]
    public async Task Legacy_split_cells_are_recovered_in_raw_coordinates_and_saved()
    {
        string source = WriteSource();
        string project = WriteProject("legacy",
            new() { SourcePath = source, Params = new() { CropRect = LeftCell } },
            new() { SourcePath = source, IsVirtual = true, Params = new() { CropRect = (0, .5, 1, .5), QuarterTurns = 1 } },
            new() { SourcePath = source, IsVirtual = true });
        RemoveSplitKeys(project, removeCell: true);
        // A library metadata save may occur before the editor has opened the legacy roll.
        Project.Save(project, Project.Load(project));

        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WhenReady(vm);
        Assert.All(vm.Frames, frame => Assert.True(frame.Params.IsSplitFrame));
        Assert.Equal(new Rect?[] { LeftCell, RightCell, null }, vm.Frames.Select(f => f.Params.SplitCell));
        Assert.False(vm.CanAutoCropBatch);
        string upgraded = Path.Combine(_directory, "upgraded.ncproj");
        Assert.True(await vm.SaveProjectAsync(upgraded), vm.StatusText);
        Assert.All(Project.Load(upgraded).Frames, frame =>
        {
            Assert.True(frame.Params.IsSplitFrame);
            Assert.False(frame.AllowLegacySplitInference);
        });
    }

    [Fact]
    public async Task A_single_imported_split_cell_and_its_virtual_copy_are_both_split()
    {
        string source = WriteSource();
        using var vm = new MainViewModel();
        vm.SetSplitPlans([(source, new[] { RightCell })]);
        await vm.LoadRollAsync([source]);
        await WhenReady(vm);
        Assert.Single(vm.Frames);
        Assert.True(vm.CanResetCropToSplitCell);
        Assert.False(vm.CanAutoCropCurrent);

        vm.CreateVirtualCopies();
        await WhenReady(vm);
        Assert.Equal(2, vm.Frames.Count);
        Assert.All(vm.Frames, frame =>
        {
            Assert.True(frame.Params.IsSplitFrame);
            Assert.Equal(RightCell, frame.Params.SplitCell);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_split_targets_skip_without_detection_review_or_undo(bool wholeRoll)
    {
        string source = WriteSource();
        string project = WriteProject("all-split", SplitFrame(source, LeftCell),
            SplitFrame(source, RightCell, "Existing review"));
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WhenReady(vm);
        Assert.True(vm.CanAutoCrop);
        Assert.False(vm.CanAutoCropCurrent);
        Assert.False(vm.CanAutoCropBatch);
        Assert.True(vm.ShowAutoCropSplitHint);

        await vm.AutoCrop135Async(FilmCropMode.ImageArea, wholeRoll);

        Assert.Equal(0, vm.AutoCropMeasurementCount);
        Assert.Equal(new[] { "", "Existing review" }, vm.Frames.Select(f => f.Params.AutoCropReviewReason));
        Assert.False(vm.HasAutoCropFailure);
        Assert.False(vm.CanUndo);
        Assert.Equal(Loc.T("自动分割条片不适用 135 自动裁切，已跳过。"), vm.StatusText);
    }

    [Fact]
    public async Task Mixed_batch_eligibility_follows_checked_frames_and_reports_only_eligible_results()
    {
        string source = WriteSource();
        string project = WriteProject("mixed", new Project.Frame { SourcePath = source },
            SplitFrame(source, LeftCell, "Existing review"), SplitFrame(source, RightCell));
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        await WhenReady(vm);
        Assert.True(vm.CanAutoCropCurrent);
        Assert.True(vm.CanAutoCropBatch);
        Assert.False(vm.ShowAutoCropSplitHint);

        bool batchAvailabilityChanged = false;
        bool splitHintChanged = false;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.CanAutoCropBatch)) batchAvailabilityChanged = true;
            if (args.PropertyName == nameof(vm.AutoCropSplitHintText)) splitHintChanged = true;
        };
        vm.Frames[1].IsSelected = true;
        Assert.True(batchAvailabilityChanged);
        Assert.True(splitHintChanged);
        Assert.False(vm.CanAutoCropBatch);
        Assert.True(vm.CanAutoCropCurrent);
        Assert.True(vm.ShowAutoCropSplitHint);
        await vm.AutoCrop135Async(FilmCropMode.ImageArea, wholeRoll: true);
        Assert.Equal(0, vm.AutoCropMeasurementCount);
        Assert.False(vm.CanUndo);

        vm.Frames[1].IsSelected = false;
        vm.CurrentFrame = vm.Frames[1];
        await WhenReady(vm);
        Assert.False(vm.CanAutoCropCurrent);
        Assert.True(vm.CanAutoCropBatch);
        await vm.AutoCrop135Async(FilmCropMode.ImageArea, wholeRoll: true);

        Assert.Equal(1, vm.AutoCropMeasurementCount);
        Assert.Equal(Loc.F($"已裁切 {1} 帧，保留原框 {0} 帧，跳过自动分割 {2} 帧。"), vm.StatusText);
        Assert.NotNull(vm.Frames[0].Params.CropRect);
        Assert.Equal(LeftCell, vm.Frames[1].Params.CropRect);
        Assert.Equal("Existing review", vm.AutoCropReviewText);
        Assert.Equal("Existing review", vm.Frames[1].Params.AutoCropReviewReason);
        Assert.Empty(vm.Frames[2].Params.AutoCropReviewReason);
        vm.Undo();
        Assert.Null(vm.Frames[0].Params.CropRect);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task Split_resplit_and_restore_are_independent_structural_undo_steps()
    {
        string source = WriteSource();
        string other = Path.Combine(_directory, "other.tif");
        File.Copy(source, other);
        using var vm = new MainViewModel();
        await vm.LoadRollAsync([other, source]);
        await WhenReady(vm);
        vm.CurrentFrame = vm.Frames[1];
        await WhenReady(vm);
        vm.ExposureEv = 1.25;
        var whole = vm.CurrentFrame;
        var neighbour = vm.Frames[0];
        vm.ReplaceStrip(source, [new(LeftCell, 1.2, 1), new(RightCell, 1.2, 3)], .25);
        await WhenReady(vm);
        Assert.Equal(3, vm.Frames.Count);
        Assert.Same(neighbour, vm.Frames[0]);
        Assert.Same(vm.Frames[1], vm.CurrentFrame);
        Assert.False(vm.Frames[1].IsVirtual);
        Assert.True(vm.Frames[2].IsVirtual);
        Assert.Equal(1.25, vm.Frames[1].Params.ExposureEv);
        Assert.Equal(MainViewModel.RotateCropCw(LeftCell), vm.Frames[1].Params.CropRect);
        Assert.Equal(LeftCell, vm.Frames[1].Params.SplitCell);
        var split = vm.Frames[1];
        vm.ReplaceStrip(source, [new(LeftCell, 1.2, 1), new((.5, 0, .25, 1)), new((.75, 0, .25, 1))], .2);
        await WhenReady(vm);
        Assert.Equal(4, vm.Frames.Count);
        vm.ReplaceStrip(source, null, .2);
        await WhenReady(vm);
        Assert.Equal(2, vm.Frames.Count);
        Assert.False(vm.IsCurrentFrameSplit);
        Assert.Equal(1.25, vm.ExposureEv);
        vm.Undo();
        await WhenReady(vm);
        Assert.Equal(4, vm.Frames.Count);
        vm.Undo();
        await WhenReady(vm);
        Assert.Same(split, vm.CurrentFrame);
        Assert.Equal(.25, vm.SplitMargin);
        vm.Undo();
        await WhenReady(vm);
        Assert.Same(whole, vm.CurrentFrame);
        Assert.Equal(.15, vm.SplitMargin);
        Assert.Equal(1.25, vm.ExposureEv);
        vm.Redo();
        await WhenReady(vm);
        Assert.Same(split, vm.CurrentFrame);
        Assert.Equal(.25, vm.SplitMargin);
        vm.Redo();
        await WhenReady(vm);
        Assert.Equal(4, vm.Frames.Count);
        vm.Redo();
        await WhenReady(vm);
        Assert.Equal(2, vm.Frames.Count);
        Assert.False(vm.IsCurrentFrameSplit);
    }

    [Fact]
    public async Task Import_accepts_oriented_specs_without_changing_source_cells()
    {
        string source = WriteSource();
        using var vm = new MainViewModel();
        vm.SetSplitPlans([(source, new SplitFrameSpec[] { new(LeftCell, -.5, 1), new(RightCell, 2, 0) })]);
        await vm.LoadRollAsync([source]);
        await WhenReady(vm);
        Assert.Equal(LeftCell, vm.Frames[0].Params.SplitCell);
        Assert.Equal(MainViewModel.RotateCropCw(LeftCell), vm.Frames[0].Params.CropRect);
        Assert.Equal(-.5, vm.Frames[0].Params.Rotation);
        Assert.Equal(2, vm.Frames[1].Params.Rotation);
        Assert.Equal(1, vm.Frames[0].Params.QuarterTurns);
    }

    private string WriteSource()
    {
        string path = Path.Combine(_directory, "scan.tif");
        TiffIO.ExportTiff16(FilmCropFixture.Perforated(positive: true), path);
        return path;
    }

    private string WriteProject(string name, params Project.Frame[] frames)
    {
        string path = Path.Combine(_directory, name + ".ncproj");
        Project.Save(path, new Project.Data
        {
            Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = frames.ToList(),
        });
        return path;
    }

    private static Project.Frame SplitFrame(string source, Rect cell, string review = "") =>
        new()
        {
            SourcePath = source,
            Params = new() { CropRect = cell, SplitCell = cell, AutoCropReviewReason = review },
        };

    private static void RemoveSplitKeys(string path, bool removeCell)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var node in root["frames"]!.AsArray())
        {
            var frame = node!.AsObject();
            frame.Remove("is_split_frame");
            if (removeCell) frame.Remove("split_cell");
        }
        File.WriteAllText(path, root.ToJsonString());
    }

    private static async Task WhenReady(MainViewModel vm)
    {
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.False(vm.IsBusy || vm.RollAnalysisPending, vm.StatusText);
        Assert.True(vm.HasImage, vm.StatusText);
    }
}
