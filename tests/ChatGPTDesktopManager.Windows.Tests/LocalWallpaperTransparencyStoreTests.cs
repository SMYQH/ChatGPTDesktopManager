using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class LocalWallpaperTransparencyStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyKnownPalettesSurviveReopenAndConcurrentSliderCommits()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalWallpaperTransparencyStore(directory.FullName);
            Assert.Null(await store.ReadPaletteAsync(Token));
            await Task.WhenAll(store.WritePaletteAsync(ThemePalette.Iris, Token), store.WriteAsync("iris", 12, Token));
            var reopened = new LocalWallpaperTransparencyStore(directory.FullName);
            Assert.Same(ThemePalette.Iris, await reopened.ReadPaletteAsync(Token));
            Assert.Equal(12, await reopened.ReadAsync("iris", Token));
            await reopened.WritePaletteAsync(null, Token);
            Assert.Null(await store.ReadPaletteAsync(Token));
            Assert.Equal(12, await store.ReadAsync("iris", Token));

            var path = Path.Combine(directory.FullName, "wallpaper-transparency.json");
            await File.WriteAllTextAsync(path,
                """{"schemaVersion":1,"palette":"body{color:red}","themes":{"iris":{"transparency":25}}}""", Token);
            Assert.Null(await store.ReadPaletteAsync(Token));
            Assert.Equal(25, await store.ReadAsync("iris", Token));
            await File.WriteAllTextAsync(path, new string('x', 65537), Token);
            Assert.Null(await store.ReadPaletteAsync(Token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BusyPreferenceFileReportsPaletteLoadFailureAndPreservesThePreviousSelection()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalWallpaperTransparencyStore(directory.FullName);
            await store.WritePaletteAsync(ThemePalette.Ember, Token);
            var path = Path.Combine(directory.FullName, "wallpaper-transparency.json");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Assert.ThrowsAsync<IOException>(() => store.ReadPaletteAsync(Token));
                await Assert.ThrowsAsync<IOException>(() => store.WriteAsync("iris", 41, Token));
            }
            Assert.Same(ThemePalette.Ember, await store.ReadPaletteAsync(Token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task KeepsOneValuePerThemeAcrossInstances()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalWallpaperTransparencyStore(directory.FullName);
            Assert.Null(await store.ReadAsync("one", Token));

            await store.WriteAsync("one", 60, Token);
            await store.WriteAsync("two", 0, Token);
            Assert.Equal(60, await store.ReadAsync("one", Token));
            Assert.Equal(0, await store.ReadAsync("two", Token));

            await store.WriteAsync("one", null, Token);
            Assert.Null(await store.ReadAsync("one", Token));

            var reopened = new LocalWallpaperTransparencyStore(directory.FullName);
            Assert.Null(await reopened.ReadAsync("one", Token));
            Assert.Equal(0, await reopened.ReadAsync("two", Token));
            Assert.DoesNotContain(directory.EnumerateFiles(), file => file.Extension == ".part");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"schemaVersion\":2,\"themes\":{}}")]
    [InlineData("{\"schemaVersion\":1,\"themes\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"themes\":{\"one\":{\"transparency\":101}}}")]
    [InlineData("{\"schemaVersion\":1,\"themes\":{\"one\":{\"transparency\":\"30\"}}}")]
    [InlineData("{\"schemaVersion\":1,\"themes\":{\"One\":{\"transparency\":30}}}")]
    public async Task AFileThatDoesNotMatchTheSchemaFallsBackToTheDefault(string content)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "wallpaper-transparency.json"), content, Token);
            var store = new LocalWallpaperTransparencyStore(directory.FullName);

            Assert.Null(await store.ReadAsync("one", Token));

            // The next write replaces the unreadable file.
            await store.WriteAsync("one", 45, Token);
            Assert.Equal(45, await store.ReadAsync("one", Token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RejectsValuesAndIdentifiersOutsideTheContract()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalWallpaperTransparencyStore(directory.FullName);

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.WriteAsync("one", 101, Token));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.WriteAsync("one", -1, Token));
            await Assert.ThrowsAsync<ArgumentException>(() => store.WriteAsync("One", 30, Token));
            await Assert.ThrowsAsync<ArgumentException>(() => store.ReadAsync("One", Token));
            Assert.False(File.Exists(Path.Combine(directory.FullName, "wallpaper-transparency.json")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
