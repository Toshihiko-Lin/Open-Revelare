using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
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
                parameters.PrintLut = lutPath;
                parameters.PrintLutOutput = nameof(LutOutputEncoding.Rec2020Pq);
                args.AddRange(["--print-lut", lutPath, "--lut-output", parameters.PrintLutOutput]);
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
                var expected = Pipeline.RenderHdrWithSdrBase(working, parameters, cmm, ColorSpaces.Srgb);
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
    [InlineData(false, ".heic")]
    [InlineData(true, ".heic")]
    [InlineData(true, ".heif")]
    public async Task Scene_linear_intent_fails_cleanly_for_heic(bool adaptive, string extension)
    {
        var dir = Directory.CreateTempSubdirectory("cli-heic-none-");
        try
        {
            string input = WriteInput(dir.FullName);
            string output = Path.Combine(dir.FullName, "output" + extension);
            var args = new List<string> { "-i", input, "-o", output, "--intent", "none", "--hdr-peak-nits", "812" };
            if (adaptive) args.Add("--heic-adaptive");
            using var cmm = new LittleCmsEngine();
            var working = ManagedCliPipeline.LoadWorking(input, TiffInputAssumptionPolicy.FromExplicitChoice(false, false), cmm);
            var parameters = new FrameParams { OutputIntent = OutputIntent.None, HdrPeakNits = 812 };
            var ex = Assert.Throws<ArgumentException>(() => ManagedCliPipeline.RenderHeic(working, parameters, cmm, adaptive));
            Assert.Contains("--intent none", ex.Message);

            var result = await RunCli(args);
            Assert.NotEqual(0, result.Code);
            Assert.Contains("--intent none", result.Error);
            Assert.Contains("scene-linear ACEScg", result.Error);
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
