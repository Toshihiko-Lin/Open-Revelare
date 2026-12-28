using System.Text.Json.Nodes;

namespace OpenRevelare.Core;

internal static class ProjectResourceResolver
{
    // Paths in hand-carried projects belong to the project, never the process working directory.
    internal static void ResolveRelativePaths(Project.Data data, string projectPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        string? Resolve(string? value) => string.IsNullOrWhiteSpace(value) ? value
            : Path.GetFullPath(value, directory);
        data.Meta.CalSourcePath = Resolve(data.Meta.CalSourcePath);
        data.Meta.LccPath = Resolve(data.Meta.LccPath);
        if (data.Meta.CalRgbPaths is { } rgb)
            foreach (string channel in rgb.Keys.ToArray()) rgb[channel] = Resolve(rgb[channel])!;
        foreach (Project.Frame frame in data.Frames)
        {
            frame.SourcePath = Resolve(frame.SourcePath)!;
            var di = frame.Params.CinemaDiSettings;
            di.DigitalCreativeLut = Resolve(di.DigitalCreativeLut)!;
            if (!string.IsNullOrWhiteSpace(frame.Params.PrintLut) && !PrintLuts.IsBuiltin(frame.Params.PrintLut))
                frame.Params.CinemaDiSettings.PrintLut = Resolve(frame.Params.PrintLut)!;
        }
    }

    internal static void MapResourcePaths(JsonNode root, Func<string, string> map)
    {
        void Map(JsonNode? node, string key, bool lut = false)
        {
            if (node?[key]?.GetValue<string>() is { Length: > 0 } value
                && !string.IsNullOrWhiteSpace(value) && !(lut && PrintLuts.IsBuiltin(value))) node[key] = map(value);
        }
        var meta = root["roll_meta"];
        Map(meta, "lcc_path"); Map(meta, "cal_source_path");
        if (meta?["cal_rgb_paths"] is JsonObject rgb)
            foreach (string key in rgb.Select(p => p.Key).ToArray()) Map(rgb, key);
        if (root["frames"] is JsonArray frames)
            foreach (var frame in frames)
            {
                Map(frame, "source_path");
                if ((int?)root["version"] >= 7 && frame?["cinema_di"] is { } cinema)
                {
                    Map(cinema["film_print"], "path", lut: true);
                    Map(cinema, "digital_creative_lut");
                }
                else
                {
                    Map(frame, "print_lut", lut: true);
                    Map(frame?["cinema_di"], "print_lut", lut: true);
                }
            }
    }

    internal static IReadOnlyList<string> MissingSources(Project.Data data) =>
        data.Frames
            .Where(f => !f.IsVirtual && !File.Exists(f.SourcePath))
            .Select(f => f.SourcePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    internal static int Relink(Project.Data data, string folder)
    {
        var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string old in MissingSources(data))
        {
            string candidate = System.IO.Path.Combine(folder, System.IO.Path.GetFileName(old));
            if (!File.Exists(candidate)) continue;
            string? expected = data.Frames.Where(f => f.SourcePath == old)
                .Select(f => f.SourceFingerprint).FirstOrDefault(fingerprint => fingerprint is not null);
            if (expected is not null && SourceFingerprint.TryCapture(candidate) != expected) continue;
            remap[old] = candidate;
        }
        if (remap.Count == 0) return 0;

        foreach (Project.Frame f in data.Frames)
            if (remap.TryGetValue(f.SourcePath, out string? found)) f.SourcePath = found;
        return remap.Count;
    }
}
