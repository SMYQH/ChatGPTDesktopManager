using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class LocalDownloadCacheManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "desktop-manager-cache-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DefaultModeIsManualAndCacheStaysInManagerData()
    {
        var settings = new LocalDownloadSettings(_root);
        var initial = await settings.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new UserUpdatePreferences(new DownloadPreferences(Path.Combine(_root, "Downloads"))), initial);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovesOnlyOwnedPartialAndPreservesSettingsOnConflict(bool conflict)
    {
        var settings = new LocalDownloadSettings(_root);
        var original = await settings.ReadAsync(TestContext.Current.CancellationToken);
        var source = original.Downloads.CacheDirectory;
        var target = Path.Combine(_root, "new");
        const string name = "ChatGPT-x64-26.1.2.3.msix.partial.msix";
        Directory.CreateDirectory(source);
        await File.WriteAllBytesAsync(Path.Combine(source, name), [1, 2, 3], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(source, name + ".etag"), "X64|26.1.2.3|100|\"strong\"", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(source, "unrelated.txt"), "Unrelated", TestContext.Current.CancellationToken);

        var manager = new LocalDownloadCacheManager(settings);
        if (conflict)
        {
            Directory.CreateDirectory(target);
            await File.WriteAllTextAsync(Path.Combine(target, name + ".etag"), "Conflicting data", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() =>
                manager.SavePreferencesAsync(new DownloadPreferences(target), TestContext.Current.CancellationToken));
            Assert.Equal(original, await settings.ReadAsync(TestContext.Current.CancellationToken));
            Assert.False(File.Exists(Path.Combine(target, name)));
            Assert.True(File.Exists(Path.Combine(source, name)));
        }
        else
        {
            await manager.SavePreferencesAsync(new DownloadPreferences(target), TestContext.Current.CancellationToken);
            Assert.Equal(target, (await settings.ReadAsync(TestContext.Current.CancellationToken)).Downloads.CacheDirectory);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(target, name), TestContext.Current.CancellationToken));
            Assert.False(File.Exists(Path.Combine(target, "unrelated.txt")));
            Assert.False(File.Exists(Path.Combine(source, name)));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
