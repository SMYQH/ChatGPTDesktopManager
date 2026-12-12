using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class GitHubManagerReleaseCatalogTests
{
    private const string ReleaseRoot = "https://github.com/SMYQH/ChatGPTDesktopManager/releases/";
    private const string Tag = "v0.2.3.4";

    [Theory]
    [InlineData(Architecture.X64, "Setup.exe", "uploaded", 1024, true, true)]
    [InlineData(Architecture.Arm64, "Setup.exe", "uploaded", 1024, true, true)]
    [InlineData(Architecture.X86, "Setup.exe", "uploaded", 1024, true, false)]
    [InlineData(Architecture.X64, "protable.zip", "uploaded", 1024, true, false)]
    [InlineData(Architecture.Arm64, "ChatGPTDesktopManager.App_0.2.3.4_arm64.msix", "uploaded", 1024, true, false)]
    [InlineData(Architecture.X64, null, "uploaded", 1024, true, false)]
    [InlineData(Architecture.X64, "Setup.exe", "starter", 1024, true, false)]
    [InlineData(Architecture.X64, "Setup.exe", "uploaded", 0, true, false)]
    [InlineData(Architecture.X64, "Setup.exe", "uploaded", 1024, false, false)]
    public async Task Offers_only_the_uploaded_manager_installer_on_supported_architectures(Architecture architecture,
        string? name, string state, long size, bool correctUrl, bool expected)
    {
        var release = JsonSerializer.Serialize(new
        {
            tag_name = Tag,
            draft = false,
            prerelease = false,
            html_url = ReleaseRoot + "tag/" + Tag,
            assets = name is null ? [] : new[]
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
    [InlineData(Architecture.X64)]
    [InlineData(Architecture.Arm64)]
    public async Task Reports_the_installer_digest_instead_of_the_portable_zip_digest(Architecture architecture)
    {
        var release = MakeRelease(
            MakeAsset("protable.zip", "sha256:" + new string('a', 64)),
            MakeAsset("Setup.exe", "sha256:" + new string('b', 64)));
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, release));
        var catalog = new GitHubManagerReleaseCatalog(http, architecture);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Setup.exe", result.PackageFileName);
        Assert.Equal(new string('b', 64), result.PackageSha256);
        Assert.Equal(1024, result.PackageSize);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sha256:short")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData(1234)]
    public async Task Offers_the_manual_release_without_an_invalid_digest(object? digest)
    {
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, MakeRelease(MakeAsset("Setup.exe", digest))));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Setup.exe", result.PackageFileName);
        Assert.Null(result.PackageSha256);
    }

    [Theory]
    [InlineData("v0.0.1", true)]
    [InlineData("v0.0", false)]
    [InlineData("v00.0.1", false)]
    [InlineData("v0.0.1-preview", false)]
    [InlineData("v0.0.65536", false)]
    public async Task Reads_stable_three_part_release_tags_as_windows_versions(string tag, bool accepted)
    {
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK,
            MakeRelease(tag, MakeAsset("Setup.exe", null, tag))));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        if (accepted)
        {
            Assert.NotNull(result);
            Assert.Equal(new Version(0, 0, 1, 0), result.Version);
            Assert.Equal(new Uri(ReleaseRoot + "tag/" + tag), result.ReleasePage);
        }
        else
        {
            Assert.Null(result);
        }
    }

    private static string MakeRelease(params object[] assets) => MakeRelease(Tag, assets);

    private static string MakeRelease(string tag, params object[] assets) => JsonSerializer.Serialize(new
    {
        tag_name = tag,
        draft = false,
        prerelease = false,
        html_url = ReleaseRoot + "tag/" + tag,
        assets
    });

    private static object MakeAsset(string name, object? digest, string tag = Tag)
    {
        return new { name, state = "uploaded", size = 1024, browser_download_url = ReleaseRoot + "download/" + tag + "/" + name, digest };
    }

    [Fact]
    public async Task A_missing_public_release_produces_no_offer()
    {
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.NotFound, "{}"));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        Assert.Null(await catalog.CheckAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Reads_typical_streaming_metadata_with_a_small_buffer()
    {
        using var response = new ResponseStream(Encoding.UTF8.GetBytes(MakeRelease(MakeAsset("Setup.exe", null))));
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, new StreamContent(response)));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        Assert.NotNull(await catalog.CheckAsync(TestContext.Current.CancellationToken));
        Assert.InRange(response.LargestReadRequest, 1, 8 * 1024);
    }

    [Theory]
    [InlineData(256 * 1024, true)]
    [InlineData(256 * 1024 + 1, false)]
    public async Task Caps_streaming_release_metadata_even_without_a_content_length(int length, bool expected)
    {
        var json = MakeRelease(MakeAsset("Setup.exe", null)).PadRight(length);
        using var response = new ResponseStream(Encoding.UTF8.GetBytes(json));
        using var http = new HttpClient(new ReleaseHandler(HttpStatusCode.OK, new StreamContent(response)));
        var catalog = new GitHubManagerReleaseCatalog(http, Architecture.X64);

        var result = await catalog.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, result is not null);
    }

    private sealed class ReleaseHandler(HttpStatusCode status, HttpContent content) : HttpMessageHandler
    {
        public ReleaseHandler(HttpStatusCode status, string json) : this(status, new StringContent(json)) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/repos/SMYQH/ChatGPTDesktopManager/releases/latest",
                request.RequestUri?.AbsoluteUri);
            Assert.Equal("2026-03-10", Assert.Single(request.Headers.GetValues("X-GitHub-Api-Version")));
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }
    }

    private sealed class ResponseStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
        public int LargestReadRequest { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            LargestReadRequest = Math.Max(LargestReadRequest, buffer.Length);
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
