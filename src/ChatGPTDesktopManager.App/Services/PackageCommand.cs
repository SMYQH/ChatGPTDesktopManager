using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.App.Services;

public sealed record PackageCommand(string Action, string? LocalPath = null, string? CacheDirectory = null,
    bool ForceClose = false)
{
    public static PackageCommand? Parse(string[] args)
    {
        if (args is ["--help" or "--version" or "--check"])
            return new(args[0]);
        if (args is not ["--install", "--silent", ..])
            return null;

        var close = false;
        string? local = null, cache = null;
        const string packageOption = "--local-msix=";
        const string cacheOption = "--pkg-dir=";
        foreach (var option in args.Skip(2))
        {
            if (option == "--force-close" && !close)
                close = true;
            else if (option.StartsWith(packageOption, StringComparison.Ordinal) && local is null
                && !string.IsNullOrWhiteSpace(option[packageOption.Length..]))
                local = option[packageOption.Length..];
            else if (option.StartsWith(cacheOption, StringComparison.Ordinal) && cache is null
                && !string.IsNullOrWhiteSpace(option[cacheOption.Length..]))
                cache = option[cacheOption.Length..];
            else
                return null;
        }
        return local is not null && cache is not null ? null : new(args[0], local, cache, close);
    }

    public static int ExitCode(PackageOperationStatus status) => status switch
    {
        PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent => 0,
        PackageOperationStatus.Busy or PackageOperationStatus.RegistrationPending or PackageOperationStatus.AccessDenied
            or PackageOperationStatus.PolicyBlocked or PackageOperationStatus.ServiceDisabled => 2,
        _ => 1
    };

    internal async Task<int> RunAsync(CancellationToken token)
    {
        try
        {
            if (Action == "--help")
            {
                Console.WriteLine("ChatGPT Desktop Manager --check | --version | --help");
                Console.WriteLine("--install --silent [--local-msix=FILE | --pkg-dir=DIR] [--force-close]");
                Console.WriteLine("--force-close can interrupt ChatGPT and Codex tasks. Save work first.");
                Console.WriteLine("Exit codes: 0 success, 1 error, 2 action required, 10 update or installation available.");
                return 0;
            }
            if (Action == "--version")
            {
                Console.WriteLine(ManagerDeployment.DiagnosticBuild);
                return 0;
            }

            var services = new WindowsPackageServices(diagnostics: AppActivityLog.Log,
                confirmClose: _ => Task.FromResult(ForceClose));
            if (Action == "--check")
            {
                var check = await services.CheckAsync(token);
                Console.WriteLine($"installed={check.Installed} available={check.Available?.Version} failure={check.Failure}");
                return check.Available is null ? 1 : check.CanInstall ? 10 : 0;
            }

            using var operation = UpdateSettings.Store.AcquirePackageOperation();
            await AppActivityLog.RecordAsync("install", "deploy-started");
            ChatGptInstallResult result;
            if (LocalPath is not null)
            {
                await AppActivityLog.RecordAsync("install", "deploy-local");
                result = await services.InstallLocalAsync(Path.GetFullPath(LocalPath), token);
            }
            else
            {
                var preferences = (await UpdateSettings.Store.ReadAsync(token)).Downloads;
                if (CacheDirectory is not null)
                    preferences = preferences with { CacheDirectory = LocalDownloadSettings.ValidateLocalDirectory(CacheDirectory) };
                var coordinator = services.CreateCoordinator(preferences);
                var check = await coordinator.CheckAsync(token);
                if (check.Available is not { } release)
                {
                    await AppActivityLog.RecordAsync("install", "deploy-source-unavailable");
                    return 1;
                }
                result = await coordinator.InstallAsync(release, new Progress<DownloadProgress>(), token);
            }
            await AppActivityLog.RecordAsync("install", "deploy-" + result.DiagnosticOutcome());
            Console.WriteLine($"status={result.Status} verification={result.VerificationFailure}");
            return ExitCode(result.Status);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020))
        {
            await AppActivityLog.RecordAsync("install", "deploy-busy");
            return 2;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or COMException or OperationCanceledException or HttpRequestException or NotSupportedException)
        {
            await AppActivityLog.RecordAsync("install", Action == "--check" ? "check-failed" : "deploy-failed");
            Console.Error.WriteLine($"error=0x{error.HResult:X8}");
            return 1;
        }
    }
}
