using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Application.Tests;

public sealed class ChatGptUpdateCoordinatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scheduled_check_queries_the_catalog_only_for_an_installed_app(bool installed)
    {
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);
        var flow = new PackageFlow(false)
        {
            InstalledVersion = installed ? new Version(26, 12, 4, 0) : null,
            LatestRelease = release
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, flow, flow, flow, flow, "cache");

        var result = await coordinator.CheckForInstalledUpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(installed ? 1 : 0, flow.CatalogChecks);
        Assert.Equal(flow.InstalledVersion, result.Installed);
        Assert.Equal(installed ? release : null, result.Available);
        Assert.Equal(ChatGptReleaseCheckFailure.None, result.Failure);
        Assert.Equal(installed, result.CanInstall);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scheduled_deployment_skips_an_app_removed_before_or_during_download(bool removeDuringDownload)
    {
        var releases = new PackageFlow(false)
        {
            InstalledVersion = removeDuringDownload ? new Version(26, 12, 4, 0) : null,
            RemoveDuringDownload = removeDuringDownload
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        var result = await coordinator.UpdateInstalledAsync(release, releases,
            TestContext.Current.CancellationToken, releases.MayDeployAsync);

        Assert.Equal(PackageOperationStatus.NotInstalled, result.Status);
        Assert.Equal(removeDuringDownload, releases.Downloaded);
        Assert.False(releases.Deployed);
    }

    [Theory]
    [InlineData(false, PackageOperationStatus.Completed)]
    [InlineData(true, PackageOperationStatus.Busy)]
    public async Task Scheduled_deployment_rechecks_whether_ChatGPT_started_during_download(
        bool startsDuringDownload, PackageOperationStatus expected)
    {
        var releases = new PackageFlow(startsDuringDownload) { InstalledVersion = new Version(26, 12, 4, 0) };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        var result = await coordinator.UpdateInstalledAsync(release, releases,
            TestContext.Current.CancellationToken, releases.MayDeployAsync);

        Assert.Equal(expected, result.Status);
        Assert.Equal(1, releases.EligibilityChecks);
        Assert.Equal(!startsDuringDownload, releases.Deployed);
    }

    [Fact]
    public async Task Insufficient_space_stops_deployment_and_returns_the_specific_status()
    {
        var releases = new PackageFlow(false, new InsufficientPackageSpaceException());
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        var result = await coordinator.InstallAsync(release, releases, TestContext.Current.CancellationToken);

        Assert.Equal(PackageOperationStatus.InsufficientSpace, result.Status);
        Assert.False(releases.Deployed);
    }

    [Theory]
    [InlineData(PackageVerificationFailure.None)]
    [InlineData(PackageVerificationFailure.Signature)]
    public async Task The_installer_performs_one_final_verification(PackageVerificationFailure failure)
    {
        var releases = new PackageFlow(false) { FinalVerificationFailure = failure };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        var result = await coordinator.InstallAsync(release, releases, TestContext.Current.CancellationToken);

        var valid = failure == PackageVerificationFailure.None;
        Assert.Equal(1, releases.VerificationChecks);
        Assert.Equal(valid, releases.Deployed);
        Assert.Equal(valid ? PackageOperationStatus.Completed : PackageOperationStatus.InvalidPackage, result.Status);
        Assert.Equal(valid ? null : failure, result.VerificationFailure);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("cache")]
    [InlineData("response")]
    [InlineData("permissions")]
    [InlineData("timeout")]
    public async Task Scheduled_download_failures_return_a_status_for_the_update_reminder(string problem)
    {
        Exception failure = problem switch
        {
            "network" => new HttpRequestException(),
            "cache" => new IOException(),
            "response" => new InvalidDataException(),
            "permissions" => new UnauthorizedAccessException(),
            "timeout" => new OperationCanceledException(),
            _ => throw new ArgumentOutOfRangeException(nameof(problem))
        };
        var releases = new PackageFlow(false, failure) { InstalledVersion = new Version(26, 12, 4, 0) };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        var result = await coordinator.UpdateInstalledAsync(release, releases,
            TestContext.Current.CancellationToken, releases.MayDeployAsync);

        Assert.Equal(PackageOperationStatus.Failed, result.Status);
        Assert.True(releases.Downloaded);
        Assert.False(releases.Deployed);
    }

    [Fact]
    public async Task Scheduled_download_propagates_caller_cancellation()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var releases = new PackageFlow(false, new OperationCanceledException(cancellation.Token))
        {
            InstalledVersion = new Version(26, 12, 4, 0),
            OnDownload = cancellation.Cancel
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.UpdateInstalledAsync(release, releases,
            cancellation.Token, releases.MayDeployAsync));
        Assert.True(releases.Downloaded);
        Assert.False(releases.Deployed);
    }

    [Theory]
    [InlineData("26.12.5.0")]
    [InlineData("26.12.6.0")]
    public async Task Installed_release_at_least_as_new_skips_the_download(string installedVersion)
    {
        var releases = new PackageFlow(false, new InvalidOperationException("Download should not run."))
        {
            InstalledVersion = Version.Parse(installedVersion)
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, releases, releases,
            releases, releases, "cache");
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 2048, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);

        var result = await coordinator.InstallAsync(release, releases, TestContext.Current.CancellationToken);

        Assert.Equal(PackageOperationStatus.AlreadyCurrent, result.Status);
        Assert.Equal(releases.InstalledVersion, result.Installed);
        Assert.False(releases.Deployed);
    }

    private sealed class PackageFlow(bool startsDuringDownload, Exception? downloadError = null) : IReleaseCatalog, IChatGptInstallation,
        IPackageDownloadService, IChatGptPackageInstaller, IProgress<DownloadProgress>
    {
        private bool _running;
        private bool _verified;
        public bool Downloaded { get; private set; }
        public bool Deployed { get; private set; }
        public int CatalogChecks { get; private set; }
        public int EligibilityChecks { get; private set; }
        public int VerificationChecks { get; private set; }
        public Version? InstalledVersion { get; set; }
        public PackageRelease? LatestRelease { get; init; }
        public bool RemoveDuringDownload { get; init; }
        public Action? OnDownload { get; init; }
        public PackageVerificationFailure FinalVerificationFailure { get; init; } = PackageVerificationFailure.None;

        public Task DownloadAsync(PackageRelease release, string path, IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            Downloaded = true;
            _running = startsDuringDownload;
            OnDownload?.Invoke();
            if (RemoveDuringDownload)
                InstalledVersion = null;
            return downloadError is null ? Task.CompletedTask : Task.FromException(downloadError);
        }

        public Task<bool> MayDeployAsync(CancellationToken cancellationToken)
        {
            Assert.True(_verified);
            EligibilityChecks++;
            return Task.FromResult(!_running);
        }

        public async Task<PackageOperationStatus> InstallAsync(string path, PackageRelease release,
            CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment)
        {
            VerificationChecks++;
            if (FinalVerificationFailure != PackageVerificationFailure.None)
                throw new PackageVerificationException(FinalVerificationFailure);
            _verified = true;

            if (checkDeployment is not null && await checkDeployment(cancellationToken) is { } blocked)
                return blocked;

            Deployed = true;
            return PackageOperationStatus.Completed;
        }

        public Task<PackageRelease?> GetLatestAsync(PackageArchitecture architecture, CancellationToken cancellationToken)
        {
            CatalogChecks++;
            return Task.FromResult(LatestRelease);
        }

        public Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(InstalledVersion);

        public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Report(DownloadProgress value) { }
    }
}
