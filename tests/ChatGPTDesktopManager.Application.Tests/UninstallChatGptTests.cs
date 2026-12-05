using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class UninstallChatGptTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, null)]
    [InlineData(true, true, true)]
    public async Task Cleanup_requires_a_separate_confirmation(bool cleanup, bool confirmed, bool? actualCleanup)
    {
        var installer = new RecordingInstaller();
        var workflow = new UninstallChatGpt(installer);
        var result = await workflow.ExecuteAsync(cleanup, confirmed, TestContext.Current.CancellationToken);
        Assert.Equal(actualCleanup, installer.RemoveData);
        Assert.Equal(actualCleanup is null ? PackageOperationStatus.Cancelled : PackageOperationStatus.Completed, result);
    }

    private sealed class RecordingInstaller : IChatGptPackageInstaller
    {
        public bool? RemoveData { get; private set; }

        public Task<PackageOperationStatus> InstallAsync(string path, PackageRelease release,
            CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment) =>
            throw new InvalidOperationException();

        public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken)
        {
            RemoveData = removeAppData;
            return Task.FromResult(PackageOperationStatus.Completed);
        }
    }
}
