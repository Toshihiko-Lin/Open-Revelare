using System.Text.Json.Nodes;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class WorkflowIsolationAndCalibrationModelTests
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;

    [Theory]
    [InlineData(RenderWorkflowMode.Modern)]
    [InlineData(RenderWorkflowMode.CinemaDi)]
    public void Dormant_modes_do_not_change_pixels_or_recipes(RenderWorkflowMode mode)
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { RenderWorkflow = mode, BlackPoint = .1, Highlights = .2, CurvePointsM = [(.4, .6)] };
        var source = DiV3PipelineTests.Negative();
        var expected = Pipeline.Render(source, p, Di, cmm);
        var other = new FinishAdjustments { WhitePoint = .7, Shadows = .8, CurvePointsG = [(.3, .8)] };
        p.DarkroomSettings = new() { PaperStock = "paper", PaperGrade = 5, Finish = other.Clone() };
        if (mode == RenderWorkflowMode.Modern)
            p.CinemaDiSettings = new() { PrintExposureEv = .9, PrinterLights = [1, 2, 3],
                PrintContrast = 1, PrintLut = "missing.cube", Finish = other };
        else
            p.ModernSettings = new() { ExposureEv = -1, WbGains = [1, 2, 3], Contrast = .7, Vibrance = -.9, Finish = other };
        var actual = Pipeline.Render(source, p, Di, cmm);
        Assert.Equal(expected.Fingerprint, actual.Fingerprint);
        Assert.Equal(expected.Recipe, actual.Recipe);
        Assert.Equal(expected.Pixels.Data.Select(BitConverter.SingleToInt32Bits), actual.Pixels.Data.Select(BitConverter.SingleToInt32Bits));
    }

    [Theory]
    [InlineData(ColorPipelineVersion.LegacyV1, false)]
    [InlineData(ColorPipelineVersion.ManagedV2, false)]
    [InlineData(Di, true)]
    public void Frozen_pipelines_always_read_the_original_finish(ColorPipelineVersion version, bool positive)
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { IsPositiveFilm = positive, BlackPoint = .1, Contrast = -.2, PrintLut = "or.vision2383.d65" };
        var source = DiV3PipelineTests.Negative();
        var expected = Pipeline.Render(source, p, version, cmm);
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        p.BlackPoint = .6;
        p.PrintContrast = 1;
        p.Vibrance = .8;
        var result = Pipeline.Render(source, p, version, cmm);
        Assert.Equal(expected.Pixels.Data, result.Pixels.Data);
        Assert.Equal(expected.Fingerprint, result.Fingerprint);
        var data = new Project.Data { ColorPipelineVersion = version, Frames = [new() { Params = p, SourcePath = "negative.tif" }] };
        var frame = ProjectCodec.BuildJson(data)["frames"]![0]!;
        Assert.Equal(.1, frame["black_point"]!.GetValue<double>());
        foreach (var key in new[] { "modern", "cinema_di", "darkroom", "print_contrast", "vibrance" })
            Assert.Null(frame[key]);
        if (!positive) Assert.Null(frame["render_workflow"]);
    }

    [Fact]
    public void Roll_and_rescue_are_independent_of_grades_and_survive_snapshot_and_file_round_trip()
    {
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.Darkroom, Vibrance = -.2, PrintContrast = .65 };
        p.ModernSettings.Finish.CurvePointsR = [(.1, .25)];
        p.CinemaDiSettings.Finish.Shadows = .4;
        p.DarkroomSettings = new() { PaperStock = "fiber", PaperGrade = -1, PaperPreflash = .04,
            PaperSurfaceMatte = .2, BwToning = "sepia", EnlargerLogExposure = [.1, -.2, .34] };
        p.CurvePointsM = [(.2, .12), (.8, .76)];
        var meta = new Project.RollMeta { RollWorkflow = p.RenderWorkflow, RollCalibration = new()
        {
            Baseline = new() { DMinPerChannel = [.1, .2, .3], UseC41Crosstalk = true, Source = "roll" },
            Revision = 8, CalibrationLocked = true, HealthSummary = "good",
        } };
        var frame = new Project.Frame { Params = p, PhysicalFrameId = "frame-02", SourcePath = "image.tif",
            CalibrationOverride = new() { BaseRevision = 7, Reason = "fog", Calibration = new()
            {
                DMinPerChannel = [.15, .3, .45], ChromaChannelScale = [1.5, 1, .8],
                SprocketThreshold = null, SprocketEnabled = true, Source = "custom",
            } } };
        var snapshot = ProjectCodec.Snapshot(new Project.Data { Meta = meta, Frames = [frame] });
        p.CurvePointsM.Clear();
        frame.CalibrationOverride.Calibration.DMinPerChannel[0] = .99;
        meta.RollCalibration.Baseline.DMinPerChannel[0] = .99;
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.ncproj");
        try
        {
            Project.Save(path, snapshot);
            var data = Project.Load(path);
            var loaded = Assert.Single(data.Frames);
            Assert.Equal("frame-02", loaded.PhysicalFrameId);
            Assert.Equal(8, data.Meta.RollCalibration!.Revision);
            Assert.True(data.Meta.RollCalibration.CalibrationLocked);
            Assert.Equal("good", data.Meta.RollCalibration.HealthSummary);
            Assert.Equal(7, loaded.CalibrationOverride!.BaseRevision);
            Assert.Equal("fog", loaded.CalibrationOverride.Reason);
            Assert.Same(loaded.CalibrationOverride, loaded.Params.CalibrationOverride);
            Assert.Equal("custom", Project.ResolveEffectiveCalibration(data.Meta, loaded).Source);
            Assert.Equal(RenderWorkflowMode.Darkroom, data.Meta.RollWorkflow);
            var q = loaded.Params;
            Assert.Equal(RenderWorkflowMode.Darkroom, q.RenderWorkflow);
            Assert.Equal(.65, q.PrintContrast);
            Assert.Equal(-.2, q.Vibrance);
            Assert.Equal((.1, .25), Assert.Single(q.ModernSettings.Finish.CurvePointsR));
            Assert.Equal(.4, q.CinemaDiSettings.Finish.Shadows);
            Assert.Equal((.2, .12), q.CurvePointsM[0]);
            Assert.Equal("fiber", q.DarkroomSettings.PaperStock);
            Assert.Equal(new[] { .1, -.2, .34 }, q.DarkroomSettings.EnlargerLogExposure);
            using var cmm = new LittleCmsEngine();
            var source = DiV3PipelineTests.Negative();
            var print = Pipeline.Render(source, q, Di, cmm);
            Assert.Contains("kodak-endura-premier", print.Recipe.GamutPolicy);
            Assert.Equal("fiber", q.DarkroomSettings.PaperStock);
            var paper = EffectiveFrameParameters.Resolve(q, Di, data.Meta.RollCalibration);
            Assert.Equal(.15, paper.DMinPerChannel[0]);
            Assert.Equal(Pipeline.Render(source, paper, Di, cmm).Fingerprint, print.Fingerprint);
            q.RenderWorkflow = RenderWorkflowMode.Modern;
            var effective = EffectiveFrameParameters.Resolve(q, Di, data.Meta.RollCalibration);
            Assert.Equal(.15, effective.DMinPerChannel[0]);
            Assert.Null(effective.SprocketThreshold);
            Assert.Equal(Pipeline.Render(source, effective, Di, cmm).Fingerprint, Pipeline.Render(source, q, Di, cmm).Fingerprint);
            loaded.CalibrationOverride = q.CalibrationOverride = null;
            Assert.Equal("roll", Project.ResolveEffectiveCalibration(data.Meta, loaded).Source);
            Assert.Equal(.1, EffectiveFrameParameters.Resolve(q, Di, data.Meta.RollCalibration).DMinPerChannel[0]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("native", RenderWorkflowMode.Modern)]
    [InlineData("standard", RenderWorkflowMode.Modern)]
    [InlineData("modern", RenderWorkflowMode.Modern)]
    [InlineData("cinema_di", RenderWorkflowMode.CinemaDi)]
    [InlineData("darkroom", RenderWorkflowMode.Darkroom)]
    public void Early_v6_routes_flat_finish_and_honors_the_roll(string name, RenderWorkflowMode mode)
    {
        var root = JsonNode.Parse("""{"version":6,"color_pipeline_version":3,"roll_meta":{},"frames":[{"filename":"f","shadows":0.42}]}""")!;
        Project.Data Read() => ProjectCodec.DeserializeJson(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()), "test.ncproj");
        root["frames"]![0]!["render_workflow"] = name;
        var data = Read();
        Assert.Equal(mode, data.Meta.RollWorkflow);
        var cinema = data.Frames[0].Params.CinemaDiSettings;
        Assert.True(cinema.DigitalInitialized);
        Assert.Equal(mode == RenderWorkflowMode.CinemaDi, cinema.LegacyDigital);
        Assert.Equal(mode == RenderWorkflowMode.CinemaDi ? DigitalCinemaDrt.ClassicV1 : DigitalCinemaDrt.Aces2V1,
            cinema.DigitalDrt);
        Assert.Equal(.42, data.Frames[0].Params.Shadows);
        root["roll_meta"]!["render_workflow"] = "cinema_di";
        Assert.Equal(.42, Read().Frames[0].Params.CinemaDiSettings.Finish.Shadows);
        root["roll_meta"]!["render_workflow"] = "DI";
        Assert.Throws<InvalidDataException>(() => Read());
    }

    [Theory]
    [InlineData("cinema_di", RenderWorkflowMode.Modern, DigitalCinemaDrt.ClassicV1)]
    [InlineData("darkroom", RenderWorkflowMode.CinemaDi, DigitalCinemaDrt.Aces2V1)]
    public void V6_workflow_change_persists_the_engine_on_reopen(string workflow, RenderWorkflowMode next, DigitalCinemaDrt engine)
    {
        var root = JsonNode.Parse("""{"version":6,"color_pipeline_version":3,"roll_meta":{},"frames":[{"filename":"f"}]}""")!;
        root["roll_meta"]!["render_workflow"] = workflow;
        Project.Data Read(JsonNode json) => ProjectCodec.DeserializeJson(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()), "test.ncproj");
        var roll = Read(root);
        Assert.Equal(6, (int)ProjectCodec.BuildJson(roll)["version"]!);
        roll.Meta.RollWorkflow = roll.Frames[0].Params.RenderWorkflow = next;
        var saved = ProjectCodec.BuildJson(roll);
        Assert.Equal(7, (int)saved["version"]!);
        Assert.Equal(engine, Read(saved).Frames[0].Params.CinemaDiSettings.DigitalDrt);
    }

    [Fact]
    public void Monochrome_collapses_all_channel_controls_on_a_copy_and_validation_checks_ranges()
    {
        var p = new FrameParams { Monochrome = true, Vibrance = 1, PrinterLights = [1, 2, 3] };
        foreach (var mode in new[] { RenderWorkflowMode.Modern, RenderWorkflowMode.CinemaDi, RenderWorkflowMode.Darkroom })
        {
            p.RenderWorkflow = mode;
            p.CurvePointsB.Add((.2, .3));
        }
        var copy = Monochrome.Collapse(p);
        Assert.Equal(0, copy.Vibrance);
        Assert.Equal(1, p.Vibrance);
        foreach (var finish in new[] { copy.ModernSettings.Finish, copy.CinemaDiSettings.Finish, copy.DarkroomSettings.Finish })
            Assert.True(finish.IsNeutral);
        Assert.Single(p.CurvePointsB);
        p.PrintContrast = 1.01;
        Assert.Throws<ArgumentOutOfRangeException>(p.Validate);
        p.PrintContrast = 0;
        p.Vibrance = double.NaN;
        Assert.Throws<ArgumentException>(p.Validate);
        p.Vibrance = 0;
        p.DarkroomSettings.PaperPreflash = .11;
        Assert.Throws<ArgumentOutOfRangeException>(p.Validate);
    }
}
