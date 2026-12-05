using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class UpdateSeparationTests
{
    [Theory]
    [InlineData(null, ManagerUpdateStatus.Unavailable)]
    [InlineData("0.1.0.0", ManagerUpdateStatus.Current)]
    [InlineData("0.2.0.0", ManagerUpdateStatus.Available)]
    public async Task ManagerUpdatesUseOnlyTheManagerCatalog(string? latest, ManagerUpdateStatus expected)
    {
        var catalog = new ManagerCatalog(latest);
        var manager = new ManagerUpdateCoordinator(catalog, new Version(0, 1, 0, 0));
        var chatGpt = new UserUpdatePreferences(new DownloadPreferences("cache"));

        Assert.Equal(new Version(0, 1, 0, 0), manager.InstalledVersion);
        Assert.Equal(0, catalog.Checks);

        var result = await manager.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Status);
        Assert.Equal(1, catalog.Checks);
        Assert.Equal(ChatGptUpdateMode.Manual, chatGpt.ChatGptMode);
    }

    private sealed class ManagerCatalog(string? latest) : IManagerReleaseCatalog
    {
        public int Checks { get; private set; }
        public Task<ManagerRelease?> CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            return Task.FromResult(latest is null ? null :
                new ManagerRelease(Version.Parse(latest), new Uri("https://example.test/releases"),
                    $"ChatGPTDesktopManager.App_{latest}_x64.msix"));
        }
    }
}
