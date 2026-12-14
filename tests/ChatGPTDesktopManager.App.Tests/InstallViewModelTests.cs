using System.Collections.Concurrent;
using System.Net.Http;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class InstallViewModelTests
{
    [Fact]
    public async Task Stop_cancels_reinstall_and_keeps_the_registered_version()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new RecordingLog();
        var model = new InstallViewModel(_ => throw new InvalidOperationException(), () => new MemoryStream(),
            new UninstallChatGpt(new PackageWorkflow(false)), diagnostics: log,
            readInstalledVersion: _ => Task.FromResult<Version?>(new Version(26, 12, 4, 0)),
            reinstall: async token =>
            {
                started.SetResult();
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                return PackageOperationStatus.Completed;
            });
        await model.LoadInitialInstallationAsync();
        var reinstall = model.ReinstallCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(model.StopCommand.CanExecute(null));
        model.StopCommand.Execute(null);
        await reinstall;

        Assert.Equal("PackageCancelled", model.StatusKey);
        Assert.Equal("26.12.4.0", model.Installed);
        Assert.False(model.IsBusy);
        Assert.False(model.IsDownloadPaused);
        Assert.Equal("reinstall-cancelled", log.Entries.Last().EventName);
    }

    [Fact]
    public async Task Failed_local_read_shows_a_retry_without_overwriting_a_newer_check()
    {
        var read = new TaskCompletionSource<Version?>(TaskCreationOptions.RunContinuationsAsynchronously);
        InstallViewModel Create() => new(_ => throw new InvalidOperationException(), () => new MemoryStream(),
            new UninstallChatGpt(new PackageWorkflow(false)), readInstalledVersion: _ => read.Task,
            checkRelease: _ => Task.FromResult(new ChatGptReleaseStatus(null, null)));
        var first = Create();
        var second = Create();
        var startup = second.LoadInitialInstallationAsync();
        await second.CheckCommand.ExecuteAsync(null);
        read.SetException(new IOException("private"));
        await startup;
        await first.LoadInitialInstallationAsync();

        Assert.Equal("InstallLocalQueryFailed", first.StatusKey);
        Assert.True(first.CheckCommand.CanExecute(null));
        Assert.False(first.IsInstallationKnown);
        Assert.Equal("InstallNoRelease", second.StatusKey);
    }

    [Theory]
    [InlineData(true, "InstallSourceUnreachable", "check-source-unavailable")]
    [InlineData(false, "InstallDownloadFailed", "deploy-source-unavailable")]
    public async Task Network_errors_show_the_stage_and_keep_only_the_HTTP_status(bool check, string key, string activity)
    {
        var error = new HttpRequestException("https://invalid.test/?token=private", null, System.Net.HttpStatusCode.TooManyRequests);
        var packages = new PackageWorkflow(false) { CatalogError = check ? error : null, DownloadError = check ? null : error };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages, packages, "cache");
        var log = new RecordingLog();
        var model = new InstallViewModel(_ => Task.FromResult(coordinator), () => new MemoryStream(),
            new UninstallChatGpt(packages), diagnostics: log);

        await model.CheckCommand.ExecuteAsync(null);
        if (!check)
            await model.InstallCommand.ExecuteAsync(null);

        Assert.Equal(key, model.StatusKey);
        Assert.Equal(429, model.NetworkError?.HttpStatus);
        var failure = log.Entries.Last();
        Assert.Equal(activity, failure.EventName);
        Assert.Equal(model.NetworkError, failure.NetworkError);
        Assert.Equal(DiagnosticUnit.Milliseconds, failure.Measurement?.Unit);
        Assert.DoesNotContain("private", string.Join(" ", log.Entries));
        packages.CatalogError = null;
        await model.CheckCommand.ExecuteAsync(null);
        Assert.Null(model.NetworkError);
    }

    [Fact]
    public async Task Local_package_install_needs_no_catalog_or_download_and_never_logs_the_path()
    {
        var log = new RecordingLog();
        var packages = new PackageWorkflow(false);
        var model = new InstallViewModel(_ => throw new InvalidOperationException("Offline"),
            () => new MemoryStream(), new UninstallChatGpt(packages), diagnostics: log,
            installLocal: (path, _) => Task.FromResult(new ChatGptInstallResult(PackageOperationStatus.Completed,
                new Version(26, 12, 10, 0))));
        await model.InstallLocalAsync(@"C:\private\package.msix");
        Assert.Equal("26.12.10.0", model.Installed);
        Assert.Equal("PackageCompleted", model.StatusKey);
        Assert.False(model.InstallCommand.CanExecute(null));
        Assert.DoesNotContain("private", string.Join(" ", log.Entries));
        Assert.Contains(log.Entries, entry => entry.EventName == "deploy-local");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Initial_installation_uses_only_the_local_version_and_reads_it_once(bool installed)
    {
        var localVersion = installed ? new Version(26, 12, 4, 0) : null;
        var packages = new PackageWorkflow(false);
        var localReads = 0;
        var model = new InstallViewModel(_ => throw new InvalidOperationException("No download is needed."),
            () => new MemoryStream(), new UninstallChatGpt(packages),
            checkRelease: _ => throw new InvalidOperationException("No catalog check is needed."),
            readInstalledVersion: _ =>
            {
                localReads++;
                return Task.FromResult(localVersion);
            });

        await model.LoadInitialInstallationAsync();
        await model.LoadInitialInstallationAsync();

        Assert.Equal(1, localReads);
        Assert.True(model.IsInstallationKnown);
        Assert.Equal(localVersion?.ToString(), model.Installed);
        Assert.Null(model.Available);
        Assert.False(model.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Initial_installation_read_cannot_override_a_finished_release_check()
    {
        var installed = new Version(26, 12, 4, 0);
        var packages = new PackageWorkflow(false) { InstalledVersion = installed };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var initial = new TaskCompletionSource<Version?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages), readInstalledVersion: _ => initial.Task);

        var startup = model.LoadInitialInstallationAsync();
        await model.CheckCommand.ExecuteAsync(null);
        initial.SetResult(new Version(26, 12, 3, 0));
        await startup;

        Assert.Equal(installed.ToString(), model.Installed);
        Assert.Equal("26.12.5.0", model.Available);
        Assert.True(model.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Records_package_workflow_outcomes_without_catalog_details()
    {
        var packages = new PackageWorkflow(false)
        {
            CatalogError = new HttpRequestException("https://example.invalid/?token=private"),
            InstalledVersion = new Version(26, 11, 1, 0)
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var log = new RecordingLog();
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages), diagnostics: log);

        await model.CheckCommand.ExecuteAsync(null);
        packages.CatalogError = null;
        await model.CheckCommand.ExecuteAsync(null);
        await model.UninstallAsync(removeData: true, confirmed: false);

        Assert.Equal(["check-started", "check-source-unavailable", "check-started", "check-completed",
            "remove-started", "remove-cancelled"], log.Entries.Select(entry => entry.EventName));
        Assert.All(log.Entries, entry =>
        {
            Assert.Equal("install", entry.Feature);
            Assert.Null(entry.SafeSummary);
        });
    }

    [Theory]
    [InlineData(PackageOperationStatus.Completed, "PackageReinstalled", "reinstall-completed", true)]
    [InlineData(PackageOperationStatus.Busy, "PackageBusy", "reinstall-busy", true)]
    [InlineData(PackageOperationStatus.NotInstalled, "PackageNotInstalled", "reinstall-not-installed", false)]
    public async Task Reinstall_uses_local_registration_without_download_or_removal(PackageOperationStatus status,
        string statusKey, string outcome, bool installed)
    {
        var packages = new PackageWorkflow(false);
        var log = new RecordingLog();
        var acquired = 0;
        var model = new InstallViewModel(_ => throw new InvalidOperationException("Reinstall must not access downloads."),
            () =>
            {
                acquired++;
                return new MemoryStream();
            }, new UninstallChatGpt(packages), diagnostics: log,
            readInstalledVersion: _ => Task.FromResult<Version?>(new Version(26, 12, 4, 0)),
            reinstall: _ => Task.FromResult(status));

        Assert.False(model.ReinstallCommand.CanExecute(null));
        await model.LoadInitialInstallationAsync();
        Assert.True(model.ReinstallCommand.CanExecute(null));
        await model.ReinstallCommand.ExecuteAsync(null);

        Assert.Equal(1, acquired);
        Assert.Equal(statusKey, model.StatusKey);
        Assert.Equal(installed, model.IsInstalled);
        Assert.Equal(["reinstall-started", outcome], log.Entries.Select(entry => entry.EventName));
    }

    [Theory]
    [InlineData(true, true, "InstallSourceUnreachable")]
    [InlineData(false, true, "InstallWindowsVersionUnsupported")]
    [InlineData(true, false, "InstallArchitectureUnsupported")]
    public async Task Check_reports_environment_even_if_the_catalog_cannot_be_queried(
        bool windowsSupported, bool architectureSupported, string expectedStatus)
    {
        var packages = new PackageWorkflow(false) { CatalogError = new HttpRequestException() };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var environment = new PackageEnvironment(new Version(10, 0, windowsSupported ? 19044 : 19043),
            windowsSupported, architectureSupported ? PackageArchitecture.X64 : null, new PackageDiskSpace(6, 26, false));
        var coordinatorCreated = false;
        var model = new InstallViewModel(_ =>
        {
            coordinatorCreated = true;
            return Task.FromResult(coordinator);
        }, () => new MemoryStream(), new UninstallChatGpt(packages), _ => Task.FromResult(environment));

        Assert.Null(model.Environment);
        await model.CheckCommand.ExecuteAsync(null);

        Assert.Equal(environment, model.Environment);
        Assert.Equal(expectedStatus, model.StatusKey);
        Assert.Equal(windowsSupported && architectureSupported, coordinatorCreated);
        Assert.False(model.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Release_check_succeeds_when_the_download_cache_cannot_be_opened()
    {
        var packages = new PackageWorkflow(false) { InstalledVersion = new Version(26, 12, 4, 0) };
        var environment = new PackageEnvironment(new Version(10, 0, 19044), true, PackageArchitecture.X64, null);
        var model = new InstallViewModel(_ => throw new IOException("The cache preferences are unavailable."),
            () => new MemoryStream(), new UninstallChatGpt(packages), _ => Task.FromResult(environment),
            checkRelease: token => ChatGptUpdateCoordinator.CheckAsync(PackageArchitecture.X64, packages, packages, token));

        await model.CheckCommand.ExecuteAsync(null);

        Assert.Equal(environment, model.Environment);
        Assert.Equal("26.12.4.0", model.Installed);
        Assert.Equal("26.12.5.0", model.Available);
        Assert.Equal("InstallAvailable", model.StatusKey);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Package_operations_refresh_storage_without_another_catalog_check(bool uninstall, bool refreshFails)
    {
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = new Version(26, 12, 4, 0),
            WaitForFirstDownloadCancellation = false,
            UninstallResult = PackageOperationStatus.Completed
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var initial = new PackageEnvironment(new Version(10, 0, 19044), true, PackageArchitecture.X64,
            new PackageDiskSpace(100, 200, false));
        var updated = initial with { DiskSpace = uninstall ? new(100, 240, false) : new(80, 190, false) };
        var reads = 0;
        var checks = 0;
        var model = new InstallViewModel(_ => Task.FromResult(coordinator), () => new MemoryStream(),
            new UninstallChatGpt(packages), readEnvironment: _ =>
            {
                if (++reads == 1)
                    return Task.FromResult(initial);
                return refreshFails ? Task.FromException<PackageEnvironment>(new IOException()) : Task.FromResult(updated);
            },
            checkRelease: token =>
            {
                checks++;
                return coordinator.CheckAsync(token);
            });

        await model.CheckCommand.ExecuteAsync(null);
        if (uninstall)
            await model.UninstallAsync(removeData: false, confirmed: false);
        else
            await model.InstallCommand.ExecuteAsync(null);

        Assert.Equal(refreshFails ? initial with { DiskSpace = null } : updated, model.Environment);
        Assert.Equal(2, reads);
        Assert.Equal(1, checks);
        Assert.Equal("PackageCompleted", model.StatusKey);
        Assert.False(model.IsBusy);
    }

    [Theory]
    [InlineData(true, "InstallTimeout")]
    [InlineData(false, "InstallLocalQueryFailed")]
    public async Task Failed_local_or_environment_recheck_withdraws_the_previous_offer(bool timedOut, string status)
    {
        var packages = new PackageWorkflow(false) { InstalledVersion = new Version(26, 11, 1, 0) };
        var failed = false;
        var model = new InstallViewModel(_ => throw new InvalidOperationException(), () => new MemoryStream(),
            new UninstallChatGpt(packages), checkRelease: token => !failed
                ? ChatGptUpdateCoordinator.CheckAsync(PackageArchitecture.X64, packages, packages, token)
                : timedOut ? throw new TaskCanceledException() : throw new IOException());
        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.InstallCommand.CanExecute(null));
        failed = true;
        await model.CheckCommand.ExecuteAsync(null);
        Assert.Equal(status, model.StatusKey);
        Assert.Equal("26.11.1.0", model.Installed);
        Assert.Null(model.Available);
        Assert.False(model.InstallCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("network", "InstallSourceUnreachable")]
    [InlineData("timeout", "InstallTimeout")]
    [InlineData("metadata", "InstallSourceInvalid")]
    public async Task Release_check_failure_preserves_local_version_and_disables_stale_install(
        string failure, string expectedStatus)
    {
        var packages = new PackageWorkflow(false) { InstalledVersion = new Version(26, 11, 1, 0) };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));

        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.InstallCommand.CanExecute(null));
        packages.InstalledVersion = new Version(26, 11, 2, 0);
        packages.CatalogError = failure switch
        {
            "network" => new HttpRequestException(),
            "timeout" => new TaskCanceledException(),
            _ => new InvalidDataException()
        };
        await model.CheckCommand.ExecuteAsync(null);

        Assert.Equal(expectedStatus, model.StatusKey);
        Assert.Equal("26.11.2.0", model.Installed);
        Assert.True(model.IsInstalled);
        Assert.Null(model.Available);
        Assert.False(model.InstallCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_shows_the_newer_version_found_by_Windows(bool changedWhileDownloading)
    {
        var newer = new Version(26, 12, 6, 0);
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = new Version(26, 12, 4, 0),
            InstalledOnDeployment = changedWhileDownloading ? newer : null,
            WaitForFirstDownloadCancellation = false
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);
        if (!changedWhileDownloading)
            packages.InstalledVersion = newer;

        await model.InstallCommand.ExecuteAsync(null);

        Assert.Equal("PackageAlreadyCurrent", model.StatusKey);
        Assert.Equal(newer.ToString(), model.Installed);
        Assert.Equal(changedWhileDownloading ? 1 : 0, packages.DownloadAttempts);
        Assert.False(model.InstallCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("download", PackageVerificationFailure.Signature, "PackageVerificationSignature")]
    [InlineData("deploy", PackageVerificationFailure.Architecture, "PackageVerificationArchitecture")]
    [InlineData("deploy", PackageVerificationFailure.Manifest, "PackageVerificationManifest")]
    public async Task Install_shows_the_failed_verification_check(string stage, PackageVerificationFailure failure,
        string expectedStatus)
    {
        var installed = new Version(26, 12, 4, 0);
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = installed,
            WaitForFirstDownloadCancellation = false,
            DownloadError = stage == "download" ? new PackageVerificationException(failure) : null,
            DeploymentError = stage == "deploy" ? new PackageVerificationException(failure) : null
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);

        await model.InstallCommand.ExecuteAsync(null);

        Assert.Equal(expectedStatus, model.StatusKey);
        Assert.Equal(installed.ToString(), model.Installed);
        Assert.False(packages.Deployed);
    }

    [Fact]
    public async Task Staged_update_keeps_the_installed_version_and_can_be_retried()
    {
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = new Version(26, 12, 4, 0),
            WaitForFirstDownloadCancellation = false,
            DeploymentResult = PackageOperationStatus.RegistrationPending
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var log = new RecordingLog();
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages), diagnostics: log);
        await model.CheckCommand.ExecuteAsync(null);
        await model.InstallCommand.ExecuteAsync(null);

        Assert.Equal("PackageRegistrationPending", model.StatusKey);
        Assert.Equal("26.12.4.0", model.Installed);
        Assert.Equal("26.12.5.0", model.Available);
        Assert.True(model.InstallCommand.CanExecute(null));
        Assert.Equal("deploy-deferred", log.Entries.Last().EventName);

        packages.InstalledVersion = new Version(26, 12, 5, 0);
        await model.InstallCommand.ExecuteAsync(null);
        Assert.Equal("PackageAlreadyCurrent", model.StatusKey);
        Assert.Equal(1, packages.DownloadAttempts);
    }

    [Fact]
    public async Task Changed_package_revision_requires_a_fresh_update_check()
    {
        var installed = new Version(26, 12, 4, 0);
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = installed,
            DownloadError = new PackageRevisionChangedException()
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.InstallCommand.CanExecute(null));

        await model.InstallCommand.ExecuteAsync(null);

        Assert.Equal("PackageSourceChanged", model.StatusKey);
        Assert.Equal(installed.ToString(), model.Installed);
        Assert.Null(model.Available);
        Assert.False(model.InstallCommand.CanExecute(null));
        Assert.False(packages.Deployed);

        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.InstallCommand.CanExecute(null));
    }

    [Fact]
    public async Task Uninstall_reports_the_package_already_removed_by_another_tool()
    {
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = new Version(26, 12, 4, 0),
            UninstallResult = PackageOperationStatus.NotInstalled
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);
        packages.InstalledVersion = null;

        await model.UninstallAsync(removeData: false, confirmed: false);

        Assert.Equal("PackageNotInstalled", model.StatusKey);
        Assert.True(model.IsInstallationKnown);
        Assert.False(model.IsInstalled);
    }

    [Fact]
    public async Task Declined_elevation_keeps_the_installed_version_and_the_manual_install_offer()
    {
        var installed = new Version(26, 12, 4, 0);
        var packages = new PackageWorkflow(false)
        {
            InstalledVersion = installed,
            WaitForFirstDownloadCancellation = false,
            DeploymentResult = PackageOperationStatus.Cancelled
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);

        var originalContext = SynchronizationContext.Current;
        var delayedProgress = new DelayedDownloadProgress(originalContext);
        var delivered = 0;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(InstallViewModel.StatusKey) && model.StatusKey == "PackageCancelled")
                delivered += delayedProgress.Deliver();
        };
        Task operation;
        try
        {
            SynchronizationContext.SetSynchronizationContext(delayedProgress);
            operation = model.InstallCommand.ExecuteAsync(null);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
        }
        await operation;

        Assert.True(delivered > 0);
        Assert.Equal("PackageCancelled", model.StatusKey);
        Assert.Equal(installed.ToString(), model.Installed);
        Assert.False(model.IsDownloadPaused);
        Assert.True(model.InstallCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true, "InstallPaused")]
    [InlineData(false, "PackageCancelled")]
    public async Task Stop_pauses_only_when_the_transfer_can_resume(bool canResume, string expectedStatus)
    {
        var token = TestContext.Current.CancellationToken;
        var packages = new PackageWorkflow(canResume);
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var storageReads = 0;
        var environment = new PackageEnvironment(new Version(10, 0, 19044), true, PackageArchitecture.X64, null);
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages), readEnvironment: readToken =>
            {
                Assert.False(readToken.IsCancellationRequested);
                storageReads++;
                return Task.FromResult(environment);
            });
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
        Assert.Equal(2, storageReads);

        if (!canResume)
            return;

        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.IsDownloadPaused);
        await model.InstallCommand.ExecuteAsync(null);
        Assert.True(packages.Deployed);
        Assert.False(model.IsDownloadPaused);
        Assert.Equal("PackageCompleted", model.StatusKey);
    }

    [Fact]
    public async Task Verified_download_shows_installation_while_Windows_is_working()
    {
        var continueDeployment = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var packages = new PackageWorkflow(false)
        {
            WaitForFirstDownloadCancellation = false,
            ContinueDeployment = continueDeployment.Task
        };
        var coordinator = new ChatGptUpdateCoordinator(PackageArchitecture.X64, packages, packages, packages,
            packages, "cache");
        var model = new InstallViewModel(_ => Task.FromResult(coordinator),
            () => new MemoryStream(), new UninstallChatGpt(packages));
        await model.CheckCommand.ExecuteAsync(null);
        var installing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(InstallViewModel.StatusKey) && model.StatusKey == "InstallDeploying")
                installing.TrySetResult();
        };
        var operation = model.InstallCommand.ExecuteAsync(null);
        try
        {
            await installing.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(model.IsBusy);
            Assert.False(model.CanPauseDownload);
            Assert.False(packages.Deployed);
        }
        finally
        {
            continueDeployment.TrySetResult();
            await operation;
        }

        Assert.True(packages.Deployed);
        Assert.Equal("PackageCompleted", model.StatusKey);
    }

    private sealed class DelayedDownloadProgress(SynchronizationContext? originalContext) : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object State)> _pending = new();

        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (state is DownloadProgress)
                _pending.Enqueue((callback, state));
            else if (originalContext is not null)
                originalContext.Post(callback, state);
            else
                base.Post(callback, state);
        }

        public int Deliver()
        {
            var delivered = 0;
            while (_pending.TryDequeue(out var report))
            {
                report.Callback(report.State);
                delivered++;
            }
            return delivered;
        }
    }

    private sealed class PackageWorkflow(bool canResume) : IReleaseCatalog, IChatGptInstallation,
        IPackageDownloadService, IChatGptPackageInstaller
    {
        private int _attempts;
        public bool Deployed { get; private set; }
        public Version? InstalledVersion { get; set; }
        public Version? InstalledOnDeployment { get; init; }
        public PackageOperationStatus? UninstallResult { get; init; }
        public bool WaitForFirstDownloadCancellation { get; init; } = true;
        public int DownloadAttempts => _attempts;
        public Exception? CatalogError { get; set; }
        public Exception? DownloadError { get; init; }
        public Exception? DeploymentError { get; init; }
        public PackageOperationStatus? DeploymentResult { get; init; }
        public Task? ContinueDeployment { get; init; }

        public async Task DownloadAsync(PackageRelease release, string path, IProgress<DownloadProgress> progress,
            CancellationToken cancellationToken)
        {
            if (DownloadError is { } error)
                throw error;
            if (++_attempts == 1 && WaitForFirstDownloadCancellation)
            {
                progress.Report(new DownloadProgress(1024, release.Size, canResume));
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            progress.Report(new DownloadProgress(release.Size, release.Size, false, PackageDownloadPhase.Verified));
        }

        public Task<PackageRelease?> GetLatestAsync(PackageArchitecture architecture, CancellationToken cancellationToken) =>
            CatalogError is { } error ? Task.FromException<PackageRelease?>(error) :
            Task.FromResult<PackageRelease?>(new PackageRelease(new Version(26, 12, 5, 0), architecture,
                PackageRelease.GetOfficialUri(architecture), 2048, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\""));

        public Task<Version?> GetInstalledVersionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(InstalledVersion);

        public async Task<PackageOperationStatus> InstallAsync(string path, PackageRelease release,
            CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment)
        {
            if (ContinueDeployment is not null)
                await ContinueDeployment.WaitAsync(cancellationToken);
            if (DeploymentError is { } error)
                throw error;
            if (DeploymentResult is { } result)
                return result;
            if (InstalledOnDeployment is { } newer)
            {
                InstalledVersion = newer;
                return PackageOperationStatus.AlreadyCurrent;
            }
            Deployed = true;
            return PackageOperationStatus.Completed;
        }

        public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken) =>
            Task.FromResult(UninstallResult ?? throw new NotSupportedException());
    }

    private sealed class RecordingLog : IDiagnosticLog
    {
        public List<DiagnosticEvent> Entries { get; } = [];

        public Task WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<string> ExportSanitizedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ClearAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
