using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenRevelare.Gui.Services;

public enum UpdateCheckStatus { UpdateAvailable, UpToDate, NetworkUnavailable }
public sealed record UpdateCheckResult(UpdateCheckStatus Status, Updater.UpdateInfo? Info = null);

/// <summary>
/// Best-effort update check. Returns the newest advertised release only when it is ahead of the
/// running build. Network, parse, and rate-limit failures stay silent so a failed update check
/// never surfaces as an error.
///
/// TWO MIRRORS, asked at the same time:
/// <list type="bullet">
///   <item><b>GitHub Releases</b> — the canonical one.</item>
///   <item><b>Gitee Releases</b> — the same builds, moved across by hand at release time.</item>
/// </list>
/// api.github.com is unreachable from much of mainland China, which is most of this project's
/// users: on GitHub alone their check does not fail, it hangs and then silently gives up, and
/// they never hear that a release happened.
///
/// BOTH links are handed back, not one. An earlier version raced the two and returned whichever
/// answered first, preferring GitHub whenever it was done — which meant a reachable GitHub always
/// won and the Gitee link was unreachable in practice, while users behind the block only saw Gitee
/// because GitHub had burnt the whole timeout first. Reachability is not something this code can
/// infer: a proxied GitHub answers the API fine and still cannot serve a release asset. So the
/// notice offers both and lets the user pick, and <see cref="CheckAsync"/> waits for both.
///
/// The two APIs are near enough identical — <c>tag_name</c>, a Markdown <c>body</c>, and an
/// <c>assets</c> array of name + browser_download_url — that one parser reads both. Gitee tags
/// are bare ("1.0.0") where GitHub's carry a v ("v1.0.0"), and Gitee dates the release with
/// <c>created_at</c> rather than <c>published_at</c>; both are handled in <see cref="FromApiAsync"/>.
///
/// NOT the version.json manifest. That one still exists and is still what the pre-1.0 Python
/// build (APP_VERSION 0.8.0) polls, but it carries a single download_url — one Windows installer
/// for everybody — so it cannot tell a Linux user where their AppImage is. Leave it to the old
/// app; releases from 1.0.0 on are found through the release APIs above.
/// </summary>
public static partial class Updater
{
    public const string Repo = "Toshihiko-Lin/Open-Revelare";
    public const string LatestReleaseUrl = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{Repo}/releases/latest";

    /// <summary>The Gitee mirror still carries the pre-open-source product name, and its assets
    /// are still called Revelare-*. Nothing here matches on the product name — assets are picked
    /// by extension and architecture — so the mirror can be renamed without touching this.</summary>
    public const string GiteeRepo = "Toshihiko-Lin/revelare-release";
    public const string GiteeLatestReleaseUrl = $"https://gitee.com/api/v5/repos/{GiteeRepo}/releases/latest";
    public const string GiteeReleasesPageUrl = $"https://gitee.com/{GiteeRepo}/releases/latest";

    /// <summary>
    /// <see cref="Changelog"/> is always PLAIN TEXT — release bodies are Markdown and the notice
    /// dialog has no renderer, so flattening happens here rather than at the call site.
    ///
    /// <see cref="MirrorDownloadUrl"/> is the Gitee link and is empty when that mirror did not
    /// answer, did not carry this version yet (it is copied across by hand, so it can lag), or
    /// when Gitee is itself the source — in which case it is <see cref="DownloadUrl"/> that holds
    /// the Gitee link. The notice shows a second button only when this is non-empty.
    /// </summary>
    public sealed record UpdateInfo(
        string Version, string ReleaseDate, string DownloadUrl, string Changelog,
        string MirrorDownloadUrl = "", UpdateSource? PrimarySource = null, UpdateSource? MirrorSource = null)
    {
        public bool CanAutoUpdate => PrimarySource?.CanAutoUpdate == true || MirrorSource?.CanAutoUpdate == true;
        public bool HasMirrorAutoUpdate => PrimarySource?.CanAutoUpdate == true && MirrorSource?.CanAutoUpdate == true;
    }

