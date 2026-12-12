using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class LocalDownloadCacheManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "desktop-manager-cache-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Old_preferences_keep_packages_and_changed_preferences_survive_reload()
    {
        var token = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_root);
        var settings = new LocalDownloadSettings(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "updates.json"),
            System.Text.Json.JsonSerializer.Serialize(new { Downloads = new { CacheDirectory = _root } }), token);
        var old = await settings.ReadAsync(token);
        Assert.True(old.Downloads.KeepPackage);
        await new LocalDownloadCacheManager(settings).SavePreferencesAsync(old.Downloads with { KeepPackage = false }, token);
        Assert.False((await settings.ReadAsync(token)).Downloads.KeepPackage);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Cleanup_requires_an_unchanged_manager_owned_file(bool owned, bool replaced)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "ChatGPT-x64-1.2.3.4.msix");
        File.WriteAllText(path, "manager");
        if (owned)
            PackageCacheRetention.RememberVerifiedPackage(_root, path, "ChatGPT-x64-", new Version(1, 2, 3, 4));
        if (replaced)
            File.WriteAllText(path, "unrelated file");
        PackageCacheRetention.RemoveInstalled(path);
        Assert.Equal(!owned || replaced, File.Exists(path));
    }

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
    public async Task Rejects_a_file_in_the_directory_path_and_preserves_preferences(bool belowFile)
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new LocalDownloadSettings(_root);
        var manager = new LocalDownloadCacheManager(settings);
        var initial = await settings.ReadAsync(token);
        await manager.SavePreferencesAsync(initial.Downloads with { ResumeAfterRestart = false }, token);
        var settingsPath = Path.Combine(_root, "updates.json");
        var before = await File.ReadAllBytesAsync(settingsPath, token);
        var blocker = Path.Combine(_root, "occupied.txt");
        await File.WriteAllTextAsync(blocker, "Keep this file", token);
        var path = belowFile ? Path.Combine(blocker, "cache") : blocker;

        await Assert.ThrowsAsync<ArgumentException>(() => manager.SavePreferencesAsync(new DownloadPreferences(path), token));

        Assert.Equal(before, await File.ReadAllBytesAsync(settingsPath, token));
        Assert.Equal("Keep this file", await File.ReadAllTextAsync(blocker, token));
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

    [Fact]
    public async Task Moves_current_checkpoint_with_restart_recovery_disabled()
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new LocalDownloadSettings(_root);
        var source = (await settings.ReadAsync(token)).Downloads.CacheDirectory;
        var target = Path.Combine(_root, "new");
        const string activeName = "ChatGPT-x64-26.1.2.3.msix.partial.msix";
        const string pastName = "ChatGPT-x64-26.1.2.2.msix.partial.msix";
        Directory.CreateDirectory(source);
        var activeRecord = PackageResumeRecord.ForCurrentSession("X64|26.1.2.3|100|\"strong\"");
        var pastRecord = "session:00000000000000000000000000000000|X64|26.1.2.2|100|\"strong\"";
        await File.WriteAllBytesAsync(Path.Combine(source, activeName), [1, 2, 3], token);
        await File.WriteAllTextAsync(Path.Combine(source, activeName + ".etag"), activeRecord, token);
        await File.WriteAllBytesAsync(Path.Combine(source, pastName), [4, 5, 6], token);
        await File.WriteAllTextAsync(Path.Combine(source, pastName + ".etag"), pastRecord, token);

        var preferences = new DownloadPreferences(target, ResumeAfterRestart: false);
        await new LocalDownloadCacheManager(settings).SavePreferencesAsync(preferences, token);

        Assert.Equal(preferences, (await settings.ReadAsync(token)).Downloads);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(target, activeName), token));
        Assert.Equal(activeRecord, await File.ReadAllTextAsync(Path.Combine(target, activeName + ".etag"), token));
        Assert.False(File.Exists(Path.Combine(source, activeName)));
        Assert.False(File.Exists(Path.Combine(source, activeName + ".etag")));
        Assert.True(File.Exists(Path.Combine(source, pastName)));
        Assert.False(File.Exists(Path.Combine(target, pastName)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
