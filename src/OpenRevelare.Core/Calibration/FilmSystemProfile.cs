using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenRevelare.Core;

public enum SystemCalibrationDegree { PrimariesOnly, PrimariesAndDensityChroma }
public enum SystemValidationMode { InternalStratifiedHoldout, IndependentSecondChart }

public sealed record SystemCalibrationValidation(
    SystemValidationMode Mode, double BaselineMeanDeltaE00, double TrainMeanDeltaE00,
    double ValidationMeanDeltaE00, double ValidationMaxDeltaE00, double NeutralRampMeanDeltaE00,
    double MatrixConditionNumber, double GamutBlendTriggerFraction, double[] PatchDeltaE00, double[][] PredictedAcesCg);

/// <summary>A frozen device + stock calibration. No film-base, endpoint or output-look parameters.</summary>
public sealed record FilmSystemProfile
{
    public int SchemaVersion { get; init; } = 1;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public string FilmStock { get; init; } = "";
    public string Process { get; init; } = "";
    public string LightSource { get; init; } = "";
    public string Notes { get; init; } = "";
    public string? BaseDeviceProfileId { get; init; }
    public string? BaseDeviceProfileSha256 { get; init; }
    public CaptureWorkflowMode? BaseWorkflowMode { get; init; }
    public string ChartStandard { get; init; } = "ColorChecker24-ACEScg-D60";
    public SystemCalibrationDegree Degree { get; init; }
    [JsonConverter(typeof(ProfileMatrixConverter))]
    public required double[,] InputPrimaries { get; init; }
    public double[] InputWhitePoint { get; init; } = [.32168, .33767];
    [JsonConverter(typeof(ProfileMatrixConverter))]
    public double[,]? DensityChromaMatrix { get; init; }
    public required SystemCalibrationValidation Validation { get; init; }
    public CalibrationReference[] Sources { get; init; } = [];

    public static string DeviceDigest(DeviceCalibrationProfile device) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(device)));

    public bool Matches(DeviceCalibrationProfile? device, CaptureWorkflowMode? mode) =>
        (BaseDeviceProfileId is null || BaseDeviceProfileId == device?.Id) &&
        (BaseWorkflowMode is null || BaseWorkflowMode == mode) &&
        (BaseDeviceProfileSha256 is null || device is not null &&
            BaseDeviceProfileSha256.Equals(DeviceDigest(device), StringComparison.OrdinalIgnoreCase));

    public void Validate()
    {
        static bool Digest(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);
        static bool Metric(double v) => double.IsFinite(v) && v >= 0;
        if (SchemaVersion != 1 || ChartStandard != "ColorChecker24-ACEScg-D60" || !Enum.IsDefined(Degree)
            || !Guid.TryParseExact(Id, "N", out _) || Id.Length != 32 || string.IsNullOrWhiteSpace(Name)
            || BaseDeviceProfileId is { } id && !Guid.TryParse(id, out _)
            || BaseDeviceProfileSha256 is { } hash && !Digest(hash)
            || BaseWorkflowMode is { } mode && !Enum.IsDefined(mode))
            throw new InvalidDataException(CoreText.T("系统色卡配置标识或版本无效。"));
        if (InputPrimaries is null || InputPrimaries.GetLength(0) != 3 || InputPrimaries.GetLength(1) != 2
            || InputPrimaries.Cast<double>().Any(x => !double.IsFinite(x) || x is < 0 or > 1)
            || InputWhitePoint is not [0.32168, 0.33767]
            || !FilmSystemSolver.TryTransform(InputPrimaries, out _, out _))
            throw new InvalidDataException(CoreText.T("输入基色或白点无效。"));
        if ((Degree == SystemCalibrationDegree.PrimariesAndDensityChroma) != (DensityChromaMatrix != null))
            throw new InvalidDataException(CoreText.T("色卡求解模式与密度矩阵不一致。"));
        if (DensityChromaMatrix is { } m) ValidateDensity(m);
        var v = Validation;
        if (v is null || !Enum.IsDefined(v.Mode) || !Metric(v.BaselineMeanDeltaE00) || !Metric(v.TrainMeanDeltaE00)
            || !Metric(v.ValidationMeanDeltaE00) || !Metric(v.ValidationMaxDeltaE00) || !Metric(v.NeutralRampMeanDeltaE00)
            || !Metric(v.MatrixConditionNumber) || v.MatrixConditionNumber is <= 0 or > 15
            || !Metric(v.GamutBlendTriggerFraction) || v.GamutBlendTriggerFraction > 1
            || v.PatchDeltaE00 is not { Length: 24 } || !v.PatchDeltaE00.All(Metric)
            || v.PredictedAcesCg is not { Length: 24 } || v.PredictedAcesCg.Any(row => row is not { Length: 3 } || !row.All(Metric)))
            throw new InvalidDataException(CoreText.T("色卡验证报告无效。"));
        if (Sources is null || Sources.Any(r => r is null || !Enum.IsDefined(r.Role) || string.IsNullOrWhiteSpace(r.Path)
            || !Path.IsPathFullyQualified(r.Path) || !Digest(r.Sha256)))
            throw new InvalidDataException(CoreText.T("色卡参考无效。"));
    }

    internal static void ValidateDensity(double[,] m)
    {
        if (m.GetLength(0) != 3 || m.GetLength(1) != 3 || m.Cast<double>().Any(x => !double.IsFinite(x)))
            throw new InvalidDataException(CoreText.T("需要有限的 3×3 密度矩阵。"));
        // Equal column sums ensure that any sum-zero input has a sum-zero output.
        double sum = m[0, 0] + m[1, 0] + m[2, 0];
        double[] yb = DecoupleCalibration.ChromaYb, rg = DecoupleCalibration.ChromaRg;
        double Project(double[] u, double[] v)
        {
            var t = ColorSpaces.Apply(m, v);
            return u[0] * t[0] + u[1] * t[1] + u[2] * t[2];
        }
        double a = Project(yb, yb), b = Project(yb, rg), c = Project(rg, yb), d = Project(rg, rg);
        double det = a * d - b * c;
        double condition = Math.Max(a + Math.Abs(c), d + Math.Abs(b)) * Math.Max(d + Math.Abs(c), a + Math.Abs(b)) / det;
        const double tolerance = 1e-8;
        if (!(a >= .5 - tolerance && a <= 1.8 + tolerance && d >= .5 - tolerance && d <= 1.8 + tolerance
            && Math.Abs(b) <= .5 + tolerance && Math.Abs(c) <= .5 + tolerance && det > 0 && condition <= 6 + tolerance))
            throw new InvalidDataException(CoreText.T("密度色度矩阵超出安全范围。"));
        for (int j = 1; j < 3; j++)
            if (Math.Abs(m[0, j] + m[1, j] + m[2, j] - sum) > 1e-8)
                throw new InvalidDataException(CoreText.T("色度矩阵必须保持平均密度。"));
    }
}

