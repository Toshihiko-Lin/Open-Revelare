using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenRevelare.Gui.Services;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class UpdaterTests : IDisposable
{
    [Theory]
    [InlineData("failed", UpdateCheckStatus.NetworkUnavailable)]
    [InlineData("gitee", UpdateCheckStatus.UpToDate)]
    [InlineData("fallback", UpdateCheckStatus.UpToDate)]
    [InlineData("newer", UpdateCheckStatus.UpdateAvailable)]
    public async Task Detailed_check_reports_mirror_reachability(string scenario, UpdateCheckStatus expected)
    {
        using var http = Client((request, _) =>
        {
            if (request.RequestUri!.Host == "gitee.com" && scenario == "gitee") return Release("1.0.0", false, false);
            if (request.RequestUri.Host == "api.github.com" && scenario == "newer") return Release("2.0.0", false, false);
            if (request.RequestUri.Host == "github.com" && scenario == "fallback")
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri($"https://github.com/{Updater.Repo}/releases/tag/v1.0.0");
                return response;
            }
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var result = await Updater.CheckDetailedAsync("1.0.0", http);
        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == UpdateCheckStatus.UpdateAvailable, result.Info is not null);
    }
    private const string AssetName = "OpenRevelare-2.0.0.AppImage";
    private const string GitHubTagPage = $"https://github.com/{Updater.Repo}/releases/tag/v2.0.0";
    private const string GitHubDownloadBase = $"https://github.com/{Updater.Repo}/releases/download/v2.0.0";
    private const string GitHubManifestUrl = $"{GitHubDownloadBase}/SHA256SUMS.txt";
    private static string PlatformAssetName => OperatingSystem.IsMacOS()
        ? (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "package-arm64.dmg" : "package-x86_64.dmg")
        : OperatingSystem.IsLinux() ? "package.AppImage" : "package.exe";
    private static readonly byte[] Package = Encoding.UTF8.GetBytes("verified update package");
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Package)).ToLowerInvariant();
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"openrevelare-update-test-{Guid.NewGuid():N}");

    [Fact]
    public void Parses_only_valid_checksum_lines_and_normalizes_asset_names()
    {
        string content = $"""
              # comment
            {Hash.ToUpperInvariant()}  ./first.EXE
            {Hash} *sub/second package.AppImage
            {Hash}	*sub\third.dmg
            {Hash}  spaces in the name.exe
            {Hash[..63]}  short.exe
            {Hash}a  long.exe
            {new string('Ｆ', 64)}  unicode.exe
            {new string('g', 64)}  invalid.exe
            {Hash}  *
            """;

        var entries = Updater.ParseSha256Sums("\uFEFF" + content.ReplaceLineEndings("\r\n"));
        Assert.Equal(4, entries.Count);
        Assert.Equal(Hash, entries["First.exe"]);
        Assert.Equal(Hash, entries["second PACKAGE.appimage"]);
        Assert.Equal(Hash, entries["third.dmg"]);
        Assert.Equal(Hash, entries["spaces in the name.exe"]);
    }

    [Theory]
    [InlineData(".exe", "x86_64", "OpenRevelare-setup.EXE", 100)]
    [InlineData(".appimage", "x86_64", "OpenRevelare.AppImage", 200)]
    [InlineData(".dmg", "x86_64", "OpenRevelare-x86_64.dmg", 300)]
    [InlineData(".dmg", "arm64", "OpenRevelare-arm64.dmg", 400)]
    public void Reads_platform_asset_size_and_checksum_from_same_release(string extension, string arch, string asset, int size)
    {
        var assets = JsonNode.Parse("""
            [
              {"name":"source.zip", "browser_download_url":"https://example.test/source.zip"},
              {"name":"OpenRevelare-malicious.exe", "browser_download_url":"file:///tmp/evil.exe", "size":50},
              {"name":"SHA256SUMS.txt", "browser_download_url":"javascript:alert(1)"},
              {"name":"sHa256SuMs.TxT", "browser_download_url":"https://example.test/sums"},
              {"name":"OpenRevelare-setup.EXE", "browser_download_url":"https://example.test/setup.exe", "size":100},
              {"name":"OpenRevelare.AppImage", "browser_download_url":"https://example.test/appimage", "size":200},
              {"name":"OpenRevelare-x86_64.dmg", "browser_download_url":"https://example.test/intel", "size":300},
              {"name":"OpenRevelare-arm64.dmg", "browser_download_url":"https://example.test/arm", "size":400}
            ]
            """)!.AsArray();

        var result = Updater.ReadSource(assets, "GitHub", "https://example.test/release", extension, arch);
        Assert.True(result.CanAutoUpdate);
        Assert.Equal(asset, result.AssetName);
        Assert.Equal(size, result.AssetSize);
        Assert.Equal("https://example.test/sums", result.ChecksumUrl);
    }

    [Theory]
    [InlineData("2.0.0", true, true, true, true)]
    [InlineData("2.0.0", true, false, true, false)]
    [InlineData("2.0.0", false, true, true, false)]
    [InlineData("2.0.0", false, false, true, false)]
    [InlineData("1.9.0", true, false, false, false)]
    [InlineData("1.9.0", true, true, true, false)]
    public async Task Release_merge_preserves_precedence_and_uses_only_same_version_mirror(
        string giteeVersion, bool githubHasAsset, bool githubHasChecksum, bool canUpdate, bool hasMirror)
    {
        using var http = Client((request, _) => request.RequestUri!.Host == "api.github.com"
            ? Release("v2.0.0", githubHasAsset, githubHasChecksum)
            : Release(giteeVersion, hasAsset: true, hasChecksum: true));

        var info = Assert.IsType<Updater.UpdateInfo>(await Updater.CheckAsync("1.0.0", http));
        Assert.Equal("2.0.0", info.Version);
        Assert.Equal("2026-12-10", info.ReleaseDate);
        Assert.Equal("What's new", info.Changelog);
        Assert.Equal("GitHub", info.PrimarySource!.Name);
        Assert.Equal(githubHasAsset ? "https://example.test/package" : "https://example.test/release", info.DownloadUrl);
        Assert.Equal(giteeVersion == "2.0.0" ? "Gitee" : null, info.MirrorSource?.Name);
        Assert.Equal(canUpdate, info.CanAutoUpdate);
        Assert.Equal(hasMirror, info.HasMirrorAutoUpdate);
    }

    [Fact]
    public async Task Gitee_is_the_primary_source_when_GitHub_does_not_answer()
    {
        using var http = Client((request, _) => request.RequestUri!.Host == "api.github.com"
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Release("2.0.0", hasAsset: true, hasChecksum: true));
        var info = Assert.IsType<Updater.UpdateInfo>(await Updater.CheckAsync("1.0.0", http));
        Assert.Equal("Gitee", info.PrimarySource!.Name);
        Assert.True(info.CanAutoUpdate);
        Assert.False(info.HasMirrorAutoUpdate);
    }

    [Fact]
    public async Task Same_version_mirror_download_uses_the_canonical_checksum_when_its_own_is_missing()
    {
        using var http = Client((request, _) => request.RequestUri!.Host == "api.github.com"
            ? Release("v2.0.0", hasAsset: true, hasChecksum: true, host: "github.com")
            : Release("2.0.0", hasAsset: true, hasChecksum: false, host: "gitee.com"));

        var info = Assert.IsType<Updater.UpdateInfo>(await Updater.CheckAsync("1.0.0", http));
        Assert.True(info.CanAutoUpdate);
        Assert.True(info.HasMirrorAutoUpdate);
        Assert.Equal("https://github.com/sums", info.PrimarySource!.ChecksumUrl);
        Assert.Equal(info.PrimarySource.ChecksumUrl, info.MirrorSource!.ChecksumUrl);

        var urls = new List<string>();
        using var downloadHttp = Client((request, _) =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            urls.Add(url);
            return url == "https://github.com/sums" ? PlatformManifest() : Binary(Package);
        });

        string file = await Download(info, downloadHttp, preferMirror: true);
        Assert.Equal(new[] { "https://github.com/sums", "https://gitee.com/package" }, urls);
        Assert.Equal(Package, File.ReadAllBytes(file));
        AssertOnlyFinalFile(file);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GitHub_rate_limit_uses_web_manifest_and_same_version_Gitee_metadata(bool followedRedirect)
    {
        var webRequests = new List<(HttpMethod Method, string Url)>();
        using var http = Client((request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com") return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (uri.Host == "gitee.com") return Release("v2.0.0", hasAsset: true, hasChecksum: false, host: "gitee.com");

            webRequests.Add((request.Method, uri.AbsoluteUri));
            return uri.AbsoluteUri == Updater.ReleasesPageUrl ? LatestRedirect(followedRedirect) : PlatformManifest();
        });

        var info = Assert.IsType<Updater.UpdateInfo>(await Updater.CheckAsync("1.0.0", http));
        Assert.Equal(new[] { (HttpMethod.Head, Updater.ReleasesPageUrl), (HttpMethod.Get, GitHubManifestUrl) }, webRequests);
        Assert.Equal("2.0.0", info.Version);
        Assert.Equal("2026-12-10", info.ReleaseDate);
        Assert.Equal("What's new", info.Changelog);
        Assert.Equal("GitHub", info.PrimarySource!.Name);
        Assert.Equal(GitHubManifestUrl, info.PrimarySource.ChecksumUrl);
        Assert.Equal(GitHubTagPage, info.PrimarySource.PageUrl);
        Assert.Equal(PlatformAssetName, info.PrimarySource.AssetName);
        Assert.Equal($"{GitHubDownloadBase}/{PlatformAssetName}", info.DownloadUrl);
        Assert.Equal("https://gitee.com/package", info.MirrorDownloadUrl);
        Assert.Equal("Gitee", info.MirrorSource!.Name);
        Assert.Equal(GitHubManifestUrl, info.MirrorSource.ChecksumUrl);
        Assert.True(info.CanAutoUpdate);
        Assert.True(info.HasMirrorAutoUpdate);
    }

    [Theory]
    [InlineData("forbidden")]
    [InlineData("network")]
    [InlineData("invalid-json")]
    [InlineData("json-array")]
    public async Task GitHub_web_fallback_finds_a_verified_update_even_when_Gitee_is_unreachable(string apiFailure)
    {
        using var http = Client((request, _) => request.RequestUri!.AbsoluteUri switch
        {
            Updater.LatestReleaseUrl => apiFailure switch
            {
                "forbidden" => new HttpResponseMessage(HttpStatusCode.Forbidden),
                "network" => throw new HttpRequestException("API unreachable"),
                "invalid-json" => Text("<html>proxy error</html>", "text/html"),
                _ => Text("[]", "application/json"),
            },
            Updater.ReleasesPageUrl => LatestRedirect(),
            GitHubManifestUrl => PlatformManifest(),
            _ => throw new HttpRequestException("Gitee unreachable"),
        });

        var info = Assert.IsType<Updater.UpdateInfo>(await Updater.CheckAsync("1.0.0", http));
        Assert.Equal("2.0.0", info.Version);
        Assert.Equal("GitHub", info.PrimarySource!.Name);
        Assert.Equal(GitHubManifestUrl, info.PrimarySource.ChecksumUrl);
        Assert.True(info.CanAutoUpdate);
        Assert.False(info.HasMirrorAutoUpdate);
    }

    [Theory]
    [InlineData("up-to-date", false)]
    [InlineData("no-checksum", true)]
    [InlineData("invalid-field", false)]
    public async Task GitHub_web_fallback_skips_a_successful_API_object(string release, bool expectedUpdate)
    {
        int webRequests = 0;
        using var http = Client((request, _) =>
        {
            switch (request.RequestUri!.Host)
            {
                case "api.github.com":
                    return release == "invalid-field" ? Text("""{"tag_name":42}""", "application/json")
                        : Release(release == "up-to-date" ? "v1.0.0" : "v2.0.0", hasAsset: true, hasChecksum: false);
                case "github.com":
                    webRequests++;
                    return LatestRedirect();
                default:
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
        });

        var info = await Updater.CheckAsync("1.0.0", http);
        Assert.Equal(0, webRequests);
        if (!expectedUpdate) Assert.Null(info);
        else Assert.False(Assert.IsType<Updater.UpdateInfo>(info).CanAutoUpdate);
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("missing", true)]
    [InlineData("html", false)]
    [InlineData("oversize-header", false)]
    [InlineData("oversize-stream", false)]
    [InlineData("no-platform", false)]
    public async Task Unusable_web_manifest_preserves_release_page_and_any_verifiable_mirror(string failure, bool giteeHasChecksum)
    {
        const int oversizedLength = (1024 * 1024) + 1;
        using var http = Client((request, _) => request.RequestUri!.AbsoluteUri switch
        {
            Updater.LatestReleaseUrl => new HttpResponseMessage(HttpStatusCode.Forbidden),
            Updater.ReleasesPageUrl => LatestRedirect(),
            GitHubManifestUrl => failure switch
            {
                "missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "html" => Text($"{Hash}  {PlatformAssetName}", "TEXT/HTML"),
                "oversize-header" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{Hash}  {PlatformAssetName}") { Headers = { ContentLength = oversizedLength } },
                },
                "oversize-stream" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new UnknownLengthStream(
                        Encoding.UTF8.GetBytes($"{Hash}  {PlatformAssetName}\n".PadRight(oversizedLength)))),
                },
                _ => Text($"{Hash}  source.zip\n{Hash}  invalid:{PlatformAssetName}\ninvalid  {PlatformAssetName}"),
            },
            _ => Release("2.0.0", hasAsset: true, hasChecksum: giteeHasChecksum, host: "gitee.com"),
        });

        var info = Assert.IsType<Updater.UpdateInfo>(await Updater.CheckAsync("1.0.0", http));
        Assert.Equal("2.0.0", info.Version);
        Assert.Equal(GitHubTagPage, info.DownloadUrl);
        Assert.Equal(GitHubTagPage, info.PrimarySource!.PageUrl);
        Assert.Empty(info.PrimarySource.AssetUrl);
        Assert.Empty(info.PrimarySource.ChecksumUrl);
        Assert.Equal(giteeHasChecksum ? "https://gitee.com/sums" : "", info.MirrorSource!.ChecksumUrl);
        Assert.Equal(giteeHasChecksum, info.CanAutoUpdate);
        Assert.False(info.HasMirrorAutoUpdate);
    }

    [Theory]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1", "v1.12.1")]
    [InlineData("http://GITHUB.com/TOSHIHIKO-LIN/Open-Revelare/releases/tag/V1.12.1/", "V1.12.1")]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.2.3%2Bhotfix", "v1.2.3+hotfix")]
    [InlineData("https://example.test/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1", null)]
    [InlineData("https://github.com/other/Open-Revelare/releases/tag/v1.12.1", null)]
    [InlineData("ftp://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1", null)]
    [InlineData(Updater.ReleasesPageUrl, null)]
    [InlineData("/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/latest", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/../tag/v1.12.1", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1%2e%2e2", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1/extra", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1%2Fextra", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1%3Fextra", null)]
    [InlineData("https://github.com/Toshihiko-Lin/Open-Revelare/releases/tag/v1.12.1%23extra", null)]
    [InlineData(null, null)]
    public void Extracts_only_safe_tags_from_the_canonical_release_page(string? url, string? expected)
    {
        Uri? uri = url is null ? null : new Uri(url, UriKind.RelativeOrAbsolute);
        Assert.Equal(expected is not null, Updater.TryExtractGitHubReleaseTag(uri, out string tag));
        Assert.Equal(expected ?? "", tag);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelled_check_budget_skips_GitHub_web_requests(bool cancelledBeforeCheck)
    {
        using var budget = new CancellationTokenSource();
        if (cancelledBeforeCheck) budget.Cancel();
        var hosts = new List<string>();
        using var http = Client((request, _) =>
        {
            string host = request.RequestUri!.Host;
            hosts.Add(host);
            if (host == "api.github.com") budget.Cancel();
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });

        Assert.Null(await Updater.CheckAsync("1.0.0", http, budget.Token));
        if (cancelledBeforeCheck) Assert.Empty(hosts);
        else
        {
            Assert.Contains("api.github.com", hosts);
            Assert.DoesNotContain("github.com", hosts);
        }
    }

    [Fact]
    public void Api_asset_requires_a_safe_filename_and_an_HTTPS_manifest_for_auto_update()
    {
        var assets = JsonNode.Parse("""
            [
              {"name":"invalid:setup.exe", "browser_download_url":"https://example.test/invalid.exe"},
              {"name":"setup.exe", "browser_download_url":"https://example.test/setup.exe"},
              {"name":"SHA256SUMS.txt", "browser_download_url":"http://example.test/sums"}
            ]
            """)!.AsArray();
        var source = Updater.ReadSource(assets, "GitHub", "https://example.test/release", ".exe", "x86_64");
        Assert.Equal("setup.exe", source.AssetName);
        Assert.Empty(source.ChecksumUrl);
        Assert.False(source.CanAutoUpdate);
        Assert.False((source with { ChecksumUrl = "http://example.test/sums" }).CanAutoUpdate);
    }

    [Theory]
    [InlineData(false, "github.test", "gitee.test", "http")]
    [InlineData(true, "gitee.test", "github.test", "checksum")]
    [InlineData(false, "github.test", "gitee.test", "html")]
    [InlineData(false, "github.test", "gitee.test", "hash")]
    [InlineData(false, "github.test", "gitee.test", "size")]
    [InlineData(false, "github.test", "gitee.test", "timeout")]
    public async Task Invalid_or_unavailable_source_falls_back_in_requested_order(bool preferMirror,
        string first, string second, string failure)
    {
        var urls = new List<Uri>();
        using var http = Client((request, _) =>
        {
            var url = request.RequestUri!;
            urls.Add(url);
            Assert.Equal($"OpenRevelare/{AppInfo.Version}", request.Headers.UserAgent.ToString());
            if (url.AbsolutePath == "/sums")
                return url.Host == first && failure == "checksum" ? Text($"{Hash}  another.exe") : Manifest();
            if (url.Host == second) return Binary(Package);
            return failure switch
            {
                "http" => new HttpResponseMessage(HttpStatusCode.BadGateway),
                "html" => Text("<html>not a package</html>", "text/html"),
                "hash" => Binary(new byte[Package.Length]),
                "timeout" => throw new TaskCanceledException("request timed out"),
                _ => Binary(Package),
            };
        });
        var info = Info();
        if (failure == "size") info = info with { PrimarySource = info.PrimarySource! with { AssetSize = Package.Length + 1 } };

        string file = await Download(info, http, preferMirror);

        Assert.Equal(Package, File.ReadAllBytes(file));
        Assert.Equal(failure == "checksum" ? [first, second, second] : new[] { first, first, second, second },
            urls.Select(url => url.Host));
        AssertOnlyFinalFile(file);
    }

    [Fact]
    public async Task Download_uses_the_mirror_when_it_is_the_only_eligible_source()
    {
        var info = Info();
        info = info with { PrimarySource = info.PrimarySource! with { ChecksumUrl = "" } };
        using var http = Client((request, _) =>
        {
            Assert.Equal("gitee.test", request.RequestUri!.Host);
            return request.RequestUri.AbsolutePath == "/sums" ? Manifest() : Binary(Package);
        });
        Assert.Equal(Package, File.ReadAllBytes(await Download(info, http)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Oversize_content_is_rejected_before_streaming(bool fromMetadata)
    {
        const long tooLarge = (512L * 1024 * 1024) + 1;
        int assetRequests = 0;
        using var http = Client((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/sums") return Manifest();
            assetRequests++;
            var response = Binary(Package);
            response.Content.Headers.ContentLength = tooLarge;
            return response;
        });
        var source = Source("GitHub", "github.test") with { AssetSize = fromMetadata ? tooLarge : null };

        var failure = await Assert.ThrowsAsync<IOException>(() => Download(Info(source, mirror: false), http));
        var sources = Assert.IsType<AggregateException>(failure.InnerException);
        Assert.IsType<InvalidDataException>(Assert.Single(sources.InnerExceptions).InnerException);
        Assert.Equal(fromMetadata ? 0 : 1, assetRequests);
        AssertNoFiles();
    }

    [Fact]
    public async Task Size_limit_is_enforced_on_the_stream_when_length_is_unknown()
    {
        using var http = Client((request, _) => request.RequestUri!.AbsolutePath == "/sums" ? Manifest()
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new UnknownLengthStream(Package)) });
        var info = Info(Source("GitHub", "github.test") with { AssetSize = null }, mirror: false);
        var reports = new CapturingProgress();
        var failure = await Assert.ThrowsAsync<IOException>(() => Updater.DownloadAndVerifyAsync(info, false, reports,
            CancellationToken.None, http, _root, maxAssetBytes: Package.Length - 1));

        Assert.IsType<InvalidDataException>(Assert.Single(Assert.IsType<AggregateException>(failure.InnerException)
            .InnerExceptions).InnerException);
        Assert.Contains(reports.Items, report => report.Stage == UpdateDownloadStage.Downloading && report.TotalBytes is null);
        Assert.DoesNotContain(reports.Items, report => report.Stage == UpdateDownloadStage.Verifying);
        AssertNoFiles();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(null)]
    public async Task Nonpositive_or_unknown_metadata_size_does_not_override_checksum(long? metadataSize)
    {
        using var http = Client((request, _) => request.RequestUri!.AbsolutePath == "/sums" ? Manifest() : Binary(Package));
        var source = Source("GitHub", "github.test") with { AssetSize = metadataSize };
        Assert.Equal(Package, File.ReadAllBytes(await Download(Info(source, mirror: false), http)));
    }

    [Fact]
    public async Task Failed_verification_on_both_sources_leaves_no_package_or_partial_file()
    {
        using var http = Client((request, _) => request.RequestUri!.AbsolutePath == "/sums" ? Manifest() : Binary([0]));
        var failure = await Assert.ThrowsAsync<IOException>(() => Download(Info(), http));
        var sources = Assert.IsType<AggregateException>(failure.InnerException);
        Assert.Collection(sources.InnerExceptions,
            github => Assert.Contains("GitHub", github.Message), gitee => Assert.Contains("Gitee", gitee.Message));
        AssertNoFiles();
    }

    [Fact]
    public async Task Cancellation_during_stream_removes_partial_file_and_never_tries_mirror()
    {
        using var cancel = new CancellationTokenSource();
        using var http = Client((request, _) =>
        {
            Assert.Equal("github.test", request.RequestUri!.Host);
            return request.RequestUri.AbsolutePath == "/sums" ? Manifest() : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new CancelDuringReadStream(Package, () =>
                {
                    Assert.Single(Directory.EnumerateFiles(_root, "*.part", SearchOption.AllDirectories));
                    cancel.Cancel();
                })),
            };
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download(Info(), http, ct: cancel.Token));
        AssertNoFiles();
    }

    [Fact]
    public async Task Cached_package_is_rehashed_and_corrupt_cache_is_replaced()
    {
        int assets = 0, manifests = 0;
        using var http = Client((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/sums") { manifests++; return Manifest(); }
            assets++;
            return Binary(Package);
        });
        var reports = new CapturingProgress();

        var info = Info();
        string file = await Download(info, http, progress: reports);
        Assert.Equal(Path.Combine(_root, info.Version, AssetName), file);
        Assert.Contains(reports.Items, report => report.Stage == UpdateDownloadStage.Downloading &&
            report.BytesDownloaded == Package.Length && report.TotalBytes == Package.Length && report.BytesPerSecond > 0);

        reports.Items.Clear();
        Assert.Equal(file, await Download(info, http, progress: reports));
        Assert.Equal(new[] { UpdateDownloadStage.FetchingChecksum, UpdateDownloadStage.Verifying },
            reports.Items.Select(report => report.Stage));
        Assert.Equal(1, assets);
        File.WriteAllBytes(file, new byte[Package.Length]);
        Assert.Equal(file, await Download(info, http));
        Assert.Equal(2, assets);
        Assert.Equal(3, manifests);
        Assert.Equal(Package, File.ReadAllBytes(file));
        AssertOnlyFinalFile(file);
    }

    [Fact]
    public async Task Malformed_version_and_asset_paths_stay_inside_cache()
    {
        using var http = Client((request, _) => request.RequestUri!.AbsolutePath == "/sums" ? Manifest() : Binary(Package));
        var source = Source("GitHub", "github.test") with { AssetName = @"../../..\" + AssetName };
        var info = Info(source, mirror: false) with { Version = "../../outside" };
        string file = await Download(info, http);
        Assert.Equal(_root, Directory.GetParent(Path.GetDirectoryName(file)!)!.FullName);
        Assert.Equal(AssetName, Path.GetFileName(file));
    }

    [Fact]
    public void Cleanup_removes_obsolete_releases_and_stale_files_but_preserves_retry_cache()
    {
        string Touch(string relative, bool old = false)
        {
            string file = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "package");
            if (old) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
            return file;
        }

        string installed = Touch("2.0.0.1/package.exe"), obsolete = Touch("2.0.0/package.exe");
        string future = Touch("2.0.0.2/package.exe"), unrelated = Touch("notes/keep.txt");
        string stray = Touch("orphan.part"), helper = Touch("apply-macos-update.sh");
        string stale = Touch("2.0.0.2/stale.part", old: true), active = Touch("2.0.0.2/active.part");
        Updater.CleanupOldDownloads("2.0.0.1", _root);

        Assert.All(new[] { installed, obsolete, stray, helper, stale }, file => Assert.False(File.Exists(file)));
        Assert.All(new[] { future, unrelated, active }, file => Assert.True(File.Exists(file)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(installed)));
        Updater.CleanupOldDownloads("2.0.0.1", Path.Combine(_root, "missing"));
    }

    private static HttpResponseMessage LatestRedirect(bool followed = false)
    {
        if (followed)
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Head, GitHubTagPage),
            };
        return new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri($"/{Updater.Repo}/releases/tag/v2.0.0", UriKind.Relative) },
        };
    }

    private static HttpResponseMessage PlatformManifest() => Text($"""
        {Hash}  package.exe
        {Hash}  package.AppImage
        {Hash}  package-arm64.dmg
        {Hash}  package-x86_64.dmg
        """);

    private static HttpResponseMessage Release(string version, bool hasAsset, bool hasChecksum, string host = "example.test")
    {
        var assets = new JsonArray();
        if (hasAsset)
        {
            assets.Add(new JsonObject { ["name"] = PlatformAssetName, ["browser_download_url"] = $"https://{host}/package" });
        }
        if (hasChecksum)
            assets.Add(new JsonObject { ["name"] = "SHA256SUMS.txt", ["browser_download_url"] = $"https://{host}/sums" });
        return Text(new JsonObject
        {
            ["tag_name"] = version, ["html_url"] = $"https://{host}/release", ["assets"] = assets,
            ["body"] = "### What's new", [host == "gitee.com" ? "created_at" : "published_at"] = "2026-12-10T01:02:03Z",
        }.ToJsonString(), "application/json");
    }

    private static UpdateSource Source(string name, string host) =>
        new(name, $"https://{host}/package", AssetName, Package.Length, $"https://{host}/sums", $"https://{host}/release");

    private static Updater.UpdateInfo Info(UpdateSource? primary = null, bool mirror = true) =>
        new("2.0.0", "", "", "", PrimarySource: primary ?? Source("GitHub", "github.test"),
            MirrorSource: mirror ? Source("Gitee", "gitee.test") : null);

    private Task<string> Download(Updater.UpdateInfo info, HttpClient http, bool preferMirror = false,
        IProgress<UpdateDownloadProgress>? progress = null, CancellationToken ct = default) =>
        Updater.DownloadAndVerifyAsync(info, preferMirror, progress, ct, http, _root);

    private static HttpResponseMessage Manifest() => Text($"{Hash.ToUpperInvariant()} *./{AssetName.ToLowerInvariant()}\n");
    private static HttpResponseMessage Text(string text, string type = "text/plain") => new(HttpStatusCode.OK)
        { Content = new StringContent(text, Encoding.UTF8, type) };
    private static HttpResponseMessage Binary(byte[] bytes) => new(HttpStatusCode.OK)
        { Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } } };

    private void AssertNoFiles() => Assert.True(!Directory.Exists(_root) ||
        !Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Any());
    private void AssertOnlyFinalFile(string path) => Assert.Equal(path, Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories)));
    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send) => new(new Handler(send));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class CapturingProgress : IProgress<UpdateDownloadProgress>
    {
        public List<UpdateDownloadProgress> Items { get; } = [];
        public void Report(UpdateDownloadProgress value) => Items.Add(value);
    }

    private sealed class CancelDuringReadStream(byte[] bytes, Action cancel) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position == Length) cancel();
            return base.ReadAsync(buffer, ct);
        }
    }

    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request, cancellationToken));
    }
}
