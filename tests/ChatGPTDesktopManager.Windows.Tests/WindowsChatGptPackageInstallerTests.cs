using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Diagnostics;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsChatGptPackageInstallerTests
{
    private static readonly Version Previous = new(26, 1201, 5006, 0);
    private static readonly Version Requested = new(26, 1209, 2770, 0);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Elevation_stages_only_noncanonical_names_and_keeps_the_original_on_cancel(bool managed)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string canonical = "ChatGPT-x64-26.1209.2770.0.msix";
            var original = Path.Combine(directory.FullName, managed ? canonical : "custom name.msix");
            File.WriteAllText(original, "abc");
            var release = new PackageRelease(Requested, PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), 3, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity);
            string? staged = null;
            var result = await WindowsChatGptPackageInstaller.RequestElevationAsync(original, release, (path, _, _) =>
            {
                staged = path;
                Assert.Equal(canonical, Path.GetFileName(path));
                Assert.Equal(managed, original == path);
                Assert.Equal("abc", File.ReadAllText(path));
                return Task.FromResult(PackageOperationStatus.Cancelled);
            }, TestContext.Current.CancellationToken);
            Assert.Equal(PackageOperationStatus.Cancelled, result);
            Assert.Equal(managed, File.Exists(staged));
            Assert.Equal("abc", File.ReadAllText(original));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Preflight_distinguishes_disabled_services_from_missing_or_manual_configuration()
    {
        Assert.Equal(DeploymentWarning.None, WindowsPackageServices.GetWarnings(3, null, null));
        Assert.Equal(DeploymentWarning.AppXSvc | DeploymentWarning.ClipSVC | DeploymentWarning.Policy,
            WindowsPackageServices.GetWarnings(4, 4, 0));
        Assert.Equal(DeploymentWarning.ClipSVC, WindowsPackageServices.GetWarnings(2, 4, 1));
    }

    [Theory]
    [InlineData("26.1209.2770.0", PackageOperationStatus.AlreadyCurrent)]
    [InlineData("26.1201.5006.0", PackageOperationStatus.Failed)]
    public async Task Downgrade_hresult_requires_confirmation_of_the_registered_version(string registered,
        PackageOperationStatus expected)
    {
        var installer = new WindowsChatGptPackageInstaller(new WindowsPackageVerifier());
        var result = await installer.DeployVerifiedAsync(Previous, Requested, null,
            (_, _) => Task.FromResult((unchecked((int)0x80073D06), false)),
            () => Version.Parse(registered), null, TestContext.Current.CancellationToken);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(true, false, PackageOperationStatus.RegistrationPending)]
    [InlineData(false, false, PackageOperationStatus.RegistrationPending)]
    [InlineData(true, true, PackageOperationStatus.Completed)]
    public async Task An_unchanged_registration_after_staging_requires_consent_to_close_the_target(
        bool reportedRegistered, bool consent, PackageOperationStatus expected)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var token = TestContext.Current.CancellationToken;
            var prompts = 0;
            var installer = new WindowsChatGptPackageInstaller(new WindowsPackageVerifier(), diagnostics: log,
                confirmClose: _ => Task.FromResult(++prompts == 1 && consent));
            var current = Previous;
            var attempts = 0;
            var result = await installer.DeployVerifiedAsync(Previous, Requested, null, (options, _) =>
            {
                attempts++;
                Assert.False(options.ForceAppShutdown);
                Assert.Equal(attempts == 1, options.DeferRegistrationWhenPackagesAreInUse);
                Assert.Equal(attempts == 2, options.ForceTargetAppShutdown);
                if (attempts == 2)
                    current = Requested;
                return Task.FromResult((0, reportedRegistered));
            }, () => current, null, token);

            Assert.Equal(expected, result);
            Assert.Equal(1, prompts);
            Assert.Equal(consent ? 2 : 1, attempts);
            var report = await log.ExportSanitizedAsync(token);
            Assert.Contains("deploy-version-before\tversion=26.1201.5006.0", report);
            Assert.Contains("deploy-version-target\tversion=26.1209.2770.0", report);
            Assert.Contains("deploy-version-after\tversion=26.1201.5006.0", report);
            Assert.Contains(reportedRegistered ? "deploy-native-registered" : "deploy-native-unregistered", report);
            Assert.Contains("deploy-registration-pending", report);
            Assert.Contains(consent ? "deploy-close-approved" : "deploy-close-declined", report);
            Assert.Equal(consent, report.Contains("deploy-version-after\tversion=26.1209.2770.0"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true, 0, PackageOperationStatus.Failed)]
    [InlineData(true, false, 0, PackageOperationStatus.Failed)]
    [InlineData(false, true, unchecked((int)0x80073D02), PackageOperationStatus.Busy)]
    [InlineData(true, true, unchecked((int)0x80070005), PackageOperationStatus.AccessDenied)]
    public async Task No_shutdown_prompt_for_scheduled_updates_first_installs_or_unrelated_failures(
        bool interactive, bool installed, int error, PackageOperationStatus expected)
    {
        var installer = new WindowsChatGptPackageInstaller(new WindowsPackageVerifier(),
            confirmClose: _ => throw new InvalidOperationException("Unexpected shutdown prompt."));
        var result = await installer.DeployVerifiedAsync(installed ? Previous : null, Requested,
            interactive ? null : _ => Task.FromResult<PackageOperationStatus?>(null),
            (options, _) =>
            {
                Assert.False(options.ForceTargetAppShutdown);
                Assert.Equal(interactive && installed, options.DeferRegistrationWhenPackagesAreInUse);
                return Task.FromResult((error, true));
            }, () => installed ? Previous : null, null, TestContext.Current.CancellationToken);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retry_skips_shutdown_if_the_update_finished_or_was_cancelled_during_confirmation(bool cancel)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var current = Previous;
        var installer = new WindowsChatGptPackageInstaller(new WindowsPackageVerifier(), confirmClose: _ =>
        {
            if (cancel)
                source.Cancel();
            else
                current = Requested;
            return Task.FromResult(true);
        });
        var attempts = 0;
        var operation = installer.DeployVerifiedAsync(Previous, Requested, null, (_, _) =>
        {
            attempts++;
            return Task.FromResult((unchecked((int)0x80073D02), false));
        }, () => current, null, source.Token);

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        else
            Assert.Equal(PackageOperationStatus.AlreadyCurrent, await operation);
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData(0, PackageOperationStatus.Completed, 0)]
    [InlineData(unchecked((int)0x80070005), PackageOperationStatus.AccessDenied, 0)]
    [InlineData(unchecked((int)0x80073CFD), PackageOperationStatus.PrerequisiteFailed, 0)]
    [InlineData(unchecked((int)0x80073CFF), PackageOperationStatus.PolicyBlocked, 0)]
    [InlineData(unchecked((int)0x80073CF3), PackageOperationStatus.DependencyFailed, 0)]
    [InlineData(unchecked((int)0x80070422), PackageOperationStatus.ServiceDisabled, 0)]
    [InlineData(unchecked((int)0x80073CF6), PackageOperationStatus.RegistrationFailed, 0)]
    [InlineData(unchecked((int)0x80073CF9), PackageOperationStatus.DeploymentFailed, 0)]
    [InlineData(unchecked((int)0x800B0109), PackageOperationStatus.UntrustedCertificate, 0)]
    [InlineData(unchecked((int)0x800702E4), PackageOperationStatus.Cancelled, 1)]
    [InlineData(unchecked((int)0x80073D28), PackageOperationStatus.Cancelled, 1)]
    public async Task Only_elevation_required_offers_an_interactive_retry(int result, PackageOperationStatus status, int prompts)
    {
        var requests = 0;
        var actual = await WindowsChatGptPackageInstaller.DeployAsync(_ => Task.FromResult(result), _ =>
        {
            requests++;
            return Task.FromResult(PackageOperationStatus.Cancelled);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(prompts, requests);
        Assert.Equal(status, actual);
    }

    [Fact]
    public async Task Scheduled_deployment_cannot_request_elevation()
    {
        var status = await WindowsChatGptPackageInstaller.DeployAsync(_ => Task.FromException<int>(
            new COMException("Elevation required.", unchecked((int)0x800702E4))), null,
            TestContext.Current.CancellationToken);

        Assert.Equal(PackageOperationStatus.AccessDenied, status);
    }

    [Fact]
    public async Task In_use_error_from_the_deployment_projection_is_reported_as_busy()
    {
        var status = await WindowsChatGptPackageInstaller.DeployAsync(_ => Task.FromException<int>(
            new ProjectedDeploymentException(unchecked((int)0x80073D02))), null,
            TestContext.Current.CancellationToken);

        Assert.Equal(PackageOperationStatus.Busy, status);
    }

    [Theory]
    [InlineData(0, PackageOperationStatus.Failed, "deploy-registration-mismatch")]
    [InlineData(unchecked((int)0x80073D02), PackageOperationStatus.Busy, "deploy-native-error\t0x80073D02")]
    [InlineData(unchecked((int)0x80073CFF), PackageOperationStatus.PolicyBlocked, "deploy-native-error\t0x80073CFF")]
    public async Task A_failed_retry_never_prompts_again_or_reports_success(int error, PackageOperationStatus expected,
        string detail)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var log = new LocalDiagnosticLog(directory.FullName);
            var token = TestContext.Current.CancellationToken;
            var prompts = 0;
            var installer = new WindowsChatGptPackageInstaller(new WindowsPackageVerifier(), diagnostics: log,
                confirmClose: _ => Task.FromResult(++prompts == 1));
            var result = await installer.DeployVerifiedAsync(Previous, Requested, null, (options, _) =>
            {
                if (options.ForceTargetAppShutdown && error != 0)
                    throw new ProjectedDeploymentException(error);
                return Task.FromResult((0, true));
            }, () => Previous, null, token);

            Assert.Equal(expected, result);
            Assert.Equal(1, prompts);
            Assert.Contains(detail, await log.ExportSanitizedAsync(token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, "26.1.1.0", PackageOperationStatus.RegistrationPending)]
    [InlineData(false, "26.1.1.0", PackageOperationStatus.Failed)]
    [InlineData(true, "26.1.2.0", PackageOperationStatus.Completed)]
    [InlineData(true, "26.1.3.0", PackageOperationStatus.AlreadyCurrent)]
    public void A_staged_update_is_reported_separately_from_the_registered_version(bool pending,
        string installed, PackageOperationStatus expected)
    {
        Assert.Equal(expected, WindowsChatGptPackageInstaller.ConfirmRegistration(PackageOperationStatus.Completed,
            pending, Version.Parse(installed), new Version(26, 1, 2, 0)));
    }

    private sealed class ProjectedDeploymentException : Exception
    {
        public ProjectedDeploymentException(int error) => HResult = error;
    }

    [Fact]
    public async Task Cancellation_after_the_standard_attempt_prevents_the_elevated_retry()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsChatGptPackageInstaller.DeployAsync(_ =>
        {
            cancellation.Cancel();
            return Task.FromResult(unchecked((int)0x800702E4));
        }, _ => throw new InvalidOperationException("A cancelled attempt must not request elevation."), cancellation.Token));
    }

    [Fact]
    public async Task Administrator_credentials_from_another_account_cannot_deploy_for_the_requester()
    {
        var status = await WindowsElevatedChatGptInstall.RunAsync("S-1-0-0", "", "", "", "");

        Assert.Equal(PackageOperationStatus.AccessDenied, status);
    }
}
