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
    [InlineData("size")]
    [InlineData("host")]
    [InlineData("schema")]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("no-confirmation")]
    public async Task CommitsOnlyConfirmedReviewedPackages(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        var origin = new Uri("https://themes.example/releases/");
        var catalogUrl = scenario == "host" ? new Uri("https://other.example/releases/") : origin;
        var file = new byte[24];
        var digest = scenario == "hash" ? new string('A', 64) : Convert.ToHexString(SHA256.HashData(file));
        var entry = new CommunityThemeEntry("theme", "ver_1", "Theme", "test",
            new Uri(catalogUrl, "ver_1.zip"), digest, scenario == "size" ? file.Length - 1 : file.Length,
            true, scenario == "schema" ? 2 : 1);
        var expiration = DateTimeOffset.UtcNow.AddHours(scenario == "stale" ? -1 : 1);
        var transport = new Fixture(new CommunityCatalog(expiration, scenario == "duplicate" ? [entry, entry] : [entry]), file);
        var service = new CommunityThemeDownloadService("test", origin, transport, transport, transport, transport, TimeProvider.System);

        if (scenario == "valid")
        {
            Assert.Equal("theme", (await service.DownloadAndValidateAsync("ver_1", true, token)).Manifest.Id);
            Assert.Equal(1, transport.Writes);
            return;
        }

        if (scenario == "no-confirmation")
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAndValidateAsync("ver_1", false, token));
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAndValidateAsync("ver_1", true, token));
        Assert.Equal(0, transport.Writes);
    }

    private sealed class Fixture(CommunityCatalog catalog, byte[] file) :
        ICommunityThemeCatalog, ICommunityThemeTransport, IThemeArchiveImporter, IThemeStore
    {
        public int Writes { get; private set; }
        public Task<CommunityCatalog> GetAsync(CancellationToken token) => Task.FromResult(catalog);
        public Task<Stream> OpenAsync(Uri uri, CancellationToken token) => Task.FromResult<Stream>(new MemoryStream(file));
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
