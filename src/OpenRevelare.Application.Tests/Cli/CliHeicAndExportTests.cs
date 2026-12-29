using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BitMiracle.LibTiff.Classic;
using OpenRevelare.ColorManagement;
using OpenRevelare.Core;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class CliHeicAndExportTests
{
    [Theory]
    [InlineData(null, false, false, false, ".heic")]
    [InlineData(null, true, false, false, ".heic")]
    [InlineData(203, true, false, false, ".heif")]
    [InlineData(812, false, false, false, ".heic")]
    [InlineData(812, true, false, false, ".heic")]
    [InlineData(812, true, true, false, ".heif")]
    [InlineData(null, true, false, true, ".heic")]
    [InlineData(812, true, false, true, ".heic")]
    [InlineData(812, true, true, true, ".heic")]
    public async Task Managed_render_and_cli_choose_the_expected_heic_route(
        int? peak, bool adaptive, bool bench, bool pqLut, string extension)
    {
        var dir = Directory.CreateTempSubdirectory("cli-heic-");
        string lutPath = Path.Combine(dir.FullName, "print.cube");
        try
        {
            string input = WriteInput(dir.FullName);
            string output = Path.Combine(dir.FullName, "output" + extension);
            var args = new List<string> { "-i", input, "-o", output, "--input-linear" };
            var parameters = new FrameParams { HdrPeakNits = peak ?? 0 };
            if (peak is int nits) args.AddRange(["--hdr-peak-nits", nits.ToString(CultureInfo.InvariantCulture)]);
            if (adaptive) args.Add("--heic-adaptive");
            if (bench) args.AddRange(["--bench", "1"]);
            if (pqLut)
            {
                string colour = FormattableString.Invariant($"{Pq.FromNits(510):R} {Pq.FromNits(150):R} {Pq.FromNits(75):R}");
                File.WriteAllText(lutPath, "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat(colour, 8)));
                parameters.RenderWorkflow = RenderWorkflowMode.CinemaDi;
                parameters.PrintLut = lutPath;
                parameters.PrintLutOutput = nameof(LutOutputEncoding.Rec2020Pq);
                args.AddRange(["--print-lut", lutPath, "--lut-input", "cineon-print-density", "--lut-output", parameters.PrintLutOutput]);
            }

            bool hdr = peak > OutputTarget.ReferenceWhiteNits;
            bool gainMap = hdr && adaptive;
            Assert.Equal(hdr, parameters.ResolvedOutputTarget.IsExtended);
            using var cmm = new LittleCmsEngine();
            var working = ManagedCliPipeline.LoadWorking(input, TiffInputAssumptionPolicy.FromExplicitChoice(true, false), cmm);
            var benchmarkMaster = bench ? ManagedCliPipeline.Render(working, parameters, cmm) : null;
            var (master, sdrBase) = ManagedCliPipeline.RenderHeic(working, parameters, cmm, adaptive, benchmarkMaster);
            Assert.Equal(hdr ? NumericRange.Extended : NumericRange.Normalized, master.Encoding.Range);
            if (pqLut) Assert.Equal(hdr, !string.IsNullOrEmpty(master.Recipe.PrintLutIdentity));
            if (bench) Assert.Same(benchmarkMaster, master);
            if (gainMap)
            {
                Assert.NotNull(sdrBase);
                var expected = Pipeline.RenderHdrWithSdrBase(working, parameters, ColorPipelineVersion.DiV3, cmm, ColorSpaces.Srgb);
                Assert.Equal(expected.SdrBase.Encoding, sdrBase.Encoding);
                AssertPixelsEqual(expected.Master, master);
                AssertPixelsEqual(expected.SdrBase, sdrBase);
            }
            else Assert.Null(sdrBase);

            var result = await RunCli(args);
            Assert.True(result.Code == 0, result.Error);
            AssertHeicContainer(File.ReadAllBytes(output), hdr, gainMap);
        }
        finally
        {
            if (pqLut) PrintLuts.Forget(lutPath);
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, ".heic", ColorPipelineVersion.ManagedV2, "scene-linear ACEScg")]
    [InlineData(true, ".heic", ColorPipelineVersion.ManagedV2, "scene-linear ACEScg")]
    [InlineData(true, ".heif", ColorPipelineVersion.ManagedV2, "scene-linear ACEScg")]
    [InlineData(false, ".heic", ColorPipelineVersion.DiV3, "DI Cineon printing density log")]
    public async Task Intermediate_intent_fails_cleanly_for_heic(bool adaptive, string extension,
        ColorPipelineVersion version, string signal)
    {
        var dir = Directory.CreateTempSubdirectory("cli-heic-none-");
        try
        {
            string input = WriteInput(dir.FullName);
            string output = Path.Combine(dir.FullName, "output" + extension);
            var args = new List<string> { "-i", input, "-o", output, "--pipeline-version", version.ToString(), "--intent", "none", "--hdr-peak-nits", "812" };
            if (adaptive) args.Add("--heic-adaptive");
            using var cmm = new LittleCmsEngine();
            var working = ManagedCliPipeline.LoadWorking(input, TiffInputAssumptionPolicy.FromExplicitChoice(false, false), cmm, version);
            var parameters = new FrameParams { OutputIntent = OutputIntent.None, HdrPeakNits = 812 };
            var ex = Assert.Throws<ArgumentException>(() => ManagedCliPipeline.RenderHeic(working, parameters, cmm, adaptive, version: version));
            Assert.Contains("--intent none", ex.Message);

            var result = await RunCli(args);
            Assert.NotEqual(0, result.Code);
            Assert.Contains("--intent none", result.Error);
            Assert.Contains(signal, result.Error);
            Assert.False(File.Exists(output));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("-100")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e500")]
    [InlineData("abc")]
    [InlineData(null)]
    public async Task Invalid_hdr_peak_is_a_usage_error(string? peak)
    {
        var dir = Directory.CreateTempSubdirectory("cli-heic-invalid-");
        try
        {
            string output = Path.Combine(dir.FullName, "output.heic");
            var args = new List<string> { "-i", Path.Combine(dir.FullName, "unused.tiff"), "-o", output, "--hdr-peak-nits" };
            if (peak is not null) args.Add(peak);
            var result = await RunCli(args);
            Assert.Equal(2, result.Code);
            Assert.Contains("--hdr-peak-nits", result.Error);
            Assert.Contains("finite number greater than or equal to zero", result.Error);
            Assert.False(File.Exists(output));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null, ColorPipelineVersion.DiV3)]
    [InlineData("v3", ColorPipelineVersion.DiV3)]
    [InlineData("3", ColorPipelineVersion.DiV3)]
    [InlineData("DiV3", ColorPipelineVersion.DiV3)]
    [InlineData("v2", ColorPipelineVersion.ManagedV2)]
    [InlineData("2", ColorPipelineVersion.ManagedV2)]
    [InlineData("ManagedV2", ColorPipelineVersion.ManagedV2)]
    public async Task Intermediate_tiff_matches_the_selected_pipeline_and_grade(string? flag, ColorPipelineVersion version)
    {
        var dir = Directory.CreateTempSubdirectory("cli-di-");
        try
        {
            string input = WriteInput(dir.FullName);
            string output = Path.Combine(dir.FullName, "handoff.tif");
            var args = new List<string> { "-i", input, "-o", output, "--input-linear", "--intent", "none",
                "--print-exposure", "0.75", "--printer-lights", "2,-3.5,4", "--bench", "1" };
            if (flag is not null) args.AddRange(["--pipeline-version", flag]);
            var result = await RunCli(args);
            Assert.True(result.Code == 0, result.Error);
            using var cmm = new LittleCmsEngine();
            var working = ManagedCliPipeline.LoadWorking(input, TiffInputAssumption.Linear, cmm, version);
            var expected = Pipeline.Render(working, new FrameParams
            {
                RenderWorkflow = RenderWorkflowMode.CinemaDi,
                OutputIntent = OutputIntent.None, PrintExposureEv = .75, PrinterLights = [2, -3.5, 4]
            }, version, cmm);
            using Tiff tif = Tiff.Open(output, "r")!;
            Assert.Equal(32, tif.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
            Assert.Equal(SampleFormat.IEEEFP, (SampleFormat)tif.GetField(TiffTag.SAMPLEFORMAT)[0].ToInt());
            var row = new byte[tif.ScanlineSize()];
            Assert.True(tif.ReadScanline(row, 0));
            Assert.Equal(expected.Pixels.Data[..(row.Length / 4)], MemoryMarshal.Cast<byte, float>(row).ToArray());
            if (version == ColorPipelineVersion.DiV3)
            {
                Assert.Contains("DI Cineon printing-density log (95..1023, 0.002 D/code, untagged float32 TIFF)", result.Error);
                Assert.DoesNotContain("exact ICC", result.Error);
                Assert.Null(TiffIO.ReadIccBytes(tif));
                Assert.Contains("Cineon Printing Density Log", tif.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString());
            }
            else
            {
                Assert.Contains("exact ICC", result.Error);
                Assert.NotNull(TiffIO.ReadIccBytes(tif));
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("--pipeline-version", "v1")]
    [InlineData("--pipeline-version", null)]
    [InlineData("--print-exposure", "NaN")]
    [InlineData("--print-exposure", "1,2")]
    [InlineData("--printer-lights", "1,2")]
    [InlineData("--printer-lights", "1,2,3,4")]
    [InlineData("--printer-lights", "1,Infinity,3")]
    [InlineData("--printer-lights", "1,2,1e500")]
    public async Task Invalid_DI_options_are_usage_errors(string flag, string? value)
    {
        var result = await RunCli(value is null ? [flag] : [flag, value]);
        Assert.Equal(2, result.Code);
        Assert.Contains(flag, result.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cube_diagnostic_requires_confirmation_for_undeclared_input(bool declared)
    {
        var dir = Directory.CreateTempSubdirectory("cli-di-lut-");
        try
        {
            string lut = Path.Combine(dir.FullName, "print.cube");
            File.WriteAllText(lut, (declared ? "# Input: Cineon Log\n" : "") +
                "LUT_3D_SIZE 2\n" + string.Join("\n", Enumerable.Repeat("0 0 0", 8)));
            string[] args = ["-i", WriteInput(dir.FullName), "-o", Path.Combine(dir.FullName, "print.tif"),
                "--print-lut", lut, "--lut-output", "Rec709"];
            var result = await RunCli(args);
            if (!declared)
            {
                Assert.NotEqual(0, result.Code);
                Assert.Contains("--lut-input", result.Error);
                result = await RunCli([.. args, "--lut-input", "cineon-print-density"]);
            }
            Assert.True(result.Code == 0, result.Error);
            Assert.Contains("PrintingDensity", result.Error);
            Assert.DoesNotContain("assuming Cineon", result.Error);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, null, "auto", "BroadSpectrum protect")]
    [InlineData(true, null, "auto", "DecoupledPathA co-sited")]
    [InlineData(true, "broad", "auto", "BroadSpectrum protect")]
    [InlineData(false, "path-a", "protect", "DecoupledPathA protect")]
    public async Task Calibration_diagnostic_uses_core_domain_policy(bool auxiliary, string? domain, string policy, string expected)
    {
        var dir = Directory.CreateTempSubdirectory("cli-domain-");
        try
        {
            string input = WriteInput(dir.FullName);
            var args = new List<string> { "-i", input, "-o", Path.Combine(dir.FullName, "unused.tif"),
                "--print-film-base-calib", "--fb-roll", input, "--highlight-policy", policy, "--monochrome" };
            if (auxiliary) args.AddRange(["--fb-roll-values", input]);
            if (domain != null) args.AddRange(["--value-domain", domain]);
            var result = await RunCli(args);
            Assert.True(result.Code == 0, result.Error);
            Assert.Contains("highlight_policy " + expected, result.Error);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static string WriteInput(string directory)
    {
        var pixels = new ImageBuffer(48, 40);
        for (int i = 0; i < pixels.Data.Length; i++)
            pixels.Data[i] = 0.005f + (i % 97) / 300f;
        string path = Path.Combine(directory, "input.tiff");
        TiffIO.ExportTiff16(pixels, path);
        return path;
    }

    private static void AssertPixelsEqual(RenderedFrame expected, RenderedFrame actual)
    {
        Assert.Equal(expected.Pixels.Width, actual.Pixels.Width);
        Assert.Equal(expected.Pixels.Height, actual.Pixels.Height);
        Assert.True(MemoryMarshal.AsBytes(expected.Pixels.Data.AsSpan())
            .SequenceEqual(MemoryMarshal.AsBytes(actual.Pixels.Data.AsSpan())));
    }

    private static void AssertHeicContainer(byte[] file, bool hdr, bool gainMap)
    {
        var top = Boxes(file).ToArray();
        var brands = Assert.Single(top, box => box.Type == "ftyp").Data;
        Assert.Equal(gainMap, Encoding.ASCII.GetString(brands).Contains("tmap", StringComparison.Ordinal));
        Assert.NotEmpty(Assert.Single(top, box => box.Type == "mdat").Data);
        var meta = Boxes(Assert.Single(top, box => box.Type == "meta").Data, 4).ToArray();
        var info = Boxes(Assert.Single(meta, box => box.Type == "iinf").Data, 6);
        Assert.Equal(gainMap, info.Any(item => item.Data.AsSpan(8, 4).SequenceEqual("tmap"u8)));
        var iprp = Boxes(Assert.Single(meta, box => box.Type == "iprp").Data);
        var colours = Boxes(Assert.Single(iprp, box => box.Type == "ipco").Data)
            .Where(box => box.Type == "colr").Select(box => box.Data).ToArray();
        Assert.Equal(!hdr || gainMap, colours.Any(data => data.AsSpan().StartsWith("prof"u8)));
        Assert.Equal(hdr && !gainMap, colours.Any(data => data.AsSpan().StartsWith("nclx\0\u0009\0\u0010\0\u0009"u8)));
    }

    private static IEnumerable<(string Type, byte[] Data)> Boxes(byte[] data, int offset = 0)
    {
        while (offset < data.Length)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset)));
            Assert.InRange(size, 8, data.Length - offset);
            yield return (Encoding.ASCII.GetString(data, offset + 4, 4), data[(offset + 8)..(offset + size)]);
            offset += size;
        }
    }

    [Theory]
    [InlineData(null, null, "modern")]
    [InlineData("--workflow", "Native", "modern")]
    [InlineData("--workflow", "modern", "modern")]
    [InlineData("--workflow", "standard", "modern")]
    [InlineData("--workflow", "cinema_di", "di")]
    [InlineData("--print-contrast", "0.5", "di")]
    [InlineData("--vibrance", "-0.5", "modern")]
    [InlineData("--workflow", "di", "di")]
    [InlineData("--workflow", "Cinema-DI", "di")]
    [InlineData("--workflow", "cinemadi", "di")]
    [InlineData("--print-lut", "or.vision2383.d65", "di")]
    [InlineData("--print-exposure", "0", "di")]
    [InlineData("--printer-lights", "0,0,0", "di")]
    public async Task Workflow_is_explicit_or_inferred_from_each_option(string? option, string? value, string expected)
    {
        var dir = Directory.CreateTempSubdirectory("cli-workflow-");
        try
        {
            var args = new List<string> { "-i", WriteInput(dir.FullName), "-o", Path.Combine(dir.FullName, "out.tif"), "--input-linear" };
            if (option != null) args.AddRange([option, value!]);
            var result = await RunCli(args);
            Assert.True(result.Code == 0, result.Error);
            Assert.Contains("workflow: " + expected, result.Error);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("--print-contrast")]
    [InlineData("--print-lut")]
    [InlineData("--print-exposure")]
    [InlineData("--printer-lights")]
    [InlineData(null)]
    public async Task Invalid_workflow_or_explicit_native_with_di_flags_fails_before_input(string? option)
    {
        var result = await RunCli(option is null ? ["--workflow", "unknown"] : ["--workflow", "native", option, "0"]);
        Assert.Equal(2, result.Code);
        Assert.Contains(option is null ? "--workflow expects" : "--workflow native does not allow", result.Error);
    }

    [Theory]
    [InlineData("--workflow darkroom --positive", ".tif", "v3 negative")]
    [InlineData("--pipeline-version v2 --paper neutral-ra4", ".tif", "v3 negative")]
    [InlineData("--workflow modern --paper-grade 2", ".tif", "--workflow darkroom")]
    [InlineData("--workflow di --paper-matte 0", ".tif", "--workflow darkroom")]
    [InlineData("--workflow darkroom --vibrance 0", ".tif", "--vibrance")]
    [InlineData("--workflow darkroom --print-lut missing.cube", ".tif", "--workflow darkroom")]
    [InlineData("--enlarger-exposure 0 --print-contrast 0", ".tif", "--workflow darkroom")]
    [InlineData("--workflow darkroom --intent none --include-di-grade", ".tif", "--include-di-grade")]
    [InlineData("--paper kodak-2383", ".tif", "--paper")]
    [InlineData("--paper-matte -0.1", ".tif", "--paper-matte")]
    [InlineData("--paper-matte NaN", ".tif", "--paper-matte")]
    [InlineData("--paper-grade -2", ".tif", "--paper-grade")]
    [InlineData("--paper-grade 5.01", ".tif", "--paper-grade")]
    [InlineData("--paper-preflash 0.101", ".tif", "--paper-preflash")]
    [InlineData("--enlarger-exposure Infinity", ".tif", "--enlarger-exposure")]
    [InlineData("--enlarger-ymc 1,2", ".tif", "--enlarger-ymc")]
    [InlineData("--enlarger-ymc NaN,2,3", ".tif", "--enlarger-ymc")]
    [InlineData("--bw-toning blue", ".tif", "--bw-toning")]
    [InlineData("--workflow di --vibrance 0", ".tif", "--vibrance")]
    [InlineData("--print-contrast 0 --vibrance 0", ".tif", "--vibrance")]
    [InlineData("--workflow standard --print-contrast 0", ".tif", "--workflow")]
    [InlineData("--print-contrast 1.001", ".tif", "--print-contrast")]
    [InlineData("--print-contrast NaN", ".tif", "--print-contrast")]
    [InlineData("--print-contrast", ".tif", "--print-contrast")]
    [InlineData("--vibrance -1.01", ".tif", "--vibrance")]
    [InlineData("--vibrance Infinity", ".tif", "--vibrance")]
    [InlineData("--vibrance", ".tif", "--vibrance")]
    [InlineData("--dng-scene-linear", ".tif", ".dng")]
    [InlineData("--dng-scene-linear --positive", ".dng", "v3 negative")]
    [InlineData("--pipeline-version v2 --dng-scene-linear", ".dng", "v3 negative")]
    [InlineData("--dng-scene-linear --intent none", ".dng", "--dng-scene-linear")]
    [InlineData("--dng-scene-linear --raw-handoff", ".dng", "--dng-scene-linear")]
    [InlineData("--dng-scene-linear --include-di-grade", ".dng", "--dng-scene-linear")]
    [InlineData("--raw-handoff --include-di-grade", ".tif", "--raw-handoff")]
    [InlineData("--raw-handoff", ".jpg", "--raw-handoff")]
    [InlineData("--intent none --include-di-grade --no-include-di-grade", ".tif", "--include-di-grade")]
    public async Task Invalid_delivery_or_workflow_fails_before_input(string options, string extension, string diagnostic)
    {
        var result = await RunCli(["-i", "unused.tiff", "-o", "unused" + extension, .. options.Split(' ')]);
        Assert.Equal(2, result.Code);
        Assert.Contains(diagnostic, result.Error);
    }

    [Theory]
    [InlineData("--raw-handoff", "ungraded base")]
    [InlineData("--intent none --no-include-di-grade", "ungraded base")]
    [InlineData("--intent none --include-di-grade false", "ungraded base")]
    [InlineData("--intent none --include-di-grade true", "graded pre-LUT")]
    [InlineData("--intent none --include-di-grade", "graded pre-LUT")]
    public async Task Cli_scientific_tiff_honors_grade_without_opening_a_missing_LUT(string options, string grade)
    {
        var dir = Directory.CreateTempSubdirectory("cli-cineon-");
        try
        {
            string output = Path.Combine(dir.FullName, "out.tif");
            var result = await RunCli(["-i", WriteInput(dir.FullName), "-o", output, "--input-linear", "--bench", "1",
                "--print-lut", "missing.cube", "--print-contrast", "1", .. options.Split(' ')]);
            Assert.True(result.Code == 0, result.Error);
            using var file = Tiff.Open(output, "r")!;
            Assert.Contains(grade, file.GetField(TiffTag.IMAGEDESCRIPTION)[0].ToString());
            Assert.Equal(32, file.GetField(TiffTag.BITSPERSAMPLE)[0].ToInt());
            Assert.Null(TiffIO.ReadIccBytes(file));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dng_extension_selects_finished_or_reconstructed_positive(bool scene)
    {
        var dir = Directory.CreateTempSubdirectory("cli-scene-");
        try
        {
            string output = Path.Combine(dir.FullName, "out.dng");
            var args = new List<string> { "-i", WriteInput(dir.FullName), "-o", output, "--input-linear" };
            if (scene) args.AddRange(["--dng-scene-linear", "--print-lut", "missing.cube", "--bench", "1"]);
            var result = await RunCli(args);
            Assert.True(result.Code == 0, result.Error);
            Assert.True(File.Exists(output));
            Assert.Equal(scene, LinearDng.IsOpenRevelareLinearPositiveDng(output));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, "Ilford MGFB")]
    [InlineData(false, "KODAK-ENDURA-PREMIER")]
    public async Task Darkroom_cli_renders_explicit_and_implied_paper_prints(bool explicitMode, string paper)
    {
        var dir = Directory.CreateTempSubdirectory("cli-darkroom-");
        try
        {
            string output = Path.Combine(dir.FullName, "print.heic");
            var args = new List<string> { "-i", WriteInput(dir.FullName), "-o", output, "--input-linear",
                "--bench", "1", "--hdr-peak-nits", "1000", "--heic-adaptive", "--paper", paper,
                "--paper-matte", "0.6", "--paper-grade", "2.5", "--paper-preflash", ".05",
                "--enlarger-exposure", "-.25", "--enlarger-ymc", "-10,20,5", "--bw-toning", "warm" };
            if (explicitMode) args.AddRange(["--workflow", "darkroom"]);
            var result = await RunCli(args);
            Assert.True(result.Code == 0, result.Error);
            Assert.Contains("workflow: darkroom", result.Error);
            AssertHeicContainer(File.ReadAllBytes(output), hdr: false, gainMap: false);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static async Task<(int Code, string Error)> RunCli(IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(ManagedCliPipeline).Assembly.Location);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        return (process.ExitCode, await stdout + await stderr);
    }
}
