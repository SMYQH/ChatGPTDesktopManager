using System.Diagnostics;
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

    public static string FormatCheck(ChatGptReleaseStatus check, bool requireRelease = false)
    {
        var failure = requireRelease && check.Available is null && check.Failure == ChatGptReleaseCheckFailure.None
            ? "NoRelease" : check.Failure.ToString();
        return $"installed={check.Installed} available={check.Available?.Version} failure={failure}" + NetworkField(check.NetworkError);
    }

    private static string NetworkField(NetworkFailure? error) => error is null ? "" : " " + error.Field;

    internal async Task<int> RunAsync(CancellationToken token)
    {
        var action = Action == "--check" ? "check" : "deploy";
        var elapsed = Stopwatch.StartNew();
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
                await AppActivityLog.RecordAsync("install", "check-started");
                var check = await services.CheckAsync(token);
                await AppActivityLog.Log.RecordElapsedAsync("install", "check-" + check.Failure.DiagnosticOutcome(),
                    elapsed, check.NetworkError);
                Console.WriteLine(FormatCheck(check));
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
                    var outcome = check.Failure == ChatGptReleaseCheckFailure.None
                        ? "no-release" : check.Failure.DiagnosticOutcome();
                    await AppActivityLog.Log.RecordElapsedAsync("install", "deploy-" + outcome, elapsed, check.NetworkError);
                    Console.Error.WriteLine(FormatCheck(check, requireRelease: true));
                    return 1;
                }
                result = await coordinator.InstallAsync(release, new Progress<DownloadProgress>(), token);
            }
            await AppActivityLog.Log.RecordElapsedAsync("install", "deploy-" + result.DiagnosticOutcome(), elapsed);
            Console.WriteLine($"status={result.Status} verification={result.VerificationFailure}" + NetworkField(result.NetworkError));
            return ExitCode(result.Status);
        }
        catch (IOException error) when (error.HResult == unchecked((int)0x80070020))
        {
            await AppActivityLog.Log.RecordElapsedAsync("install", action + "-busy", elapsed);
            Console.Error.WriteLine($"error=0x{error.HResult:X8} status=Busy");
            return 2;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or COMException or OperationCanceledException or HttpRequestException or NotSupportedException)
        {
            var network = NetworkFailure.From(error);
            var outcome = error switch
            {
                HttpRequestException or HttpIOException or EndOfStreamException => "source-unavailable",
                OperationCanceledException => token.IsCancellationRequested ? "cancelled" : "timeout",
                UnauthorizedAccessException => "access-denied",
                InvalidDataException => "invalid-data",
                _ => "failed"
            };
            await AppActivityLog.Log.RecordElapsedAsync("install", action + "-" + outcome, elapsed, network);
            Console.Error.WriteLine($"error=0x{error.HResult:X8}" + NetworkField(network));
            return 1;
        }
    }
}