    /// <summary>
    /// Opens a URL in the user's browser — the C# stand-in for Python's <c>webbrowser.open</c>,
    /// used by the update notice's 前往下载 button. Silent on failure: a missing browser must not
    /// take down the dialog that offered the link.
    /// </summary>
    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private static bool IsHttpUrl([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";

    internal static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// Asks both mirrors and returns a release only when it is newer than <paramref
    /// name="currentVersion"/>. 6 s for the background check at startup; the manual 检查更新…
    /// menu item passes 8 s.
    ///
    /// Waits for both so the notice can offer both links. The GitHub API and web fallback share
    /// the same deadline, so a blocked API cannot extend the check by another timeout.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(string currentVersion, int timeoutSec = 6)
        => (await CheckDetailedAsync(currentVersion, timeoutSec).ConfigureAwait(false)).Info;

    public static async Task<UpdateCheckResult> CheckDetailedAsync(string currentVersion, int timeoutSec = 8)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        // GitHub rejects requests without a User-Agent outright; Gitee does not mind one.
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"OpenRevelare/{currentVersion}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return await CheckDetailedAsync(currentVersion, http, budget.Token).ConfigureAwait(false);
    }

    internal static async Task<UpdateInfo?> CheckAsync(string currentVersion, HttpClient http, CancellationToken ct = default)
        => (await CheckDetailedAsync(currentVersion, http, ct).ConfigureAwait(false)).Info;

    internal static async Task<UpdateCheckResult> CheckDetailedAsync(string currentVersion, HttpClient http, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return new(UpdateCheckStatus.NetworkUnavailable);

        var githubTask = FromGitHubAsync(http, currentVersion, ct);
        var (reachedGitee, _, gitee) = await FromApiAsync(http, "Gitee", GiteeLatestReleaseUrl, GiteeReleasesPageUrl,
            currentVersion, ct).ConfigureAwait(false);
        var (reachedGitHub, github) = await githubTask.ConfigureAwait(false);
        var merged = Merge(github, gitee);
        return merged is not null ? new(UpdateCheckStatus.UpdateAvailable, merged)
            : new(reachedGitHub || reachedGitee ? UpdateCheckStatus.UpToDate : UpdateCheckStatus.NetworkUnavailable);
    }

    private static UpdateInfo? Merge(UpdateInfo? github, UpdateInfo? gitee)
    {
        // GitHub is canonical, so its release notes and version are the ones shown when both
        // answered; Gitee rides along as the second button. Where only Gitee answered it becomes
        // the whole notice, with no second button to offer.
        if (github is null) return gitee;
        if (gitee is null) return github;

        // Both answered. They are the same build unless the hand-copy to Gitee has not happened
        // yet, in which case Gitee still advertises the previous release — offering that as a
        // download for the version named in the notice would hand the user the wrong installer.
        if (gitee.Version != github.Version) return github;

        // Only the canonical release can supply a missing mirror checksum.
        var mirrorSource = gitee.PrimarySource;
        if (mirrorSource is not null && !string.IsNullOrWhiteSpace(mirrorSource.AssetUrl)
            && !string.IsNullOrWhiteSpace(mirrorSource.AssetName) && string.IsNullOrWhiteSpace(mirrorSource.ChecksumUrl)
            && github.PrimarySource is { } canonical && IsHttpsUrl(canonical.ChecksumUrl))
            mirrorSource = mirrorSource with { ChecksumUrl = canonical.ChecksumUrl };

        return github with
        {
            ReleaseDate = string.IsNullOrWhiteSpace(github.ReleaseDate) ? gitee.ReleaseDate : github.ReleaseDate,
            Changelog = string.IsNullOrWhiteSpace(github.Changelog) ? gitee.Changelog : github.Changelog,
            MirrorDownloadUrl = gitee.DownloadUrl,
            MirrorSource = mirrorSource,
        };
    }

    /// <summary>
    /// One mirror. <paramref name="pageUrl"/> is where the download button goes when the release
    /// carries nothing for this platform — a landing page still beats a dead button, and it is
    /// also what a source-only release should hand back.
    /// </summary>
    private static async Task<(bool Reached, bool ParsedObject, UpdateInfo? Info)> FromApiAsync(
        HttpClient http, string sourceName, string apiUrl, string pageUrl, string currentVersion, CancellationToken ct)
    {
        bool reachedApi = false;
        bool parsedObject = false;
        try
        {
            string json = await http.GetStringAsync(apiUrl, ct).ConfigureAwait(false);
            if (JsonNode.Parse(json) is not JsonObject d) return (false, false, null);
            parsedObject = true;
            // GitHub tags are "v1.2.3", Gitee's are "1.2.3"; the comparison wants bare numbers.
            string remote = (d["tag_name"]?.GetValue<string>() ?? "").TrimStart('v', 'V');
            if (remote.Length == 0 || !char.IsAsciiDigit(remote[0])) return (false, true, null);
            reachedApi = true;
            if (Compare(remote, currentVersion) <= 0) return (true, true, null);

            // published_at is GitHub's, created_at is Gitee's.
            string date = d["published_at"]?.GetValue<string>()
                          ?? d["created_at"]?.GetValue<string>() ?? "";
            if (date.Length >= 10) date = date[..10];        // 2026-08-06T…Z → 2026-08-06

            // Gitee's response has no html_url, hence the caller-supplied page.
            string? htmlUrl = d["html_url"]?.GetValue<string>();
            if (IsHttpUrl(htmlUrl)) pageUrl = htmlUrl;
            var (extension, arch) = CurrentPlatform();
            var source = ReadSource(d["assets"] as JsonArray, sourceName, pageUrl, extension, arch);
            return (true, true, new UpdateInfo(remote, date, source.AssetUrl.Length > 0 ? source.AssetUrl : source.PageUrl,
                MarkdownToText(d["body"]?.GetValue<string>() ?? ""), PrimarySource: source));
        }
        catch { return (reachedApi, parsedObject, null); }
    }

    private static async Task<(bool Reached, UpdateInfo? Info)> FromGitHubAsync(HttpClient http, string currentVersion, CancellationToken ct)
    {
        var (reachedApi, parsedObject, info) = await FromApiAsync(http, "GitHub", LatestReleaseUrl, ReleasesPageUrl,
            currentVersion, ct).ConfigureAwait(false);
        return parsedObject || ct.IsCancellationRequested ? (reachedApi, info)
            : await FromGitHubWebFallbackAsync(http, currentVersion, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The release redirect gives us the tag when the API is unavailable. The checksum manifest
    /// doubles as the asset list so the fallback only offers installers it can verify.
    /// </summary>
    private static async Task<(bool Reached, UpdateInfo? Info)> FromGitHubWebFallbackAsync(
        HttpClient http, string currentVersion, CancellationToken ct)
    {
        try
        {
            var latest = new Uri(ReleasesPageUrl);
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Head, latest);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            Uri? tagUri = null;
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                tagUri = new Uri(latest, location);
            else if (response.IsSuccessStatusCode)
                tagUri = response.RequestMessage?.RequestUri;
            if (!TryExtractGitHubReleaseTag(tagUri, out string tag)) return (false, null);

            string remote = tag.TrimStart('v', 'V');
            if (remote.Length == 0 || !char.IsAsciiDigit(remote[0])) return (false, null);
            if (Compare(remote, currentVersion) <= 0) return (true, null);

            string escapedTag = Uri.EscapeDataString(tag);
            string tagPageUrl = $"https://github.com/{Repo}/releases/tag/{escapedTag}";
            string downloadBase = $"https://github.com/{Repo}/releases/download/{escapedTag}";
            string checksumUrl = $"{downloadBase}/SHA256SUMS.txt";
            try
            {
                ct.ThrowIfCancellationRequested();
                var hashes = await ReadChecksumManifestAsync(http, checksumUrl, ct).ConfigureAwait(false);
                var (extension, arch) = CurrentPlatform();
                string? assetName = hashes.Keys.FirstOrDefault(name =>
                    IsValidAssetFileName(name) && IsPlatformAsset(name, extension, arch));
                if (assetName is not null)
                {
                    string assetUrl = $"{downloadBase}/{Uri.EscapeDataString(assetName)}";
                    return (true, new UpdateInfo(remote, "", assetUrl, "",
                        PrimarySource: new UpdateSource("GitHub", assetUrl, assetName, null, checksumUrl, tagPageUrl)));
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException) { }

            return (true, new UpdateInfo(remote, "", tagPageUrl, "",
                PrimarySource: new UpdateSource("GitHub", "", "", null, "", tagPageUrl)));
        }
        catch { return (false, null); }
    }

    internal static bool TryExtractGitHubReleaseTag(Uri? uri, out string tag)
    {
        tag = "";
        const string prefix = $"/{Repo}/releases/tag/";
        if (uri is not { IsAbsoluteUri: true, Scheme: "https" or "http" }
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        // Uri can erase traversal segments while canonicalizing a redirect.
        string originalPath = uri.OriginalString.Split('?', '#')[0];
        if (Regex.IsMatch(originalPath, @"[/\\](?:\.|%2[eE]){1,2}(?:[/\\]|$)")) return false;

        string candidate = Uri.UnescapeDataString(uri.AbsolutePath[prefix.Length..].TrimEnd('/'));
        if (candidate is "" or "." || candidate.IndexOfAny(['/', '\\', '?', '#']) >= 0
            || candidate.Contains("..", StringComparison.Ordinal) || candidate.Equals("latest", StringComparison.OrdinalIgnoreCase))
            return false;

        tag = candidate;
        return true;
    }

    private static (string Extension, string Arch) CurrentPlatform() =>
        (OperatingSystem.IsMacOS() ? ".dmg" : OperatingSystem.IsLinux() ? ".appimage" : ".exe",
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x86_64");

    private static bool IsPlatformAsset(string name, string extension, string arch) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
        && (extension != ".dmg" || name.Contains(arch, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The release asset for the platform we are running on, matched on the file name the
    /// packaging scripts produce (setup.exe / .AppImage / -arm64|-x86_64.dmg). Both mirrors use
    /// the same names. Gitee additionally lists the source archives it generates for every tag
    /// (1.0.0.zip, 1.0.0.tar.gz); neither matches an extension below, so they are skipped.
    /// </summary>
    internal static UpdateSource ReadSource(JsonArray? assets, string sourceName, string pageUrl,
        string extension, string arch)
    {
        string assetUrl = "", assetName = "", checksumUrl = "";
        long? assetSize = null;
        if (assets is not null)
        {
            foreach (var asset in assets.OfType<JsonObject>())
            {
                string name = asset["name"]?.GetValue<string>() ?? "";
                string? url = asset["browser_download_url"]?.GetValue<string>();
                if (!IsHttpUrl(url)) continue;

                if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) && IsHttpsUrl(url))
                    checksumUrl = url;
                string fileName = AssetFileName(name);
                if (assetUrl.Length == 0 && IsValidAssetFileName(fileName) && IsPlatformAsset(fileName, extension, arch))
                {
                    assetName = name;
                    assetUrl = url;
                    if (asset["size"] is JsonValue size && size.TryGetValue(out long bytes)) assetSize = bytes;
                }
            }
        }
        return new(sourceName, assetUrl, assetName, assetSize, checksumUrl, pageUrl);
    }

    /// <summary>
    /// Minimal Markdown→text for a release body. The notice is a plain TextBlock with no
    /// renderer, so <c>### macOS 首次打开</c> and <c>**Beta**</c> would otherwise reach the user
    /// as punctuation. A de-emphasiser, not a parser: it handles the marks this project's release
    /// notes actually use and leaves everything else — links included — legible as written.
    /// </summary>
    private static string MarkdownToText(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\r\n", "\n");                                              // Gitee sends CRLF
        s = Regex.Replace(s, @"^\s{0,3}#{1,6}\s*", "", RegexOptions.Multiline);   // ### heading
        s = Regex.Replace(s, @"^\s{0,3}>\s?", "", RegexOptions.Multiline);        // > quote
        s = Regex.Replace(s, @"(\*\*|__)(.+?)\1", "$2", RegexOptions.Singleline); // **bold**
        s = Regex.Replace(s, "`([^`]*)`", "$1");                                  // `code`
        // Trim, and never let more than one blank line through: both mirrors write their notes
        // for a page with margins, and the notice is a dialog that has to stay one screen.
        return Regex.Replace(s.Trim(), @"\n{3,}", "\n\n");
    }

    /// <summary>Compare dotted versions (including four-part hotfixes) component-wise. &gt;0 when a is newer.</summary>
    internal static int Compare(string a, string b)
    {
        int[] pa = Parse(a), pb = Parse(b);
        int n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int va = i < pa.Length ? pa[i] : 0, vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    private static int[] Parse(string v)
    {
        string[] parts = v.Trim().Split('.');
        var outp = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++) int.TryParse(parts[i], out outp[i]);
        return outp;
    }
}
