using System.Net;
using System.Security.Cryptography;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class ManagerInstallerTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory();
    private static readonly byte[] Payload = "installer fixture"u8.ToArray();
    private static readonly ManagerRelease Release = new(new Version(0, 2, 1, 0),
        new Uri("https://github.com/SMYQH/ChatGPTDesktopManager/releases/tag/v0.2.1"), "Setup.exe",
        Convert.ToHexString(SHA256.HashData(Payload)), Payload.Length);
    private static readonly Version Installed = new(0, 2, 0, 0);

    [Fact]
    public void Allows_Inno_product_padding_only_for_the_expected_name_and_version()
    {
        var name = "ChatGPT Desktop Manager".PadRight(60);
        Assert.True(ManagerInstaller.MatchesProduct(name, Release.Version, Release.Version));
        Assert.False(ManagerInstaller.MatchesProduct(name, Installed, Release.Version));
        Assert.False(ManagerInstaller.MatchesProduct("ChatGPT Desktop Manager Other", Release.Version, Release.Version));
    }

    [Fact]
    public void Only_installed_updates_use_the_restart_handshake()
    {
        var token = Guid.NewGuid().ToString("N");
        var installed = VerifiedManagerInstaller.StartInfo(@"C:\manager updates\Setup.exe", token);
        Assert.True(installed.UseShellExecute);
        Assert.Equal(Environment.SystemDirectory, installed.WorkingDirectory);
        Assert.Empty(installed.Verb);
        Assert.Equal(["/SILENT", "/NORESTART", "/NOCLOSEAPPLICATIONS", "/ManagerUpdate=" + token], installed.ArgumentList);
        Assert.Empty(VerifiedManagerInstaller.StartInfo(installed.FileName, null).ArgumentList);
    }

    [Fact]
    public void Cleanup_preserves_other_files_folders_and_active_downloads()
    {
        var root = _data.CreateSubdirectory("ManagerUpdates");
        var completed = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        var active = root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        var other = root.CreateSubdirectory("backup");
        foreach (var folder in new[] { completed, active, other })
            File.WriteAllBytes(Path.Combine(folder.FullName, "Setup.exe"), Payload);
        File.WriteAllBytes(Path.Combine(completed.FullName, "other"), Payload);
        using var locked = File.OpenRead(Path.Combine(active.FullName, "Setup.exe"));
        new ManagerInstaller(_data.FullName).CleanupPreviousDownloads();
        Assert.False(File.Exists(Path.Combine(completed.FullName, "Setup.exe")));
        Assert.True(File.Exists(Path.Combine(completed.FullName, "other")));
        Assert.True(File.Exists(locked.Name));
        Assert.True(File.Exists(Path.Combine(other.FullName, "Setup.exe")));
    }

    [Fact]
    public async Task Checks_each_redirect_then_locks_verified_bytes_until_handoff()
    {
        var progress = new ProgressRecorder();
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                Assert.Equal("https://github.com/SMYQH/ChatGPTDesktopManager/releases/download/v0.2.1/Setup.exe",
                    request.RequestUri.AbsoluteUri);
                return Redirect("https://release-assets.githubusercontent.com/asset?key=token");
            }
            Assert.Equal("release-assets.githubusercontent.com", request.RequestUri.Host);
            return Ok();
        }));
        var service = new ManagerInstaller(_data.FullName, http, (_, version) => version == Release.Version);
        string path;
        using (var prepared = await service.DownloadAsync(Release, Installed, progress, TestContext.Current.CancellationToken))
        {
            path = prepared.Path;
            Assert.Equal(Payload, File.ReadAllBytes(path));
            Assert.Throws<IOException>(() => File.WriteAllText(path, "changed"));
            Assert.Equal(100, progress.Last);
        }
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/file")]
    [InlineData("https://release-assets.githubusercontent.com.bad.example/file")]
    [InlineData("https://user@release-assets.githubusercontent.com/file")]
    [InlineData("https://release-assets.githubusercontent.com:444/file")]
    [InlineData("https://github.com/other/other/releases/download/v0.2.1/Setup.exe")]
    public async Task Rejects_redirects_outside_the_asset_host(string location)
    {
        using var http = new HttpClient(new Handler(_ => Redirect(location)));
        var service = new ManagerInstaller(_data.FullName, http, (_, _) => true);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Release, Installed,
            new ProgressRecorder(), TestContext.Current.CancellationToken));
        Assert.Empty(_data.GetFiles("*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("version")]
    [InlineData("cancel")]
    public async Task Verification_failure_or_cancellation_discards_the_download(string reason)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var http = new HttpClient(new Handler(_ => Ok()));
        var service = new ManagerInstaller(_data.FullName, http, (_, _) => reason != "version");
        var release = reason switch
        {
            "hash" => Release with { PackageSha256 = new string('a', 64) },
            "short" => Release with { PackageSize = Payload.Length + 1 },
            "long" => Release with { PackageSize = Payload.Length - 1 },
            _ => Release
        };
        var progress = new ProgressRecorder(reason == "cancel" ? cancel : null);
        var task = service.DownloadAsync(release, Installed, progress, cancel.Token);
        if (reason == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => task);
        Assert.Empty(_data.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Blocks_unverified_releases_and_downgrades_before_network_access()
    {
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException()));
        var service = new ManagerInstaller(_data.FullName, http, (_, _) => true);
        foreach (var release in new[]
        {
            Release with { PackageSha256 = null }, Release with { PackageSize = 1024L * 1024 * 1024 },
            Release with { PackageFileName = "other.exe" }, Release with { ReleasePage = new Uri("https://example.org") },
            Release with { Version = Installed }
        })
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release, Installed,
                new ProgressRecorder(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(Release, Release.Version,
            new ProgressRecorder(), TestContext.Current.CancellationToken));
    }

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) };
    private static HttpResponseMessage Redirect(string target) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(target) }
    };

    private sealed class ProgressRecorder(CancellationTokenSource? cancel = null) : IProgress<int>
    {
        public int Last { get; private set; }
        public void Report(int value)
        {
            Last = value;
            cancel?.Cancel();
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }

    public void Dispose() => _data.Delete(true);
}
