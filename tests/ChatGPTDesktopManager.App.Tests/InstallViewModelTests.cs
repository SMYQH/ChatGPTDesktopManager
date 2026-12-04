using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class InstallViewModelTests
{
    [Theory]
    [InlineData(true, "InstallPaused")]
    [InlineData(false, "PackageCancelled")]
    public async Task Stop_pauses_only_when_the_transfer_can_resume(bool canResume, string expectedStatus)
    {
        var token = TestContext.Current.CancellationToken;
        var packages = new PackageWorkflow(canResume);
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);
        var progressReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(InstallViewModel.Percent) && model.Percent > 0)
                progressReported.TrySetResult();
        };

        var install = model.InstallCommand.ExecuteAsync(null);
        try
        {
            await progressReported.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(canResume, model.CanPauseDownload);
            Assert.True(model.StopCommand.CanExecute(null));
        }
        finally
        {
            model.StopCommand.Execute(null);
            await install;
        }

        Assert.Equal(expectedStatus, model.StatusKey);
        Assert.Equal(canResume, model.IsDownloadPaused);
        Assert.False(model.StopCommand.CanExecute(null));
        Assert.False(packages.Deployed);

        if (!canResume)
            return;

        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.IsDownloadPaused);
        await model.InstallCommand.ExecuteAsync(null);
        Assert.True(packages.Deployed);
        Assert.False(model.IsDownloadPaused);
        Assert.Equal("PackageCompleted", model.StatusKey);
    }

    private sealed class PackageWorkflow(bool canResume) : IReleaseCatalog, IChatGptInstallation,
        IPackageDownloadService, IPackageVerifier, IChatGptPackageInstaller
    {
        private int _attempts;
        public bool Deployed { get; private set; }

        public async Task DownloadAsync(PackageRelease release, string path, IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (++_attempts == 1)
            {
                progress.Report(new DownloadProgress(1024, release.Size, canResume));
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            progress.Report(new DownloadProgress(release.Size, release.Size, false));
        }

        public Task<PackageRelease?> GetLatestAsync(PackageArchitecture architecture, CancellationToken cancellationToken) =>
            Task.FromResult<PackageRelease?>(new PackageRelease(new Version(26, 12, 5, 0), architecture,
                PackageRelease.GetOfficialUri(architecture), 2048, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\""));

        public Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Version?>(null);

        public Task<PackageVerificationResult> VerifyAsync(string path, PackageRelease release,
            CancellationToken cancellationToken) => Task.FromResult(new PackageVerificationResult(PackageVerificationFailure.None));

        public Task<PackageOperationStatus> InstallAsync(string path, PackageRelease release,
            CancellationToken cancellationToken, Func<CancellationToken, Task<bool>>? mayInstall)
        {
            Deployed = true;
            return Task.FromResult(PackageOperationStatus.Completed);
        }

        public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
