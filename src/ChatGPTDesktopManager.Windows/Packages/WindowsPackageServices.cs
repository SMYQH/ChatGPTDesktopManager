using System.Runtime.InteropServices;
using Microsoft.Win32;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class WindowsPackageServices
{
    private const int MinimumWindowsBuild = 19044;
    private readonly WindowsPackageVerifier _verifier = new();
    private readonly WindowsChatGptPackageInstaller _installer;
    private readonly OpenAiReleaseCatalog _catalog = new();
    private readonly IDiagnosticLog? _diagnostics;

    public WindowsPackageServices(Func<string, PackageRelease, CancellationToken, Task<PackageOperationStatus>>? requestElevation = null,
        IDiagnosticLog? diagnostics = null, Func<CancellationToken, Task<bool>>? confirmClose = null)
    {
        _diagnostics = diagnostics;
        _installer = new WindowsChatGptPackageInstaller(_verifier, requestElevation, diagnostics, confirmClose);
    }

    public UninstallChatGpt CreateUninstall() => new(_installer);

    public async Task<ChatGptInstallResult> InstallLocalAsync(string path, CancellationToken token)
    {
        try
        {
            var release = await _verifier.InspectLocalAsync(path, RequireArchitecture(), token).ConfigureAwait(false);
            var status = await _installer.InstallAsync(path, release, token).ConfigureAwait(false);
            var installed = await _installer.GetInstalledVersionAsync(CancellationToken.None).ConfigureAwait(false);
            return new(status, installed);
        }
        catch (PackageVerificationException error)
        {
            return new(PackageOperationStatus.InvalidPackage, VerificationFailure: error.Failure);
        }
    }

    public static Task OpenChatGptAsync() => Task.Run(() =>
    {
        if (WindowsChatGptPackageInstaller.FindInstalled(new global::Windows.Management.Deployment.PackageManager())
            is not { IsDevelopmentMode: false })
            throw new InvalidOperationException("The installed package is unavailable.");
        Appearance.ChatGptDebugLauncher.Activate(null);
    });

    public Task<PackageOperationStatus> ReinstallAsync(CancellationToken cancellationToken) =>
        _installer.ReinstallAsync(cancellationToken);

    public Task<Version?> ReadInstalledVersionAsync(CancellationToken cancellationToken) =>
        _installer.GetInstalledVersionAsync(cancellationToken);

    public Task<ChatGptReleaseStatus> CheckAsync(CancellationToken cancellationToken) =>
        ChatGptUpdateCoordinator.CheckAsync(RequireArchitecture(), _catalog, _installer, cancellationToken);

    public static Task<PackageEnvironment> ReadEnvironmentAsync(LocalDownloadSettings settings, CancellationToken cancellationToken)
        => Task.Run(async () =>
    {
        var windowsVersion = Environment.OSVersion.Version;
        var windowsSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, MinimumWindowsBuild);
        PackageDiskSpace? space;
        try
        {
            var preferences = await settings.ReadAsync(cancellationToken).ConfigureAwait(false);
            space = WindowsPackageDiskSpace.Current.Read(preferences.Downloads.CacheDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            space = null;
        }
        return new PackageEnvironment(windowsVersion, windowsSupported, ReadArchitecture(), space, ReadWarnings());
    }, cancellationToken);

    private static DeploymentWarning ReadWarnings()
    {
        static int? Read(string path, string name)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                return key?.GetValue(name) as int?;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }
        return GetWarnings(Read(@"SYSTEM\CurrentControlSet\Services\AppXSvc", "Start"),
            Read(@"SYSTEM\CurrentControlSet\Services\ClipSVC", "Start"),
            Read(@"SOFTWARE\Policies\Microsoft\Windows\Appx", "AllowAllTrustedApps"));
    }

    internal static DeploymentWarning GetWarnings(int? deployment, int? licensing, int? policy) =>
        (deployment == 4 ? DeploymentWarning.AppXSvc : 0)
        | (licensing == 4 ? DeploymentWarning.ClipSVC : 0)
        | (policy == 0 ? DeploymentWarning.Policy : 0);

    public ChatGptUpdateCoordinator CreateCoordinator(DownloadPreferences preferences)
    {
        var architecture = RequireArchitecture();
        var downloader = new ResumablePackageDownloadService(preferences.CacheDirectory, _verifier,
            preferences.ResumeAfterRestart, _diagnostics);
        return new ChatGptUpdateCoordinator(architecture, _catalog, _installer, downloader, _installer,
            preferences.CacheDirectory, preferences.KeepPackage ? null : PackageCacheRetention.RemoveInstalled);
    }

    private static PackageArchitecture RequireArchitecture() => ReadArchitecture() ?? throw new PlatformNotSupportedException();

    internal static PackageArchitecture? ReadArchitecture() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => PackageArchitecture.X64,
        Architecture.Arm64 => PackageArchitecture.Arm64,
        _ => null
    };
}
