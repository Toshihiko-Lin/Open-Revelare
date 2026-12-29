using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DiV3WaveOneTests
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;
    private static Project.Data Roll(FrameParams p) => new()
    {
        Frames = [new() { Params = p, SourcePath = Path.GetFullPath("negative.tif") }],
    };

    private static Project.Data Read(JsonObject json) => ProjectCodec.DeserializeJson(
        Encoding.UTF8.GetBytes(json.ToJsonString()), Path.GetFullPath("probe.ncproj"));

    // Captured at ac13316 on win-x64 with the pinned CMM. The hash includes every pixel bit.
    [Theory]
    [InlineData("Digital", "a20bfaf2dd558f46581ddfc941bd7ef3359050b7fb78fa4e6f23f07480f38f05")]
    // The Print case now renders through a synthetic SDR-only cube to keep the v6 writer path.
    [InlineData("Print", "f55edea5c67652cf2fdfc4d3fe8d8b7e87cbd3714c9c786266e788772ccc61e4")]
    [InlineData("Paper", "669e10e764512b34ce2e91498c1b6ed74b99f8a7a75f12fb6b04673ed16c39f8")]
    [InlineData("Mono", "0bf548f44d857f93d407eaa44c71fc03ede689bda8c156705a0fbd130975485e")]
    public void Legacy_projects_keep_pixels_fingerprint_and_writer(string mode, string golden)
    {
        using var cmm = new LittleCmsEngine();
        using var cube = mode == "Print" ? new SyntheticPrintCube() : null;
        var p = new FrameParams
        {
            RenderWorkflow = mode is "Digital" or "Print" ? RenderWorkflowMode.CinemaDi : RenderWorkflowMode.Darkroom,
            PrintLut = cube?.Locator ?? "", PrintExposureEv = .3, Shadows = .1, Monochrome = mode == "Mono",
        };
        p.DarkroomSettings.PaperGrade = 2.5;
        p.DarkroomSettings.BwToning = "warm";
        var json = ProjectCodec.BuildJson(Roll(p));
        Assert.Equal(6, (int)json["version"]!);
        var frame = json["frames"]![0]!;
        Assert.Null(frame["cinema_di"]!["render_branch"]);
        Assert.Null(frame["darkroom"]!["black_point_mode"]);
        if (mode == "Print") frame["cinema_di"]!["print_lut"] = ""; // old flat-only relink
        var expected = Pipeline.Render(DiV3PipelineTests.Negative(), p, Di, cmm);
        if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
            System.Runtime.InteropServices.Architecture.X64)
        {
            string fingerprint = Assert.IsType<RenderFingerprint.Computed>(expected.Fingerprint).Sha256Hex;
            Assert.True(fingerprint == golden, $"expected={golden}, actual={fingerprint}");
        }
        for (int version = 2; version <= 6; version++)
        {
            json["version"] = version;
            var roll = Read(json);
            var restored = roll.Frames.Single().Params;
            Assert.Equal(DarkroomBlackPointMode.PaperProof, restored.DarkroomSettings.BlackPointMode);
            Assert.Equal(1, restored.DarkroomSettings.PrePaperContrast);
            Assert.Equal(mode == "Print" ? CinemaDiRenderBranch.FilmPrint : CinemaDiRenderBranch.DigitalCinema,
                restored.CinemaDiSettings.RenderBranch);
            Assert.Equal(6, (int)ProjectCodec.BuildJson(roll)["version"]!);
            var actual = Pipeline.Render(DiV3PipelineTests.Negative(), restored, Di, cmm);
            Assert.Null(actual.Recipe.TransformIdentity);
            Assert.Equal(expected.Pixels.Data, actual.Pixels.Data);
            Assert.Equal(expected.Fingerprint, actual.Fingerprint);
        }
    }

    [Fact]
    public void V7_preserves_both_trims_dormant_relative_resources_and_explicit_tokens()
    {
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, Saturation = .25 };
        var di = p.CinemaDiSettings;
        di.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        Assert.NotSame(di.Finish, di.PrintFinish);
        Assert.Equal(.25, p.Saturation);
        p.Saturation = -.5;
        di.PrintLut = Path.GetFullPath("missing.cube");
        di.SwitchBranch(CinemaDiRenderBranch.DigitalCinema);
        Assert.Equal(.25, p.Saturation);
        var roll = Roll(p);
        roll.UseRelativePaths = true;
        var json = JsonNode.Parse(ProjectCodec.SerializeJson(roll, Environment.CurrentDirectory))!.AsObject();
        Assert.Equal(7, (int)json["version"]!);
        var frame = json["frames"]![0]!;
        Assert.Null(frame["print_lut"]);
        Assert.Equal("missing.cube", (string?)frame["cinema_di"]!["film_print"]!["path"]);
        Assert.Equal("digital_cinema", (string?)frame["cinema_di"]!["render_branch"]);
        Assert.Equal("classic_v1", (string?)frame["cinema_di"]!["digital_drt"]);
        Assert.Equal("paper_proof", (string?)frame["darkroom"]!["black_point_mode"]);
        frame["print_lut"] = "or.vision2383.d65";
        var reopened = Read(json);
        var q = reopened.Frames.Single().Params;
        Assert.Equal(p.PrintLut, q.PrintLut);
        Assert.Equal(.25, q.Saturation);
        Assert.False(ExportDependencyCheck.RequiresPrintLut(q, Di, ExportDeliveryIntent.Finished));
        Assert.False(ProjectDependencies.Inspect(reopened).Single(e => e.Path == p.PrintLut).Required);
        Assert.Empty(EffectiveFrameParameters.Resolve(q, Di).PrintLut);
        q.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        Assert.Equal(-.5, q.Saturation);
        Assert.True(ExportDependencyCheck.RequiresPrintLut(q, Di, ExportDeliveryIntent.Finished));
        Assert.False(ExportDependencyCheck.RequiresPrintLut(q, Di, ExportDeliveryIntent.CineonGraded));
        reopened.Frames[0].Params = new();
        Assert.Equal(7, (int)ProjectCodec.BuildJson(reopened)["version"]!);
        frame["cinema_di"]!["render_branch"] = 0;
        Assert.Throws<JsonException>(() => Read(json));
        frame["cinema_di"]!["render_branch"] = "unknown";
        Assert.Throws<JsonException>(() => Read(json));
        frame["cinema_di"]!["render_branch"] = "digital_cinema";
        frame["darkroom"]!.AsObject().Remove("black_point_mode");
        Assert.Throws<InvalidDataException>(() => Read(json));
    }

    [Fact]
    public void Identity_only_extends_an_effective_finished_transform()
    {
        using var cmm = new LittleCmsEngine();
        var p = new FrameParams { DarkroomSettings = DarkroomModeSettings.ForNewRoll() };
        RenderedFrame Render() => Pipeline.Render(DiV3PipelineTests.Negative(), p, Di, cmm);
        Assert.Null(Render().Recipe.TransformIdentity);
        p.RenderWorkflow = RenderWorkflowMode.Darkroom;
        var a = Render();
        Assert.IsType<RenderTransformIdentity.Paper>(a.Recipe.TransformIdentity);
        var old = a.Recipe with { TransformIdentity = null };
        Assert.NotEqual(a.Fingerprint, RenderFingerprint.ComputeManaged(a.Pixels, a.Encoding, old));
        p.DarkroomSettings.BlackPointMode = DarkroomBlackPointMode.PaperProof;
        Assert.Null(Render().Recipe.TransformIdentity);
        p.DarkroomSettings.PrePaperContrast = 1.1;
        Assert.NotNull(Render().Recipe.TransformIdentity);
        p.OutputIntent = OutputIntent.None;
        Assert.Null(Render().Recipe.TransformIdentity);
        p.RenderWorkflow = RenderWorkflowMode.CinemaDi;
        p.CinemaDiSettings.DigitalDrt = DigitalCinemaDrt.Aces2V1;
        Assert.Null(Render().Recipe.TransformIdentity);
        p.OutputIntent = OutputIntent.Basic;
        Assert.IsType<RenderTransformIdentity.Digital>(Render().Recipe.TransformIdentity);
    }

    [Fact]
    public async Task Archive_checks_the_confirmed_file_even_for_a_dormant_stock()
    {
        var dir = Directory.CreateTempSubdirectory("di-archive-");
        try
        {
            var path = Path.Combine(dir.FullName, "print.cube");
            File.WriteAllText(path, "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat("0 0 0", 8)));
            var p = new FrameParams { PrintLut = path, PrintLutOutput = "Srgb" };
            p.CinemaDiSettings.ExternalContract = PrintLuts.ConfirmImport(PrintLuts.ReadDetached(path), true, LutOutputEncoding.Srgb);
            p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.DigitalCinema);
            var roll = Roll(p);
            roll.Frames[0].SourcePath = Path.Combine(dir.FullName, "image.tif");
            File.WriteAllBytes(roll.Frames[0].SourcePath, [1]);
            var archived = Project.Load(await ProjectArchive.CreateAsync(roll, Path.Combine(dir.FullName, "copy")));
            var stock = archived.Frames[0].Params.CinemaDiSettings;
            Assert.Equal(CinemaDiRenderBranch.DigitalCinema, stock.RenderBranch);
            Assert.NotEqual(path, stock.PrintLut);
            Assert.Equal(p.CinemaDiSettings.ExternalContract, stock.ExternalContract);
            Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(stock.PrintLut));
            File.AppendAllText(path, "\n# changed");
            string destination = Path.Combine(dir.FullName, "changed");
            await Assert.ThrowsAsync<IOException>(() => ProjectArchive.CreateAsync(roll, destination));
            Assert.False(Directory.Exists(destination));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Strict_import_rejects_undeclared_conflicting_and_replaced_resources()
    {
        string path = Path.GetTempFileName();
        try
        {
            CubeLut Load(string header)
            {
                File.WriteAllText(path, header + "\nLUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat("0 0 0", 8)));
                return PrintLuts.ReadDetached(path);
            }
            var plain = Load("");
            const LutOutputEncoding srgb = LutOutputEncoding.Srgb;
            Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmImport(plain, false, srgb));
            Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmImport(plain, true, LutOutputEncoding.Unknown));
            var contract = PrintLuts.ConfirmImport(plain, true, srgb);
            var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, PrintLut = path, PrintLutOutput = "Srgb" };
            p.CinemaDiSettings.ExternalContract = contract;
            var q = Read(ProjectCodec.BuildJson(Roll(p))).Frames[0].Params;
            Assert.Equal(contract, q.CinemaDiSettings.ExternalContract);
            Assert.NotNull(ColorPipeline.PrintLutFor(q, q.ResolvedOutputTarget, Di));
            Load("# Changed");
            PrintLuts.Validate(path);
            Assert.Throws<InvalidDataException>(() => ColorPipeline.PrintLutFor(q, q.ResolvedOutputTarget, Di));
            foreach (string header in new[] { "# Input: Cineon Log\n# Input: LogC", "# Input: Cineon legal range",
                "# Display: sRGB\n# Display: Rec709 gamma 2.4", "# Input: Cineon / Rec.709",
                "# Display : sRGB / Rec709 Gamma 2.4", "# Display : sRGB\n# Display : DCI-P3 Gamma 2.6" })
                Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmImport(Load(header), true, srgb));
        }
        finally { PrintLuts.Forget(path); File.Delete(path); }
    }

    [Fact]
    public void Bundled_print_stock_projects_reopen_after_pack_recalibration()
    {
        var p = new FrameParams { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new() };
        p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        var json = ProjectCodec.BuildJson(Roll(p));
        var filmPrint = json["frames"]![0]!["cinema_di"]!["film_print"]!.AsObject();
        filmPrint["sdr_sha256"] = new string('0', 64);
        filmPrint["hdr_sha256"] = new string('f', 64);

        var reopened = Read(json);
        Assert.Equal("or.vision2383.d65", reopened.Frames[0].Params.PrintLut);
        var resaved = ProjectCodec.BuildJson(reopened)["frames"]![0]!["cinema_di"]!["film_print"]!;
        var pack = PrintStockCatalog.Find("or.vision2383.d65")!;
        Assert.Equal(pack.Sdr.Sha256, (string?)resaved["sdr_sha256"]);
        Assert.Equal(pack.Hdr.Sha256, (string?)resaved["hdr_sha256"]);

        filmPrint["revision"] = PrintStockCatalog.Revision + 1;
        Assert.Throws<InvalidDataException>(() => Read(json));
    }
}
