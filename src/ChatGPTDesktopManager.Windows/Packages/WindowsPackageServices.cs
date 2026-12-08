using System.Runtime.InteropServices;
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
        IDiagnosticLog? diagnostics = null)
    {
        _diagnostics = diagnostics;
        _installer = new WindowsChatGptPackageInstaller(_verifier, requestElevation, diagnostics);
    }

    public UninstallChatGpt CreateUninstall() => new(_installer);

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
        return new PackageEnvironment(windowsVersion, windowsSupported, ReadArchitecture(), space);
    }, cancellationToken);

    public ChatGptUpdateCoordinator CreateCoordinator(string cacheDirectory, bool resumeAfterRestart = true)
    {
        var architecture = RequireArchitecture();
        var downloader = new ResumablePackageDownloadService(cacheDirectory, _verifier, resumeAfterRestart, _diagnostics);
        return new ChatGptUpdateCoordinator(architecture, _catalog, _installer, downloader, _installer, cacheDirectory);
    }

    private static PackageArchitecture RequireArchitecture() => ReadArchitecture() ?? throw new PlatformNotSupportedException();

    internal static PackageArchitecture? ReadArchitecture() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => PackageArchitecture.X64,
        Architecture.Arm64 => PackageArchitecture.Arm64,
        _ => null
    };
}
