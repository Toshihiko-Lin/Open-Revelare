using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace OpenRevelare.Gui.Services;

public sealed record UpdateSource(string Name, string AssetUrl, string AssetName, long? AssetSize,
    string ChecksumUrl, string PageUrl)
{
    internal bool CanAutoUpdate => !string.IsNullOrWhiteSpace(AssetUrl) &&
        !string.IsNullOrWhiteSpace(AssetName) && Updater.IsHttpsUrl(ChecksumUrl);
}

public enum UpdateDownloadStage { FetchingChecksum, Downloading, Verifying }

public sealed record UpdateDownloadProgress(UpdateDownloadStage Stage, string SourceName,
    long BytesDownloaded, long? TotalBytes, double? BytesPerSecond);

public static partial class Updater
{
    private const long MaxAssetBytes = 512L * 1024 * 1024;
    private const int BufferSize = 81920;
    private const int MaxManifestBytes = 1024 * 1024;
    private static readonly HttpClient DownloadClient = new();
    private static string UpdatesRoot => Path.Combine(Settings.DataDir, "updates");

    internal static Dictionary<string, string> ParseSha256Sums(string content)
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            ReadOnlySpan<char> entry = line.AsSpan().Trim().TrimStart('\uFEFF').TrimStart();
            if (entry.Length <= 65 || entry[0] == '#' || !char.IsWhiteSpace(entry[64])) continue;
            var hash = entry[..64];
            if (hash.ContainsAnyExcept("0123456789abcdefABCDEF")) continue;
            string name = AssetFileName(entry[65..].Trim().TrimStart('*').ToString());
            if (name.Length > 0) hashes[name] = hash.ToString().ToLowerInvariant();
        }
        return hashes;
    }

    // Release assets are flat. Accept either separator in a manifest regardless of host OS.
    private static string AssetFileName(string name) => Path.GetFileName(name.Trim().Replace('\\', '/'));

    private static bool IsValidAssetFileName(string name) =>
        name is not ("" or "." or "..") && !name.Contains(':') && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsVersionDir(string name) => name.Length <= 43 && name.All(c => char.IsAsciiDigit(c) || c == '.') &&
        (Version.TryParse(name, out _) || int.TryParse(name, out _));

    private static string SanitizeVersionDir(string version) => IsVersionDir(version) ? version
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version))).ToLowerInvariant();

    public static Task<string> DownloadAndVerifyAsync(UpdateInfo info, bool preferMirror,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct) =>
        DownloadAndVerifyAsync(info, preferMirror, progress, ct, DownloadClient, UpdatesRoot);

    internal static async Task<string> DownloadAndVerifyAsync(UpdateInfo info, bool preferMirror,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct, HttpClient http, string updatesRootDir,
        long maxAssetBytes = MaxAssetBytes)
    {
        ct.ThrowIfCancellationRequested();
        string targetDir = Path.GetFullPath(Path.Combine(updatesRootDir, SanitizeVersionDir(info.Version)));
        UpdateSource?[] ordered = preferMirror ? [info.MirrorSource, info.PrimarySource]
            : [info.PrimarySource, info.MirrorSource];
        var failures = new List<Exception>();
        foreach (var source in ordered.OfType<UpdateSource>().Where(source => source.CanAutoUpdate))
        {
            ct.ThrowIfCancellationRequested();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(TimeSpan.FromMinutes(10));
            try
            {
                return await DownloadFromSourceAsync(http, source, targetDir, maxAssetBytes, progress, attempt.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                or OperationCanceledException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                failures.Add(new IOException($"{source.Name}: {ex.Message}", ex));
            }
        }
        ct.ThrowIfCancellationRequested();
        throw new IOException(Loc.T("无法下载并校验更新。请重试或使用浏览器下载。"), new AggregateException(failures));
    }

    private static async Task<string> DownloadFromSourceAsync(HttpClient http, UpdateSource source, string targetDir, long limit,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        string name = AssetFileName(source.AssetName);
        if (!IsValidAssetFileName(name))
            throw new InvalidDataException(Loc.T("发布中的安装包文件名无效。"));

        string target = Path.Combine(targetDir, name);
        progress?.Report(new(UpdateDownloadStage.FetchingChecksum, source.Name, 0, null, null));
        string expected = await FetchChecksumAsync(http, source.ChecksumUrl, name, ct).ConfigureAwait(false);

        if (File.Exists(target))
        {
            await using (var cached = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true))
            {
                progress?.Report(new(UpdateDownloadStage.Verifying, source.Name, cached.Length, cached.Length, null));
                if (cached.Length <= limit && (source.AssetSize is not > 0 || cached.Length == source.AssetSize)
                    && MatchesHash(await SHA256.HashDataAsync(cached, ct).ConfigureAwait(false), expected))
                {
                    ct.ThrowIfCancellationRequested();
                    return target;
                }
            }
            File.Delete(target);
        }

        Directory.CreateDirectory(targetDir);
        // A separate temporary file lets a second process stream without truncating this attempt.
        string part = Path.Combine(targetDir, $".{Guid.NewGuid():N}.part");
        try
        {
            await StreamAssetAsync(http, source, expected, part, limit, progress, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(part, target, overwrite: true);
            return target;
        }
        finally { TryDelete(part); }
    }

    private static async Task<string> FetchChecksumAsync(HttpClient http, string url, string name, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var hashes = await ReadChecksumManifestAsync(http, url, timeout.Token).ConfigureAwait(false);
        if (hashes.TryGetValue(name, out var expected)) return expected;
        throw new InvalidDataException(Loc.T("SHA-256 校验文件中缺少此安装包的有效校验值。"));
    }

    private static async Task<Dictionary<string, string>> ReadChecksumManifestAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var response = await GetDownloadResponseAsync(http, url, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > MaxManifestBytes)
            throw new InvalidDataException(Loc.T("SHA-256 校验文件超过大小上限。"));
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[MaxManifestBytes + 1];
        int count = await input.ReadAtLeastAsync(buffer, buffer.Length, false, ct).ConfigureAwait(false);
        if (count > MaxManifestBytes) throw new InvalidDataException(Loc.T("SHA-256 校验文件超过大小上限。"));
        return ParseSha256Sums(Encoding.UTF8.GetString(buffer, 0, count));
    }

    private static async Task StreamAssetAsync(HttpClient http, UpdateSource source, string expected, string part, long limit,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken ct)
    {
        long? expectedSize = source.AssetSize is > 0 ? source.AssetSize : null;
        if (expectedSize > limit) throw AssetTooLarge();
        progress?.Report(new(UpdateDownloadStage.Downloading, source.Name, 0, expectedSize, null));
        using var response = await GetDownloadResponseAsync(http, source.AssetUrl, ct).ConfigureAwait(false);
        long? declaredSize = response.Content.Headers.ContentLength;
        if (declaredSize > limit) throw AssetTooLarge();
        long? size = expectedSize ?? (declaredSize is > 0 ? declaredSize : null);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var clock = Stopwatch.StartNew();
        long total = 0, lastBytes = 0;
        TimeSpan lastReport = TimeSpan.Zero;
        double? speed = null;
        void ReportDownload(TimeSpan now)
        {
            if (now > lastReport && total > lastBytes)
            {
                double recent = (total - lastBytes) / (now - lastReport).TotalSeconds;
                speed = speed is double previous ? 0.75 * previous + 0.25 * recent : recent;
            }
            progress?.Report(new(UpdateDownloadStage.Downloading, source.Name, total, size, speed));
            lastReport = now;
            lastBytes = total;
        }

        ReportDownload(TimeSpan.Zero);
        await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true))
        {
            byte[] buffer = new byte[BufferSize];
            int count;
            while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > limit) throw AssetTooLarge();
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                TimeSpan now = clock.Elapsed;
                if (now - lastReport >= TimeSpan.FromMilliseconds(100)) ReportDownload(now);
            }
        }
        ReportDownload(clock.Elapsed);
        progress?.Report(new(UpdateDownloadStage.Verifying, source.Name, total, size, null));
        if (!MatchesHash(hash.GetHashAndReset(), expected))
            throw new InvalidDataException(Loc.T("安装包的 SHA-256 校验失败。"));
        if (expectedSize.HasValue && total != expectedSize.Value)
            throw new InvalidDataException(Loc.T("下载的安装包大小与发布信息不符。"));
    }

    private static bool MatchesHash(byte[] actual, string expected) =>
        Convert.ToHexString(actual).Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static InvalidDataException AssetTooLarge() => new(Loc.T("安装包超过 512 MB 的下载上限。"));

    private static async Task<HttpResponseMessage> GetDownloadResponseAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var headers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headers.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("OpenRevelare", AppInfo.Version));
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token).ConfigureAwait(false);
        try
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                throw new InvalidDataException(Loc.T("下载服务器返回了网页，未提供更新文件。"));
            return response;
        }
        catch { response.Dispose(); throw; }
    }

    public static void CleanupOldDownloads(string currentVersion, string? updatesRootDir = null)
    {
        string root = updatesRootDir ?? UpdatesRoot;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                string version = Path.GetFileName(dir);
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    if (IsVersionDir(version) && Compare(version, currentVersion) <= 0) Directory.Delete(dir, recursive: true);
                    else
                    {
                        // A partial for a future version may still belong to another running instance.
                        foreach (string part in Directory.EnumerateFiles(dir, "*.part"))
                            if (File.GetLastWriteTimeUtc(part) < DateTime.UtcNow.AddDays(-1)) TryDelete(part);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            foreach (string part in Directory.EnumerateFiles(root, "*.part")) TryDelete(part);
            TryDelete(Path.Combine(root, "apply-macos-update.sh"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
