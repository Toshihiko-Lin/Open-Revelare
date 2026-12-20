using System.Reflection;
using System.Text.Json;
using OpenRevelare.Core;
using OpenRevelare.Gui.Models;
using OpenRevelare.Gui.Services;
using OpenRevelare.Gui.ViewModels;
using OpenRevelare.Gui.Views;
using Xunit;

namespace OpenRevelare.Tests;

[CollectionDefinition("Dust review settings", DisableParallelization = true)]
public sealed class DustReviewSettingsCollection;

[Collection("Dust review settings")]
public sealed class DustReviewTests
{
    [Fact]
    public void Settings_without_a_saved_brush_radius_use_the_default()
    {
        Assert.Equal(0.006d, new Settings.Model().DustBrushSize);
        Assert.Equal(0.006d, JsonSerializer.Deserialize<Settings.Model>("{}")!.DustBrushSize);
    }

    [Theory]
    [InlineData(0.015d, 0.015d)]
    [InlineData(0.001d, 0.001d)]
    [InlineData(0.03d, 0.03d)]
    [InlineData(-1d, 0.001d)]
    [InlineData(1d, 0.03d)]
    [InlineData(double.NaN, 0.006d)]
    [InlineData(double.PositiveInfinity, 0.006d)]
    [InlineData(double.NegativeInfinity, 0.006d)]
    public void Brush_radius_is_clamped_on_load_and_saved_when_edited(double value, double expected)
    {
        var settings = Settings.Current;
        double original = settings.DustBrushSize;
        try
        {
            settings.DustBrushSize = value;
            using var initialized = new MainViewModel();
            Assert.Equal(expected, initialized.DustBrushSize);

            settings.DustBrushSize = 0.012d;
            using var edited = new MainViewModel();
            edited.DustBrushSize = value;
            Assert.Equal(expected, edited.DustBrushSize);
            Assert.Equal(expected, settings.DustBrushSize);
            string json = File.ReadAllText(Path.Combine(Settings.ConfigDir, "settings.json"));
            Assert.Equal(expected, JsonSerializer.Deserialize<Settings.Model>(json)!.DustBrushSize);

            using var reopened = new MainViewModel();
            Assert.Equal(expected, reopened.DustBrushSize);
        }
        finally
        {
            settings.DustBrushSize = original;
            Settings.Save();
        }
    }

