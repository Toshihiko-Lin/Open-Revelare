using System.Security.Cryptography;
using OpenRevelare.Core;
using OpenRevelare.Gui.ViewModels;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class AutoCropWorkflowTests
{
    [Theory]
    [InlineData(FilmCropMode.ImageArea)]
    [InlineData(FilmCropMode.WithSprockets)]
    public async Task Roll_can_apply_an_occluded_hole_frame_with_one_undo(FilmCropMode mode)
    {
        string directory = Path.Combine(TestDataIsolation.Root, "auto-crop-occluded-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var frames = new List<Project.Frame>();
        for (int i = 0; i < 4; i++)
        {
            string path = Path.Combine(directory, $"frame{i}.tif");
            TiffIO.ExportTiff16(i == 3 ? FilmCropFixture.HiddenOutwardHoles(true, true) : FilmCropFixture.Perforated(true), path);
            frames.Add(new() { SourcePath = path });
        }
        string project = Path.Combine(directory, "roll.ncproj");
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.True(vm.HasImage);
        await vm.AutoCrop135Async(mode, wholeRoll: true);
        Assert.All(vm.Frames, f => Assert.NotNull(f.Params.CropRect));
        Assert.Contains("整卷互校", vm.Frames[3].Params.AutoCropReviewReason);
        var crop = vm.Frames[3].Params.CropRect!.Value;
        vm.Undo(); Assert.All(vm.Frames, f => Assert.Null(f.Params.CropRect));
        vm.Redo(); Assert.Equal(crop, vm.Frames[3].Params.CropRect);
    }

    [Fact]
    public async Task Tight_captures_explain_missing_film_and_can_be_retried_as_image_only()
    {
        string directory = Path.Combine(TestDataIsolation.Root, "auto-crop-tight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var frames = new List<Project.Frame>();
        var saved = (X: .2, Y: .2, W: .5, H: .5);
        for (int i = 0; i < 3; i++)
        {
            string path = Path.Combine(directory, $"frame{i}.tif");
            TiffIO.ExportTiff16(FilmCropFixture.TightCapture(false), path);
            frames.Add(new() { SourcePath = path, Params = new() { CropRect = saved } });
        }
        string project = Path.Combine(directory, "roll.ncproj");
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.True(vm.HasImage);
        await vm.AutoCrop135Async(FilmCropMode.WithSprockets, wholeRoll: true);
        Assert.All(vm.Frames, f =>
        {
            Assert.Equal(saved, f.Params.CropRect);
            Assert.Contains("未完整拍入", f.Params.AutoCropReviewReason);
        });
        await vm.AutoCrop135Async(FilmCropMode.ImageArea, wholeRoll: true);
        Assert.All(vm.Frames, f =>
        {
            Assert.NotEqual(saved, f.Params.CropRect);
            var r = f.Params.CropRect!.Value;
            Assert.Equal(1.5, r.W * 400 / (r.H * 290), 8);
        });
        vm.Undo(); Assert.All(vm.Frames, f => Assert.Equal(saved, f.Params.CropRect));
    }

    [Theory]
    [InlineData(FilmCropMode.ImageArea)]
    [InlineData(FilmCropMode.WithSprockets)]
    public async Task Roll_reference_repairs_a_weak_frame_and_is_undoable(FilmCropMode mode)
    {
        string directory = Path.Combine(TestDataIsolation.Root, "auto-crop-reference-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var frames = new List<Project.Frame>();
        for (int i = 0; i < 4; i++)
        {
            string path = Path.Combine(directory, $"frame{i}.tif");
            TiffIO.ExportTiff16(i == 3 ? FilmCropFixture.OneEdge(false) : FilmCropFixture.Perforated(false), path);
            frames.Add(new() { SourcePath = path });
        }
        string project = Path.Combine(directory, "roll.ncproj");
        Project.Save(project, new Project.Data { Meta = new() { InputType = "tiff", TiffIsLinear = true }, Frames = frames });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.True(vm.HasImage);
        await vm.AutoCrop135Async(mode, wholeRoll: true);
        var weak = vm.Frames[3].Params;
        Assert.Contains("整卷互校", weak.AutoCropReviewReason);
        Assert.NotNull(weak.CropRect);
        var crop = weak.CropRect.Value;
        Assert.InRange((crop.X + crop.W / 2) * 640, 329, 331);
        Assert.Equal(mode == FilmCropMode.ImageArea ? 1.5 : 37d / 35, crop.W * 640 / (crop.H * 480), 10);
        vm.Undo(); Assert.All(vm.Frames, f => Assert.Null(f.Params.CropRect));
        vm.Redo(); Assert.Equal(weak.CropRect, vm.Frames[3].Params.CropRect);
        Assert.True(await vm.SaveProjectAsync(project));
        Assert.Contains("整卷互校", Project.Load(project).Frames[3].Params.AutoCropReviewReason);
    }

    // The detector alone cannot protect the live controls, undo snapshots or project writer.
    // Both modes must reach the exported/stored frame rather than just change a preview overlay.
    [Theory]
    [InlineData(false, FilmCropMode.ImageArea)]
    [InlineData(false, FilmCropMode.WithSprockets)]
    [InlineData(true, FilmCropMode.ImageArea)]
    [InlineData(true, FilmCropMode.WithSprockets)]
    public async Task Roll_crops_are_undoable_persisted_and_leave_sources_unchanged(bool positive, FilmCropMode mode)
    {
        string directory = Path.Combine(TestDataIsolation.Root, "auto-crop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "frame.tif"), second = Path.Combine(directory, "frame2.tif");
        TiffIO.ExportTiff16(FilmCropFixture.Perforated(positive), source);
        File.Copy(source, second);
        byte[] original = SHA256.HashData(File.ReadAllBytes(source));
        string project = Path.Combine(directory, "roll.ncproj");
        Project.Save(project, new Project.Data
        {
            Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = new() { new() { SourcePath = source }, new() { SourcePath = second } },
        });
        using var vm = new MainViewModel();
        await vm.OpenProjectAsync(project);
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.True(vm.HasImage);
        Assert.False(vm.IsBusy);
        await vm.AutoCrop135Async(mode, wholeRoll: true);
        Assert.False(vm.IsAutoCropping);
        Assert.All(vm.Frames, f => Assert.NotNull(f.Params.CropRect));
        var crops = vm.Frames.Select(f => f.Params.CropRect).ToArray();
        var crop = crops[0]!.Value;
        Assert.Equal(mode == FilmCropMode.ImageArea ? 1.5 : 37.0 / 35, crop.W * 640 / (crop.H * 480), 10);
        Assert.Equal(crops[0], crops[1]);
        vm.Undo();
        Assert.All(vm.Frames, f => Assert.Null(f.Params.CropRect));
        vm.Redo();
        Assert.Equal(crops, vm.Frames.Select(f => f.Params.CropRect).ToArray());
        Assert.True(await vm.SaveProjectAsync(project));
        Assert.Equal(crops, Project.Load(project).Frames.Select(f => f.Params.CropRect).ToArray());
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(source)));
        Assert.Equal(original, SHA256.HashData(File.ReadAllBytes(second)));

        // A checked target must not also crop the unselected current frame.
        vm.Undo();
        Assert.All(vm.Frames, f => Assert.Null(f.Params.CropRect));
        vm.Frames[1].IsSelected = true;
        await vm.AutoCrop135Async(mode, wholeRoll: true);
        Assert.Null(vm.Frames[0].Params.CropRect);
        Assert.NotNull(vm.Frames[1].Params.CropRect);
        vm.Undo();
        Assert.All(vm.Frames, f => Assert.Null(f.Params.CropRect));
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.StatusText) && vm.IsAutoCropping) vm.CancelAutoCrop();
        };
        await vm.AutoCrop135Async(mode, wholeRoll: true);
        Assert.All(vm.Frames, f => Assert.Null(f.Params.CropRect));
        Assert.False(vm.IsAutoCropping);
    }

    // Frames the detector cannot read must still open on a usable box, because placing the crop
    // by hand from nothing is the part that hurts. A frame that already has a crop keeps it: the
    // guess is a starting point, and re-running the command must not erase manual work.
    [Fact]
    public async Task Unreadable_frames_get_a_guessed_box_but_keep_their_own_crop()
    {
        string directory = Path.Combine(TestDataIsolation.Root, "auto-crop-guess-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string fresh = Path.Combine(directory, "fresh.tif"), edited = Path.Combine(directory, "edited.tif");
        TiffIO.ExportTiff16(FilmCropFixture.Unreadable(), fresh);
        TiffIO.ExportTiff16(FilmCropFixture.Unreadable(), edited);
        string project = Path.Combine(directory, "roll.ncproj");
        var saved = (X: .12, Y: .2, W: .3, H: .2);
        Project.Save(project, new Project.Data
        {
            Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = new()
            {
                new() { SourcePath = fresh },
                new() { SourcePath = edited, Params = new FrameParams { CropRect = saved } },
            },
        });
        using var vm = new MainViewModel { AllowAutoCropSuggestions = true };
        await vm.OpenProjectAsync(project);
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.True(vm.HasImage);
        await vm.AutoCrop135Async(FilmCropMode.ImageArea, wholeRoll: true);

        var guessed = vm.Frames[0].Params.CropRect;
        Assert.NotNull(guessed);
        Assert.Equal(1.5, guessed.Value.W * 640 / (guessed.Value.H * 480), 6);
        Assert.Equal(0, vm.Frames[0].Params.Rotation);      // a guess carries no rotation claim
        Assert.Equal(saved, vm.Frames[1].Params.CropRect);   // manual crop untouched
        Assert.Contains("推测", vm.StatusText);

        // Undo restores the state before the command: no crop for the fresh frame, the hand-made
        // crop for the other one.
        vm.Undo();
        Assert.Null(vm.Frames[0].Params.CropRect);
        Assert.Equal(saved, vm.Frames[1].Params.CropRect);
    }

    // The guess reports the strip's levelling angle, and the frame has to actually receive it —
    // otherwise the box is drawn straight across a tilted film and the user still has to level it.
    [Fact]
    public async Task A_guessed_box_also_straightens_the_frame()
    {
        string directory = Path.Combine(TestDataIsolation.Root, "auto-crop-guess-angle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "tilted.tif");
        TiffIO.ExportTiff16(Geometry.ApplyRotation(FilmCropFixture.Unreadable(), 2), source);
        string project = Path.Combine(directory, "roll.ncproj");
        Project.Save(project, new Project.Data
        {
            Meta = new() { InputType = "tiff", TiffIsLinear = true },
            Frames = new() { new() { SourcePath = source } },
        });
        using var vm = new MainViewModel { AllowAutoCropSuggestions = true };
        await vm.OpenProjectAsync(project);
        for (int i = 0; i < 400 && (vm.IsBusy || vm.RollAnalysisPending); i++) await Task.Delay(25);
        Assert.True(vm.HasImage);
        await vm.AutoCrop135Async(FilmCropMode.ImageArea, wholeRoll: true);

        Assert.NotNull(vm.Frames[0].Params.CropRect);
        // A +2° scan is levelled by about -2°, the same sign a confirmed detection would use.
        Assert.InRange(vm.Frames[0].Params.Rotation, -2.3, -1.7);
        Assert.Contains("推测", vm.StatusText);
    }
}

// Keep these synthetic inputs local so GUI tests run in their own isolated test host.
internal static class FilmCropFixture
{
    internal static ImageBuffer Perforated(bool positive)
    {
        var image = new ImageBuffer(640, 480);
        Array.Fill(image.Data, .9f);
        for (int y = 65; y < 415; y++) for (int x = 0; x < 640; x++)
        {
            bool picture = x >= 150 && x < 510 && y >= 120 && y < 360;
            float value = picture ? .3f + .04f * (float)Math.Sin(x * .04) : positive ? .025f : .65f;
            int i = (y * 640 + x) * 3;
            image.Data[i] = value; image.Data[i + 1] = value * .6f; image.Data[i + 2] = value * .25f;
        }
        // 28.17 mm row separation at 10 px/mm; the old 29.5 mm fixture masked the bug.
        for (int hole = 0; hole < 13; hole++) foreach (double centre in new[] { 99.15, 380.85 })
        {
            int cx = (int)Math.Round(32 + hole * 47.5), cy = (int)Math.Round(centre);
            for (int y = cy - 14; y < cy + 14; y++) for (int x = cx - 10; x < cx + 10 && x < 640; x++)
                for (int c = 0; c < 3; c++) image.Data[(y * 640 + x) * 3 + c] = .9f;
        }
        return image;
    }

    internal static ImageBuffer Unreadable()
    {
        var flat = Perforated(positive: true);
        // The base tone Perforated writes for an unexposed reversal frame, and its channel copies.
        for (int y = 120; y < 360; y++) for (int x = 150; x < 510; x++)
        {
            int p = (y * 640 + x) * 3;
            flat.Data[p] = .025f; flat.Data[p + 1] = .025f * .6f; flat.Data[p + 2] = .025f * .25f;
        }
        return flat;
    }

    internal static ImageBuffer HiddenOutwardHoles(bool positive, bool left)
    {
        var source = Perforated(positive);
        float baseValue = positive ? .025f : .65f;
        for (int y = 65; y < 415; y++) for (int x = 0; x < 640; x++)
        {
            if (!(left ? x < 150 : x >= 510) || source.Data[(y * 640 + x) * 3] < .85f) continue;
            for (int c = 0; c < 3; c++) source.Data[(y * 640 + x) * 3 + c] = baseValue * (c == 0 ? 1 : c == 1 ? .6f : .25f);
        }
        return source;
    }

    internal static ImageBuffer TightCapture(bool positive, double angle = 0)
    {
        var source = Perforated(positive);
        if (angle != 0) source = Geometry.ApplyRotation(source, angle, fill: 0);
        var image = new ImageBuffer(400, 290);
        for (int y = 0; y < image.Height; y++)
            Array.Copy(source.Data, ((y + 96) * source.Width + 130) * 3, image.Data, y * image.Width * 3, image.Width * 3);
        return image;
    }

    internal static ImageBuffer OneEdge(bool positive)
    {
        var image = Perforated(positive);
        float baseValue = positive ? .025f : .65f;
        for (int y = 120; y < 360; y++) for (int x = 150; x < 510; x++)
        {
            double blend = Math.Clamp((x - 390) / 115d, 0, 1);
            for (int c = 0; c < 3; c++)
            {
                double factor = c == 0 ? 1 : c == 1 ? .6 : .25;
                int p = (y * 640 + x) * 3 + c;
                image.Data[p] = (float)(image.Data[p] * (1 - blend) + baseValue * factor * blend);
            }
        }
        return image;
    }
}
