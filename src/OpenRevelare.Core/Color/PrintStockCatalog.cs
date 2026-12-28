using System.Collections.Concurrent;
using System.Text.Json;

namespace OpenRevelare.Core;

public static class PrintStockCatalog
{
    public const int Revision = 1;
    public sealed record Member(string Id, string File, string Output, int PeakNits, string Partner,
        string Sha256, string LatticeSha256);
    public sealed record Stock(string Id, string Name, Member Sdr, Member Hdr)
    {
        public string? Group { get; init; }
    }
    private static readonly ConcurrentDictionary<string, Lazy<CubeLut>> Loaded = new();
    public static IReadOnlyList<Stock> Stocks { get; } = ReadManifest();

    private static Stream Resource(string name) => typeof(PrintStockCatalog).Assembly
        .GetManifestResourceStream("OpenRevelare.PrintStocks." + name) ?? throw new InvalidDataException(name);

    private static IReadOnlyList<Stock> ReadManifest()
    {
        using var stream = Resource("pack.json");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var input = root.GetProperty("input");
        if (root.GetProperty("revision").GetInt32() != Revision || input.GetProperty("size").GetInt32() != 33 ||
            input.GetProperty("encoding").GetString() != "cineon_print_density_full" ||
            input.GetProperty("interpolation").GetString() != "tetrahedral")
            throw new InvalidDataException("Unsupported print pack.");
        var stocks = root.GetProperty("stocks").Deserialize<Stock[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        foreach (var s in stocks)
            if (s.Sdr.Partner != s.Hdr.Id || s.Hdr.Partner != s.Sdr.Id || s.Sdr.Id != s.Id + ".sdr" ||
                s.Hdr.Id != s.Id + ".hdr" || s.Sdr.Output != "Rec709" || s.Hdr.Output != "Rec2020Pq" ||
                s.Sdr.PeakNits != 100 || s.Hdr.PeakNits != 1000)
                throw new InvalidDataException(s.Id);
        return Array.AsReadOnly(stocks);
    }

    public static Stock? Find(string? id) => id?.StartsWith("or.", StringComparison.Ordinal) == true
        ? Stocks.FirstOrDefault(s => s.Id == id) : null;

    public static CubeLut Load(Member member) => Loaded.GetOrAdd(member.Id, _ => new(() =>
    {
        using var stream = Resource(member.File);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var cube = CubeLut.LoadSnapshot(buffer.ToArray(), member.File);
        if (cube.FileSha256 != member.Sha256 || cube.ContentIdentity != member.LatticeSha256 ||
            cube.ImportError != null || cube.InputEncoding != LutInputEncoding.Cineon || !cube.HasDeclaredInput || cube.OutputEncoding.ToString() != member.Output ||
            cube.Size != 33 || cube.DomainMin.Any(v => v != 0) || cube.DomainMax.Any(v => v != 1))
            throw new InvalidDataException("Invalid print stock " + member.Id);
        return cube;
    })).Value;

    internal static bool UsesWideBound(FrameParams p) => !p.IsPositiveFilm && p.RenderWorkflow == RenderWorkflowMode.CinemaDi &&
        (p.CinemaDiSettings.RenderBranch == CinemaDiRenderBranch.DigitalCinema
            ? p.CinemaDiSettings.DigitalDrt == DigitalCinemaDrt.Aces2V1 || p.UsesCreativeLut(ColorPipelineVersion.DiV3)
            : Find(p.PrintLut) != null || p.CinemaDiSettings.ExternalContract?.Output == nameof(LutOutputEncoding.Rec2020Pq));

    public static double CompressPeak(double x, double master, double target, double knee = 203)
    {
        if (target >= master || x <= knee) return x;
        if (target <= knee) throw new ArgumentOutOfRangeException(nameof(target));
        double t = Math.Clamp((x - knee) / (master - knee), 0, 1);
        double a = (master - knee) / (target - knee);
        return knee + (master - knee) * t / (1 + (a - 1) * t);
    }

    internal static void MapPeak(float[] data, double masterNits, OutputTarget target)
    {
        double master = masterNits / 203, peak = target.IsExtended ? target.PeakNits / 203d : 1;
        if (peak >= master) return;
        ParallelSweep.OverPixels(data.Length / 3, (from,to) =>
        {
            for (int i = from; i < to; i += 3)
            {
                double x = Math.Max(data[i], Math.Max(data[i+1], data[i+2]));
                if (x <= 0) continue;
                float scale = (float)(CompressPeak(x, master, peak, target.IsExtended ? 1 : .5) / x);
                data[i] *= scale;
                data[i+1] *= scale;
                data[i+2] *= scale;
            }
        });
    }
}
