using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class GitHubManagerReleaseCatalogTests
{
    private const string ReleaseRoot = "https://github.com/SMYQH/ChatGPTDesktopManager/releases/";
    private const string Tag = "v0.2.3.4";

    [Theory]
    [InlineData(Architecture.X64, "x64", "uploaded", 1024, true, true)]
    [InlineData(Architecture.Arm64, "arm64", "uploaded", 1024, true, true)]
    [InlineData(Architecture.Arm64, "x64", "uploaded", 1024, true, false)]
    [InlineData(Architecture.X64, null, "uploaded", 1024, true, false)]
    [InlineData(Architecture.X64, "x64", "starter", 1024, true, false)]
    [InlineData(Architecture.X64, "x64", "uploaded", 0, true, false)]
    [InlineData(Architecture.X64, "x64", "uploaded", 1024, false, false)]
    public async Task Offers_only_a_matching_uploaded_manager_package(Architecture architecture,
        string? assetArchitecture, string state, long size, bool correctUrl, bool expected)
    {
        var name = $"ChatGPTDesktopManager.App_0.2.3.4_{assetArchitecture}.msix";
        var release = JsonSerializer.Serialize(new
        {
            tag_name = Tag,
            draft = false,
            prerelease = false,
            html_url = ReleaseRoot + "tag/" + Tag,
            assets = assetArchitecture is null ? [] : new[]
            {
                new
                {
                    name,
                    state,
                    size,
                    browser_download_url = correctUrl
                        ? ReleaseRoot + "download/" + Tag + "/" + name
                        : "https://example.test/" + name
                }
            }
        });
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, release));
        var catalog = new GitHubManagerReleaseCatalog(http, architecture);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        if (expected)
        {
            Assert.NotNull(result);
            Assert.Equal(new Version(0, 2, 3, 4), result.Version);
            Assert.Equal(new Uri(ReleaseRoot + "tag/" + Tag), result.ReleasePage);
            Assert.Equal(name, result.PackageFileName);
        }
        else
        {
            Assert.Null(result);
        }
    }

    [Theory]
    [InlineData(Architecture.X64, "x64", 'a')]
    [InlineData(Architecture.Arm64, "arm64", 'b')]
    public async Task Reports_the_filename_and_digest_from_the_same_native_asset(Architecture architecture,
        string architectureLabel, char digestDigit)
    {
        var release = MakeRelease(
            MakeAsset("x64", "sha256:" + new string('a', 64)),
            MakeAsset("arm64", "sha256:" + new string('b', 64)));
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, release));
        var catalog = new GitHubManagerReleaseCatalog(http, architecture);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal($"ChatGPTDesktopManager.App_0.2.3.4_{architectureLabel}.msix", result.PackageFileName);
        Assert.Equal(new string(digestDigit, 64), result.PackageSha256);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sha256:short")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData(1234)]
    public async Task Offers_the_manual_release_without_an_invalid_digest(object? digest)
    {
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, MakeRelease(MakeAsset("x64", digest))));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("ChatGPTDesktopManager.App_0.2.3.4_x64.msix", result.PackageFileName);
        Assert.Null(result.PackageSha256);
    }

    private static string MakeRelease(params object[] assets) => JsonSerializer.Serialize(new
    {
        tag_name = Tag,
        draft = false,
        prerelease = false,
        html_url = ReleaseRoot + "tag/" + Tag,
        assets
    });

    private static object MakeAsset(string architecture, object? digest)
    {
        var name = $"ChatGPTDesktopManager.App_0.2.3.4_{architecture}.msix";
        return new { name, state = "uploaded", size = 1024, browser_download_url = ReleaseRoot + "download/" + Tag + "/" + name, digest };
    }

    [Fact]
    public async Task A_missing_public_release_produces_no_offer()
    {
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.NotFound, "{}"));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        Assert.Null(await catalog.CheckAsync(TestContext.Current.CancellationToken));
    }

    private sealed class ReleaseHandler(HttpStatusCode status, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/repos/SMYQH/ChatGPTDesktopManager/releases/latest",
                request.RequestUri?.AbsoluteUri);
            Assert.Equal("2026-03-10", Assert.Single(request.Headers.GetValues("X-GitHub-Api-Version")));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }
    }
}
