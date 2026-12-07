using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class WindowsChatGptPackageInstallerTests
{
    [Theory]
    [InlineData(0, PackageOperationStatus.Completed, 0)]
    [InlineData(unchecked((int)0x80070005), PackageOperationStatus.AccessDenied, 0)]
    [InlineData(unchecked((int)0x80073CFF), PackageOperationStatus.Failed, 0)]
    [InlineData(unchecked((int)0x800702E4), PackageOperationStatus.Cancelled, 1)]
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
