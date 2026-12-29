using OpenRevelare.Core;
using OpenRevelare.ColorManagement;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class DigitalCreativeLutTests : IDisposable
{
    private const ColorPipelineVersion Di = ColorPipelineVersion.DiV3;
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("creative-");
    private readonly LittleCmsEngine _cmm = new();
    private string FilePath => Path.Combine(_dir.FullName, "look.cube");
    private static readonly float[] Film = [.07834f, .051f, .13f, .3f, .28f, .26f];
    private static FrameParams Digital() => new() { RenderWorkflow = RenderWorkflowMode.CinemaDi, CinemaDiSettings = new() };
    private static string Cube(string header, string row = "0.55 0.46 0.42") =>
        header + "\nTITLE \"Blue hour\"\nLUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat(row, 8));

    private void Attach(FrameParams p, string encoding)
    {
        File.WriteAllText(FilePath, Cube($"# Input: {encoding}\n# Display: {encoding}"));
        var lut = CubeLut.Load(FilePath);
        p.CinemaDiSettings.DigitalCreativeContract = PrintLuts.ConfirmCreativeImport(lut, lut.InputEncoding, lut.OutputEncoding);
        p.CinemaDiSettings.DigitalCreativeLut = FilePath;
    }

    private RenderedFrame Render(FrameParams p) => Pipeline.RenderPreparedFilm(
        new PreparedFilmFrame(new ImageBuffer(2, 1, (float[])Film.Clone()), null, Di), p, Di, _cmm);

    public void Dispose()
    {
        PrintLuts.Forget(FilePath);
        _cmm.Dispose();
        _dir.Delete(true);
    }

    [Theory]
    [InlineData("Cineon Film Log", LutInputEncoding.Cineon)]
    [InlineData("ITU-Rec.709, Gamma 2.4", LutInputEncoding.Rec709)]
    [InlineData("Rec.709", LutInputEncoding.Rec709)]
    [InlineData("Rec709", LutInputEncoding.Rec709)]
    [InlineData("Rec.709 γ2.4", LutInputEncoding.Rec709)]
    [InlineData("sRGB", LutInputEncoding.Srgb)]
    [InlineData("Rec.2100 ST2084", LutInputEncoding.Rec2020Pq)]
    [InlineData("Rec.2020 PQ", LutInputEncoding.Rec2020Pq)]
    public void Inspection_and_import_respect_branch_boundaries(string input, LutInputEncoding encoding)
    {
        File.WriteAllText(FilePath, Cube("# Input: " + input));
        var probe = CubeLut.Inspect(FilePath);
        Assert.Equal(LutProbeStatus.Valid, probe.Status);
        Assert.Equal("Blue hour", probe.Title);
        Assert.Equal(2, probe.Size);
        Assert.Equal(input, probe.DeclaredInputText);
        Assert.Equal(encoding, probe.InputEncoding);
        var cube = CubeLut.Load(FilePath);
        if (probe.IsDeclaredCineon)
        {
            Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmCreativeImport(cube, LutInputEncoding.Srgb, LutOutputEncoding.Srgb));
            Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmCreativeImport(cube, encoding, LutOutputEncoding.Rec709));
        }
        else
        {
            Assert.True(probe.IsDisplayReferredInput);
            Assert.Contains("Cineon", Assert.Throws<InvalidDataException>(() => PrintLuts.Validate(FilePath)).Message);
            Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmImport(cube, true, LutOutputEncoding.Srgb));
            Assert.Null(PrintLuts.Resolve(FilePath));
            var film = Digital();
            film.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
            film.PrintLut = FilePath;
            Assert.Contains("Cineon", Assert.Throws<InvalidDataException>(() =>
                ColorPipeline.PrintLutFor(film, film.ResolvedOutputTarget, Di)).Message);
        }
    }

    [Fact]
    public void Probe_classifies_failures_and_catalog_stocks()
    {
        Assert.Equal(LutProbeStatus.Missing, PrintLuts.Inspect(FilePath).Status);
        var legacy = PrintLuts.Inspect(":kodak-2383");
        Assert.True(legacy.IsBuiltin);
        Assert.False(legacy.IsPairedStock);
        var paired = PrintLuts.Inspect(CinemaDiModeSettings.DefaultStock);
        Assert.True(paired.IsBuiltin);
        Assert.True(paired.IsPairedStock);
        File.WriteAllText(FilePath, "LUT_1D_SIZE 4\n");
        Assert.Equal(LutProbeStatus.Unsupported1D, CubeLut.Inspect(FilePath).Status);
        foreach (string name in new[] { "ARRI LogC", "ACEScct", "S-Log3", "DaVinci Intermediate", "Rec.709 Gamma 2.2" })
        {
            File.WriteAllText(FilePath, Cube("# Input: " + name));
            var probe = CubeLut.Inspect(FilePath);
            Assert.Equal(LutProbeStatus.UnsupportedDeclaredInput, probe.Status);
            Assert.Equal(name, probe.DeclaredInputText);
            Assert.Contains(name, probe.ErrorMessage);
        }
        foreach (string text in new[] { "junk", "LUT_3D_SIZE 2\n1 1 1", Cube("", "0 NaN 1"),
            Cube("DOMAIN_MIN 1 1 1"), Cube("DOMAIN_MAX 1 Infinity 1"), Cube("", "0 1 2 3") })
        {
            File.WriteAllText(FilePath, text);
            var probe = CubeLut.Inspect(FilePath);
            Assert.Equal(LutProbeStatus.InvalidFormat, probe.Status);
            Assert.NotEmpty(probe.ErrorMessage!);
        }
        using var locked = File.Open(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(LutProbeStatus.ReadError, CubeLut.Inspect(FilePath).Status);
    }

    [Fact]
    public void Undeclared_input_requires_a_user_contract_and_both_hashes()
    {
        File.WriteAllText(FilePath, Cube(""));
        var lut = CubeLut.Load(FilePath);
        Assert.False(lut.HasDeclaredInput);
        Assert.Equal(LutInputEncodingSource.ConventionalDefault, lut.InputEncodingSource);
        var known = CubeLut.Load(FilePath, LutInputEncoding.Srgb);
        Assert.Equal(LutInputEncodingSource.CallerSpecified, known.InputEncodingSource);
        var look = PrintLuts.ConfirmCreativeImport(known, LutInputEncoding.Srgb, LutOutputEncoding.Rec709);
        Assert.Equal("user", look.InputOrigin);
        Assert.Equal("user", look.OutputOrigin);
        look.Verify(lut, FilePath);
        var resolved = PrintLuts.ResolveCreative(FilePath, look)!;
        Assert.Equal(LutInputEncoding.Srgb, resolved.InputEncoding);
        Assert.Equal(LutOutputEncoding.Rec709, resolved.OutputEncoding);
        Assert.Equal(LutInputEncoding.Cineon, PrintLuts.Resolve(FilePath)!.InputEncoding);
        Assert.Throws<InvalidDataException>(() => (look with { InputOrigin = "header" }).Verify(lut, FilePath));
        Assert.Throws<InvalidDataException>(() => (look with { LatticeSha256 = new string('0', 64) }).Verify(lut, FilePath));
        Assert.Throws<InvalidDataException>(() => (look with { Input = "Cineon" }).Validate(FilePath));
        Assert.Throws<InvalidDataException>(() => PrintLuts.ConfirmCreativeImport(lut, LutInputEncoding.Rec2020Pq, LutOutputEncoding.Rec2020Pq, 203));
        File.AppendAllText(FilePath, "\n# revision");
        Assert.Throws<InvalidDataException>(() => look.Verify(CubeLut.Load(FilePath), FilePath));
    }

    [Theory]
    [InlineData("Rec.709 Gamma 2.4")]
    [InlineData("sRGB")]
    public void Sdr_blends_display_codes_before_trim_and_stands_aside_for_hdr(string encoding)
    {
        var p = Digital();
        p.OutputSpace = (encoding == "sRGB" ? ColorSpaces.Srgb : ColorSpaces.Rec709).Name;
        var pure = Render(p);
        Attach(p, encoding);
        var di = p.CinemaDiSettings;
        di.DigitalCreativeLutStrength = 0;
        Assert.Equal(pure.Fingerprint, Render(p).Fingerprint);
        Assert.Equal(pure.Pixels.Data, Render(p).Pixels.Data);
        di.DigitalCreativeLutStrength = .5;
        var modern = Render(p);
        di.Aces2Reference = Aces2ReferenceMode.CinemaReference;
        var cinema = Render(p);
        Assert.NotEqual(modern.Fingerprint, cinema.Fingerprint);
        Assert.NotEqual(modern.Pixels.Data, cinema.Pixels.Data);
        di.Aces2Reference = Aces2ReferenceMode.ModernDisplay;
        di.Finish.BlackPoint = .04;
        foreach (double weight in new[] { .5, 1 })
        {
            di.DigitalCreativeLutStrength = weight;
            var expected = (float[])pure.Pixels.Data.Clone();
            float[] post = [.55f, .46f, .42f];
            for (int i = 0; i < expected.Length; i++) expected[i] += (post[i % 3] - expected[i]) * (float)weight;
            Stage2.ApplyManagedAfterTargetEncoding(expected, p, p.ResolvedOutputSpace, Di);
            AssertClose(expected, Render(p).Pixels.Data);
        }
        p.HdrPeakNits = 1000;
        var hdr = Render(p);
        var companion = Render(p.SdrRendition(version: Di));
        di.DigitalCreativeLutStrength = 0;
        Assert.Equal(hdr.Fingerprint, Render(p).Fingerprint);
        Assert.Equal(companion.Fingerprint, Render(p.SdrRendition(version: Di)).Fingerprint);
    }

    [Fact]
    public void Classic_uses_the_look_only_in_the_digital_branch()
    {
        var p = Digital();
        p.CinemaDiSettings.DigitalDrt = DigitalCinemaDrt.ClassicV1;
        p.OutputSpace = ColorSpaces.Srgb.Name;
        var original = Render(p);
        Attach(p, "sRGB");
        AssertClose([.55f, .46f, .42f, .55f, .46f, .42f], Render(p).Pixels.Data);
        p.CinemaDiSettings.DigitalCreativeLutStrength = 0;
        Assert.Equal(original.Fingerprint, Render(p).Fingerprint);
        p.CinemaDiSettings.SwitchBranch(CinemaDiRenderBranch.FilmPrint);
        var print = Render(p);
        p.CinemaDiSettings.DigitalCreativeLutStrength = 1;
        File.Delete(FilePath);
        Assert.Equal(print.Fingerprint, Render(p).Fingerprint);
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, -.1, 1.1 })
        {
            p.CinemaDiSettings.DigitalCreativeLutStrength = invalid;
            Assert.ThrowsAny<ArgumentException>(p.CinemaDiSettings.Validate);
        }
    }

    [Theory]
    [InlineData(Aces2ReferenceMode.ModernDisplay)]
    [InlineData(Aces2ReferenceMode.CinemaReference)]
    public void Pq_blends_absolute_codes_before_trim_and_derives_the_matched_template(Aces2ReferenceMode mode)
    {
        var p = Digital();
        var pure = Render(p);
        Attach(p, "Rec.2020 PQ");
        Assert.Equal(pure.Fingerprint, Render(p).Fingerprint);
        p.CinemaDiSettings.Aces2Reference = mode;
        p.HdrPeakNits = 600;
        p.CinemaDiSettings.DigitalCreativeLutStrength = .5;
        p.ActiveFinish.BlackPoint = .02;
        var master = Render(p);
        var expected = (float[])Film.Clone();
        LogEncoding.ToCineonDi(expected, p);
        bool relative = mode == Aces2ReferenceMode.ModernDisplay;
        Aces2Output.RenderRec2020Linear(expected, relative ? 100d * p.ResolvedOutputTarget.HighlightHeadroom : 600,
            relative ? Aces2Output.ModernDisplaySceneGain : 1d);
        float white = relative ? OutputTarget.ReferenceWhiteNits : 100f;
        float[] post = [.55f, .46f, .42f];
        for (int i = 0; i < expected.Length; i++)
            expected[i] = (Pq.FromNits(expected[i] * white) + post[i % 3]) / 2;
        Pq.DecodeToCarrier(expected, OutputTarget.ReferenceWhiteNits);
        PrintStockCatalog.MapPeak(expected, 1000, p.ResolvedOutputTarget);
        var basePixels = (float[])expected.Clone();
        OutputRender.Convert(expected, ColorSpaces.Rec2020, ColorSpaces.Srgb, GamutMapping.PreserveExtended);
        Stage2.ApplyManagedToExtendedTarget(expected, p, p.ResolvedOutputTarget.HighlightHeadroom, Di);
        HighlightRolloff.BoundBt2020(expected, p.ResolvedOutputTarget.HighlightHeadroom);
        AssertClose(expected, master.Pixels.Data);
        var sdr = p.SdrRendition(version: Di);
        Assert.Equal(600, sdr.DerivedFromPeakNits);
        PrintStockCatalog.MapPeak(basePixels, 600, sdr.ResolvedOutputTarget);
        OutputRender.Convert(basePixels, ColorSpaces.Rec2020, ColorSpaces.Srgb, GamutMapping.Desaturate);
        OutputRender.Encode(basePixels, ColorSpaces.Srgb);
        Stage2.ApplyManagedAfterTargetEncoding(basePixels, sdr, ColorSpaces.Srgb, Di);
        var template = Render(sdr);
        AssertClose(basePixels, template.Pixels.Data);
        var matched = HdrGainMap.ColourMatchedSdrBase(template, master, ColorSpaces.Srgb);
        Assert.All(matched.Pixels.Data, x => Assert.InRange(x, 0, 1));
    }

    private static void AssertClose(float[] expected, float[] actual)
    {
        for (int i = 0; i < expected.Length; i++) Assert.InRange(Math.Abs(expected[i] - actual[i]), 0, .00003f);
    }

    [Fact]
    public void Reference_roundtrips_and_migrates_legacy_white_settings()
    {
        var p = Digital();
        string path = Path.Combine(_dir.FullName, "white.ncproj");
        var sdr = Render(p);
        p.CinemaDiSettings.Aces2Reference = Aces2ReferenceMode.CinemaReference;
        Assert.NotEqual(sdr.Fingerprint, Render(p).Fingerprint);
        p.HdrPeakNits = 1000;
        Project.Save(path, new Project.Data { Frames = [new() { Params = p, SourcePath = FilePath }] });
        var saved = File.ReadAllText(path);
        Assert.Contains("aces2_reference", saved);
        Assert.Contains("cinema_reference", saved);
        Assert.DoesNotContain("hdr_white_mode", saved);
        Assert.Equal(Aces2ReferenceMode.CinemaReference, Project.Load(path).Frames[0].Params.CinemaDiSettings.Aces2Reference);
        var json = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
        var di = json["frames"]![0]!["cinema_di"]!.AsObject();
        di.Remove("aces2_reference");
        di["hdr_white_mode"] = "absolute_cinema";
        File.WriteAllText(path, json.ToJsonString());
        Assert.Equal(Aces2ReferenceMode.CinemaReference, Project.Load(path).Frames[0].Params.CinemaDiSettings.Aces2Reference);
        di["aces2_reference"] = "modern_display";
        File.WriteAllText(path, json.ToJsonString());
        Assert.Equal(Aces2ReferenceMode.ModernDisplay, Project.Load(path).Frames[0].Params.CinemaDiSettings.Aces2Reference);
        di.Remove("aces2_reference");
        di.Remove("hdr_white_mode");
        di["scene_adapter"] = NegativeSceneAdapter.LegacyRec709Id;
        File.WriteAllText(path, json.ToJsonString());
        var relative = Project.Load(path).Frames[0].Params;
        Assert.Equal(Aces2ReferenceMode.ModernDisplay, relative.CinemaDiSettings.Aces2Reference);
        Assert.NotEqual(RenderParametersKey.Controls(p, Di), RenderParametersKey.Controls(relative, Di));
        Assert.NotEqual(Render(p).Fingerprint, Render(relative).Fingerprint);
        di["scene_adapter"] = "unknown";
        File.WriteAllText(path, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => Project.Load(path));
    }

    [Fact]
    public async Task V7_roundtrip_archive_and_render_identity_follow_the_effective_look()
    {
        var p = Digital();
        string project = Path.Combine(_dir.FullName, "grade.ncproj"), image = Path.Combine(_dir.FullName, "neg.tif");
        File.WriteAllBytes(image, [1]);
        var roll = new Project.Data { Frames = [new() { Params = p, SourcePath = image }] };
        Project.Save(project, roll);
        Assert.DoesNotContain("digital_creative", File.ReadAllText(project));
        var original = Render(p);
        Assert.Equal(original.Fingerprint, Render(Project.Load(project).Frames[0].Params).Fingerprint);
        Attach(p, "sRGB");
        var full = Render(p);
        Assert.IsType<RenderTransformIdentity.Creative>(full.Recipe.TransformIdentity);
        Assert.NotEqual(original.Fingerprint, full.Fingerprint);
        string key = RenderParametersKey.Controls(p, Di);
        p.CinemaDiSettings.DigitalCreativeLutStrength = .35;
        Assert.NotEqual(key, RenderParametersKey.Controls(p, Di));
        Assert.NotEqual(full.Fingerprint, Render(p).Fingerprint);
        Project.Save(project, roll);
        var saved = Project.Load(project);
        Assert.Equal(7, saved.LoadedFormatVersion);
        Assert.Equal(Render(p).Fingerprint, Render(saved.Frames[0].Params).Fingerprint);
        Assert.Contains(ProjectDependencies.Inspect(saved), e => e.Required && e.Path == FilePath);
        var copy = Project.Load(await ProjectArchive.CreateAsync(saved, Path.Combine(_dir.FullName, "copy")));
        var archived = copy.Frames[0].Params;
        Assert.NotEqual(FilePath, archived.CinemaDiSettings.DigitalCreativeLut);
        Assert.Equal(Render(p).Pixels.Data, Render(archived).Pixels.Data);
        PrintLuts.Forget(archived.CinemaDiSettings.DigitalCreativeLut);
        File.AppendAllText(FilePath, "\n# revision");
        await Assert.ThrowsAsync<IOException>(() => ProjectArchive.CreateAsync(saved, Path.Combine(_dir.FullName, "bad")));
    }
}
