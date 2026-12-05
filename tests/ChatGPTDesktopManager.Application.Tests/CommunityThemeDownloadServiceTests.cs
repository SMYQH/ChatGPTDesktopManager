using System.Security.Cryptography;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Community;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Core.Community;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class CommunityThemeDownloadServiceTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("hash")]
    [InlineData("missing-hash")]
    [InlineData("size")]
    [InlineData("oversize")]
    [InlineData("host")]
    [InlineData("insecure-uri")]
    [InlineData("schema")]
    [InlineData("duplicate-id")]
    [InlineData("duplicate-version")]
    [InlineData("invalid-version")]
    [InlineData("stale")]
    [InlineData("null-entries")]
    [InlineData("null-entry")]
    [InlineData("null-uri")]
    [InlineData("changed-version")]
    [InlineData("missing-version")]
    [InlineData("cancel-download")]
    [InlineData("no-confirmation")]
    public async Task CommitsOnlyConfirmedReviewedPackages(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        var origin = new Uri("https://themes.example/releases/");
        var catalogUrl = scenario switch
        {
            "host" => new Uri("https://other.example/releases/"),
            "insecure-uri" => new Uri("http://themes.example/releases/"),
            _ => origin
        };
        var file = new byte[24];
        var digest = scenario == "hash" ? new string('A', 64) : Convert.ToHexString(SHA256.HashData(file));
        var entry = new CommunityThemeEntry("theme", "ver_1", "Theme", "test",
            new Uri(catalogUrl, "ver_1.zip"), digest, file.Length,
            true, scenario == "schema" ? 2 : 1);
        entry = scenario switch
        {
            "size" => entry with { Size = file.Length - 1 },
            "oversize" => entry with { Size = 32 * 1024 * 1024 + 1 },
            "missing-hash" => entry with { Sha256 = null! },
            _ => entry
        };
        var expiration = DateTimeOffset.UtcNow.AddHours(scenario == "stale" ? -1 : 1);
        IReadOnlyList<CommunityThemeEntry> entries = scenario switch
        {
            "duplicate-id" => [entry, entry with { VersionId = "ver_2", DownloadUri = new Uri(origin, "ver_2.zip") }],
            "duplicate-version" => [entry, entry with { Id = "other-theme" }],
            "invalid-version" => [entry with { VersionId = "ver_1/extra" }],
            "null-entries" => null!,
            "null-entry" => [null!],
            "null-uri" => [entry with { DownloadUri = null! }],
            "changed-version" => [entry with { Name = "Changed Theme" }],
            "missing-version" => [],
            _ => [entry]
        };
        var transport = new Fixture(new CommunityCatalog(expiration, entries), file, scenario == "cancel-download");
        var service = new CommunityThemeDownloadService("test", origin, transport, transport, transport, transport, TimeProvider.System);

        if (scenario == "valid")
        {
            Assert.Equal("theme", (await service.DownloadAndValidateAsync(entry, true, token)).Manifest.Id);
            Assert.Equal(1, transport.Writes);
            return;
        }

        if (scenario == "no-confirmation")
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAndValidateAsync(entry, false, token));
        else if (scenario == "cancel-download")
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var download = service.DownloadAndValidateAsync(entry, true, cancellation.Token);
            await transport.Opened.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAndValidateAsync(entry, true, token));
        Assert.Equal(0, transport.Writes);
        Assert.Equal(scenario is "hash" or "size" or "cancel-download", transport.Opened.Task.IsCompleted);
    }

    private sealed class Fixture(CommunityCatalog catalog, byte[] file, bool blockDownload) :
        ICommunityThemeCatalog, ICommunityThemeTransport, IThemeArchiveImporter, IThemeStore
    {
        public int Writes { get; private set; }
        public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<CommunityCatalog> GetAsync(CancellationToken token) => Task.FromResult(catalog);
        public async Task<int> ReadPackageAsync(Uri uri, Memory<byte> buffer, CancellationToken token)
        {
            Opened.SetResult();
            if (blockDownload)
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            var read = Math.Min(file.Length, buffer.Length);
            file.AsMemory(0, read).CopyTo(buffer);
            return read;
        }
        public Task<ValidatedTheme> ImportAsync(Stream archive, CancellationToken token) =>
            Task.FromResult(new ValidatedTheme(new(1, "theme", "Theme", "", null), ReadOnlyMemory<byte>.Empty));
        public Task<ValidatedTheme> ImportWallpaperAsync(Stream image, string name, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<ThemeManifest>> ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<ValidatedTheme> LoadAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task SaveAsync(ValidatedTheme theme, CancellationToken token)
        {
            Writes++;
            return Task.CompletedTask;
        }
    }
}
