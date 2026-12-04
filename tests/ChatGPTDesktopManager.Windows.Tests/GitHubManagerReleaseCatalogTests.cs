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
        }
        else
        {
            Assert.Null(result);
        }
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
