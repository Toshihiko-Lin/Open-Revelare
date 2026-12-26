using System.Text.Json;

namespace OpenRevelare.Core;

public sealed record DarkroomPaperInfo(string Id, string DisplayName, bool IsMonochrome,
    string SourceAttribution, int AssetVersion, string Description, double DefaultDMin, double DefaultDMax,
    IReadOnlyList<double> PaperBaseLinearRgb)
{
    public bool SupportsGrades => IsMonochrome;
}

public sealed class DarkroomPaperStock
{
    public DarkroomPaperInfo Info { get; }
    public string Id => Info.Id;
    public bool IsMonochrome { get; }
    public IReadOnlyList<double> PaperBaseReflectance => Info.PaperBaseLinearRgb;
    private readonly DarkroomPaperCurve[] _curves;

    internal DarkroomPaperStock(string id, string name, string description, string source, int version,
        DarkroomPaperCurve[] curves, bool mono = false)
    {
        _curves = curves;
        IsMonochrome = mono;
        var green = Channel(1);
        Info = new(id, name, mono, source, version, description, green.DMin, green.DMax,
            Array.AsReadOnly(new[] { Channel(0).White, green.White, Channel(2).White }));
    }

    public DarkroomPaperCurve Channel(int channel, int grade = 2) =>
        _curves[IsMonochrome ? grade + 1 : channel];
}

public static class DarkroomPaperCatalog
{
    private const string Attribution = "DiVERE (MIT, Copyright (c) 2025 V7)";
    private static readonly Dictionary<string, DarkroomPaperStock> Stocks = new(StringComparer.OrdinalIgnoreCase);
    public static IReadOnlyList<DarkroomPaperInfo> AllPapers { get; }
    public static IReadOnlyList<DarkroomPaperInfo> ColorPapers { get; }
    public static IReadOnlyList<DarkroomPaperInfo> MonochromePapers { get; }

    private sealed record Asset(string Name, Dictionary<string, double[][]> Curves,
        string? Description, int? Version);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static Asset Load(string name)
    {
        using var stream = typeof(DarkroomPaperCatalog).Assembly
            .GetManifestResourceStream($"OpenRevelare.Core.Papers.{name}.json")
            ?? throw new InvalidDataException($"Missing paper asset {name}.");
        return JsonSerializer.Deserialize<Asset>(stream, JsonOptions)
            ?? throw new InvalidDataException($"Invalid paper asset {name}.");
    }

    private static DarkroomPaperCurve Compose(Asset asset, string channel)
    {
        var master = DarkroomPaperCurve.Sanitize(asset.Curves["RGB"]);
        var component = DarkroomPaperCurve.Sanitize(asset.Curves[channel]);
        return new(x => component(master(x)));
    }

    static DarkroomPaperCatalog()
    {
        foreach (string name in new[] { "Kodak Endura Premier", "Kodak Portra Endura", "Kodak Supra Endura",
                     "Kodak Ultra Endura", "Kodak Ektacolor Edge" })
        {
            Asset asset = Load(name);
            string id = name.ToLowerInvariant().Replace(' ', '-');
            Stocks.Add(id, new(id, name, asset.Description ?? name, Attribution, asset.Version ?? 1,
                [Compose(asset, "R"), Compose(asset, "G"), Compose(asset, "B")]));
        }

        var green = Stocks["kodak-endura-premier"].Channel(1);
        var neutral = new DarkroomPaperCurve(x =>
        {
            double density = (1 - green.Evaluate(x)) * DarkroomPaperCurve.L;
            double fraction = (density - green.DMin) / (green.DMax - green.DMin);
            return 1 - (.01 + 2.39 * fraction) / DarkroomPaperCurve.L;
        });
        Stocks.Add("neutral-ra4", new("neutral-ra4", "Neutral RA-4",
            "Neutral reference derived from Kodak Endura Premier green, glossy density 0.01 to 2.40.",
            Attribution, 1, [neutral, neutral, neutral]));

        var grades = new[] { "00", "0", "1", "2", "3", "4", "5" }.Select(g => Load("Ilford MGFB " + g)).ToArray();
        Stocks.Add("ilford-mgfb", new("ilford-mgfb", "Ilford MGFB",
            string.Join(", ", grades.Select(a => a.Description ?? a.Name)), Attribution, 1,
            grades.Select(a => Compose(a, "G")).ToArray(), mono: true));
        AllPapers = Stocks.Values.Select(s => s.Info).ToList().AsReadOnly();
        ColorPapers = AllPapers.Where(p => !p.IsMonochrome).ToList().AsReadOnly();
        MonochromePapers = AllPapers.Where(p => p.IsMonochrome).ToList().AsReadOnly();
    }

    public static DarkroomPaperStock Get(string id) => Stocks[id];

    public static string? FindPaperId(string? name)
    {
        name = name?.Trim();
        return AllPapers.FirstOrDefault(p => p.Id.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            p.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    public static string ResolvePaperId(string? requestedId, bool isMonochromeRoll) =>
        FindPaperId(requestedId) ?? (isMonochromeRoll ? "ilford-mgfb" : "kodak-endura-premier");

    public static DarkroomPaperStock Resolve(string? requestedId, bool isMonochromeRoll) =>
        Get(ResolvePaperId(requestedId, isMonochromeRoll));
}