    [Fact]
    public void Taking_a_draft_transfers_the_same_projection_editor_history_and_workspace()
    {
        string root = Directory.CreateTempSubdirectory("dust-stash-").FullName;
        try
        {
            var draft = CreateDraft(root);
            using var sample = new DustTrainingSample(draft.FrameKey, "Frame 1", draft.Workspace!, draft.Input,
                new("input.tiff", "runs.json", draft.Input.Width, draft.Input.Height, [], Native: false),
                draft.Editor.Mask, draft.Geometry, draft.Projection.VisibleIds);
            draft = draft with { Sample = sample, View = MainWindow.DustView.Mask };
            var editor = draft.Editor;
            Assert.True(editor.Paint([new(20, 20, 2, 0, 0, 2)], restore: false));
            var editedMask = editor.Mask;
            Assert.True(editor.Paint([new(40, 20, 2, 0, 0, 2)], restore: false));
            var nextMask = editor.Mask;
            Assert.True(editor.Undo());

            var cache = new DustReviewDraftCache<object, MainWindow.DustReviewDraft>(2, entry => entry.Sample!.Dispose());
            cache.Put(draft.FrameKey, draft);
            var sibling = new RollFrame(draft.Input.Stamp.Path, isVirtual: true);
            Assert.False(cache.TryTake(sibling, out _));
            Assert.True(cache.TryTake(draft.FrameKey, out var restored));
            Assert.Same(draft, restored);
            Assert.Same(draft.Projection, restored.Projection);
            Assert.Same(editedMask, restored.Editor.Mask);
            Assert.Equal(MainWindow.DustView.Mask, restored.View);
            Assert.True(restored.Editor.CanUndo);
            Assert.True(restored.Editor.CanRedo);
            Assert.Single(restored.Editor.History);
            Assert.True(restored.Editor.Redo());
            Assert.Same(nextMask, restored.Editor.Mask);
            Assert.Same(sample, restored.Sample);
            Assert.True(Directory.Exists(sample.Workspace));
            Assert.Equal(0, cache.Count);

            cache.Put(restored.FrameKey, restored);
            Assert.True(cache.Discard(restored.FrameKey));
            Assert.False(Directory.Exists(sample.Workspace));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Draft_freshness_checks_source_geometry_applied_mask_and_workspace()
    {
        string root = Directory.CreateTempSubdirectory("dust-stash-").FullName;
        try
        {
            var draft = CreateDraft(root);
            string path = ((RollFrame)draft.FrameKey).Path;
            string? appliedHash = draft.AppliedMaskHash;
            Assert.True(draft.IsCurrent(path, draft.Geometry, appliedHash));
            Assert.False(draft.IsCurrent(path, null, appliedHash));
            Assert.False(draft.IsCurrent(path, draft.Geometry with { Turns = 1 }, appliedHash));
            Assert.False(draft.IsCurrent(path, draft.Geometry, null));
            Assert.False(draft.IsCurrent(path, draft.Geometry, "different mask"));
            Assert.True((draft with { AppliedMaskHash = null }).IsCurrent(path, draft.Geometry, null));

            Directory.Delete(draft.Workspace!);
            Assert.False(draft.IsCurrent(path, draft.Geometry, appliedHash));
            var withoutWorkspace = draft with { Workspace = null };
            Assert.True(withoutWorkspace.IsCurrent(path, draft.Geometry, appliedHash));
            File.AppendAllText(path, "changed");
            Assert.False(withoutWorkspace.IsCurrent(path, draft.Geometry, appliedHash));
            File.Delete(path);
            Assert.False(withoutWorkspace.IsCurrent(path, draft.Geometry, appliedHash));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Draft_cache_evicts_the_least_recently_stashed_frame_and_releases_replacements_once()
    {
        var released = new List<object>();
        var cache = new DustReviewDraftCache<object, object>(2, released.Add);
        object first = new(), second = new(), third = new();
        object a = new(), b = new(), c = new(), replacement = new();
        cache.Put(first, a);
        cache.Put(second, b);
        cache.Put(first, a);
        Assert.Empty(released);

        cache.Put(third, c);
        Assert.Same(b, Assert.Single(released));
        Assert.False(cache.TryTake(second, out _));
        cache.Put(first, replacement);
        Assert.Equal(new[] { b, a }, released);
        Assert.Equal(new[] { c, replacement }, cache.Values);
        Assert.Equal(2, cache.Count);

        cache.Clear();
        cache.Clear();
        Assert.Equal(new[] { b, a, c, replacement }, released);
        Assert.Empty(cache.Values);
    }

    [Fact]
    public void Draft_cache_prunes_removed_frames_and_retains_keys_using_its_comparer()
    {
        var released = new List<object>();
        var cache = new DustReviewDraftCache<string, object>(3, released.Add, StringComparer.OrdinalIgnoreCase);
        object removed = new(), retained = new();
        cache.Put("removed", removed);
        cache.Put("retained", retained);

        cache.RetainOnly(["RETAINED", "incoming"]);
        Assert.Same(removed, Assert.Single(released));
        Assert.False(cache.Discard("removed"));
        Assert.Same(retained, Assert.Single(cache.Values));
        Assert.True(cache.TryTake("RETAINED", out var draft));
        Assert.Same(retained, draft);
        Assert.Single(released);
    }

    [Fact]
    public void Draft_cache_uses_frame_identity_by_default_and_validates_its_constructor()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DustReviewDraftCache<string, object>(0, _ => { }));
        Assert.Throws<ArgumentNullException>(() => new DustReviewDraftCache<string, object>(1, null!));
        var cache = new DustReviewDraftCache<string, object>(2, _ => { });
        string first = new('a', 2), second = new('a', 2);
        Assert.Equal(first, second);
        Assert.NotSame(first, second);
        cache.Put(first, new object());
        cache.RetainOnly([second]);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Repeated_review_changes_leave_the_saved_dust_layer_and_undo_version_intact()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var original = new DustMask(64, 48, (0, 0, 1, 1), [new(10, 10, 15)]);
        var proposed = new DustMask(64, 48, (0, 0, 1, 1), [new(20, 20, 25)]);
        var adjusted = new DustMask(64, 48, (0, 0, 1, 1), [new(20, 20, 23)]);
        using var vm = new MainViewModel();
        typeof(MainViewModel).GetMethod("LoadParams", flags)!.Invoke(vm,
            [new FrameParams { AutomaticDustMask = original, DustEnabled = false }]);
        FrameParams Saved() => (FrameParams)typeof(MainViewModel).GetMethod("BuildParams", flags)!.Invoke(vm, null)!;
        var editVersion = typeof(MainViewModel).GetField("_editVersion", flags)!;
        object? beforeVersion = editVersion.GetValue(vm);

        foreach (DustMask? selection in new DustMask?[] { proposed, null, adjusted, null, adjusted })
        {
            vm.SetDustReviewPreview(selection, refresh: false);
            var stored = Saved();
            var preview = vm.WithDustReviewPreview(stored);
            Assert.Same(selection ?? original, preview.AutomaticDustMask);
            Assert.Equal(selection is not null, preview.DustEnabled);
            Assert.Same(original, stored.AutomaticDustMask);
            Assert.Equal(original.ContentHash, vm.AppliedAutomaticDustHash());
            Assert.False(stored.DustEnabled);
            Assert.Same(original, Saved().AutomaticDustMask);
            Assert.Equal(beforeVersion, editVersion.GetValue(vm));
        }
        vm.SetDustReviewPreview(null, refresh: false);
        Assert.Same(original, vm.WithDustReviewPreview(Saved()).AutomaticDustMask);
    }

    [Fact]
    public void Before_view_suppresses_manual_and_automatic_repairs_without_changing_saved_settings()
    {
        using var vm = new MainViewModel();
        var original = new DustMask(64, 48, (0, 0, 1, 1), [new(10, 10, 15)]);
        var stored = new FrameParams
        {
            DustEnabled = true, AutomaticDustMask = original,
            DustSpots = [new DustSpot(.5, .5, .02)],
        };
        vm.SetDustReviewPreview(null, refresh: false, before: true);
        FrameParams before = vm.WithDustReviewPreview(stored);
        Assert.False(before.DustEnabled);
        Assert.True(stored.DustEnabled);
        Assert.Same(original, stored.AutomaticDustMask);
        Assert.Single(stored.DustSpots);
        vm.SetDustReviewPreview(null, refresh: false);
        Assert.Same(stored, vm.WithDustReviewPreview(stored));
    }

    [Fact]
    public void Candidate_zero_remains_visible_after_rotation_and_crop_excludes_the_other_candidate()
    {
        var key = new DustReviewProjection.GeometryKey(80, 60, null, null, null, 0,
            1, false, false, 0, (0, 0, 1, .5));
        var runs = Enumerable.Range(13, 5)
            .Select(y => new PureNegComponent.CandidateRun(0, new(y, 13, 18)))
            .Concat(Enumerable.Range(38, 5).Select(y => new PureNegComponent.CandidateRun(17, new(y, 58, 63))))
            .ToArray();
        var projection = new DustReviewProjection(key, 80, 60, (0, 0, 1, 1), runs);
        Assert.Equal(60, projection.Width);
        Assert.Equal(40, projection.Height);
        Assert.Equal(0, Assert.Single(projection.VisibleIds));
        var selected = new DustMask(80, 60, (0, 0, 1, 1), runs.Select(run => run.Run).OrderBy(run => run.Y).ThenBy(run => run.Start));
        var empty = new DustMask(80, 60, (0, 0, 1, 1), []);
        Assert.NotEqual(projection.MakeOverlay(selected), projection.MakeOverlay(empty));
    }

    private static MainWindow.DustReviewDraft CreateDraft(string root)
    {
        string source = Path.Combine(root, "frame.tiff");
        File.WriteAllText(source, "original scan");
        string workspace = Directory.CreateDirectory(Path.Combine(root, "review")).FullName;
        var mask = new DustMask(64, 48, (0, 0, 1, 1), [new(10, 10, 15)]);
        var input = new MainViewModel.PureNegInput(SourceStamp.Capture(source), mask.Width, mask.Height, mask.Bounds);
        var geometry = new DustReviewProjection.GeometryKey(mask.Width, mask.Height, null, null, null, 0,
            0, false, false, 0, null);
        var runs = mask.EnumerateRuns().Select(run => new PureNegComponent.CandidateRun(0, run)).ToArray();
        var projection = new DustReviewProjection(geometry, mask.Width, mask.Height, mask.Bounds, runs);
        return new(new RollFrame(source), input, geometry, projection, new(mask),
            Workspace: workspace, AppliedMaskHash: mask.ContentHash);
    }
}