internal sealed class ProfileMatrixConverter : JsonConverter<double[,]>
{
    public override double[,] Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        var rows = JsonSerializer.Deserialize<double[][]>(ref reader, options);
        if (rows is not { Length: 3 } || rows[0] is not { Length: 2 or 3 } || rows.Any(r => r?.Length != rows[0].Length))
            throw new JsonException(CoreText.T("需要 3×2 或 3×3 矩阵。"));
        var m = new double[3, rows[0].Length];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < rows[i].Length; j++) m[i, j] = rows[i][j];
        return m;
    }

    public override void Write(Utf8JsonWriter writer, double[,] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        for (int i = 0; i < value.GetLength(0); i++)
        {
            writer.WriteStartArray();
            for (int j = 0; j < value.GetLength(1); j++) writer.WriteNumberValue(value[i, j]);
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    }
}

public sealed class FilmSystemProfileStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string[] LoadErrors { get; private set; } = [];

    public FilmSystemProfile[] LoadAll()
    {
        var profiles = new List<FilmSystemProfile>();
        var errors = new List<string>();
        if (Directory.Exists(directory))
            foreach (string path in Directory.GetFiles(directory, "*.json").Order())
            {
                try { profiles.Add(Read(path)); }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                { errors.Add(Path.GetFileName(path) + ": " + ex.Message); }
            }
        LoadErrors = errors.ToArray();
        return profiles.ToArray();
    }

    public static FilmSystemProfile Read(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new InvalidDataException(CoreText.T("校准配置文件超过 1 MiB。"));
        var profile = JsonSerializer.Deserialize<FilmSystemProfile>(File.ReadAllText(path))
            ?? throw new InvalidDataException(CoreText.T("系统色卡配置为空。"));
        profile.Validate();
        return profile;
    }

    public void Save(FilmSystemProfile profile)
    {
        profile.Validate();
        Directory.CreateDirectory(directory);
        Export(profile, Path.Combine(directory, profile.Id + ".json"));
    }

    public bool Delete(string id)
    {
        if (id is not { Length: 32 } || !Guid.TryParseExact(id, "N", out _)) throw new ArgumentException(CoreText.T("系统色卡配置 ID 无效。"), nameof(id));
        string path = Path.Combine(directory, id + ".json");
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    public static void Export(FilmSystemProfile profile, string path)
    {
        profile.Validate();
        if (profile.Sources.Any(s => string.Equals(Path.GetFullPath(s.Path), Path.GetFullPath(path),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            throw new IOException(CoreText.T("配置文件不能覆盖参考图像。"));
        var json = JsonSerializer.SerializeToUtf8Bytes(profile, Json);
        if (json.Length > 1024 * 1024) throw new InvalidDataException(CoreText.T("校准配置文件超过 1 MiB。"));
        ExportFile.Write(path, temp => File.WriteAllBytes(temp, json));
    }
}
