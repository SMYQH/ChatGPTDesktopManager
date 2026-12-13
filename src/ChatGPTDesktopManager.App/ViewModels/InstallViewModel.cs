using System.Diagnostics;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class InstallViewModel : ObservableObject
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private readonly Func<CancellationToken, Task<ChatGptUpdateCoordinator>> _createCoordinator;
    private readonly Func<CancellationToken, Task<ChatGptReleaseStatus>> _checkRelease;
    private readonly Func<CancellationToken, Task<Version?>>? _readInstalledVersion;
    private readonly Func<IDisposable> _acquireOperation;
    private readonly UninstallChatGpt _uninstall;
    private readonly Func<CancellationToken, Task<PackageOperationStatus>>? _reinstall;
    private readonly Func<string, CancellationToken, Task<ChatGptInstallResult>>? _installLocal;
    private CancellationTokenSource? _localCancellation;
    private readonly Func<CancellationToken, Task<PackageEnvironment>>? _readEnvironment;
    private readonly IDiagnosticLog? _diagnostics;
    private ChatGptReleaseStatus? _release;
    private PackageEnvironment? _environment;
    private CancellationToken _activeOperation;
    private bool _initialInstallationReadStarted;
    private bool _busy;
    private bool _canPauseDownload;
    private bool _isDownloadPaused;
    private bool _pauseRequested;
    private DownloadProgress? _transfer;
    private NetworkFailure? _networkError;
    private string _statusKey = "InstallReady";

    public InstallViewModel(Func<CancellationToken, Task<ChatGptUpdateCoordinator>> createCoordinator,
        Func<IDisposable> acquireOperation, UninstallChatGpt uninstall,
        Func<CancellationToken, Task<PackageEnvironment>>? readEnvironment = null, IDiagnosticLog? diagnostics = null,
        Func<CancellationToken, Task<ChatGptReleaseStatus>>? checkRelease = null,
        Func<CancellationToken, Task<Version?>>? readInstalledVersion = null,
        Func<CancellationToken, Task<PackageOperationStatus>>? reinstall = null,
        Func<string, CancellationToken, Task<ChatGptInstallResult>>? installLocal = null)
    {
        _createCoordinator = createCoordinator;
        _checkRelease = checkRelease ?? CheckWithCoordinatorAsync;
        _readInstalledVersion = readInstalledVersion;
        _acquireOperation = acquireOperation;
        _uninstall = uninstall;
        _reinstall = reinstall;
        _installLocal = installLocal;
        _readEnvironment = readEnvironment;
        _diagnostics = diagnostics;
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !IsBusy);
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => !IsBusy && HasInstallOffer);
        ReinstallCommand = new AsyncRelayCommand(ReinstallAsync, () => !IsBusy && IsInstalled && _reinstall is not null);
        StopCommand = new RelayCommand(Stop, CanStop);
    }

    public IAsyncRelayCommand CheckCommand { get; }
    public IAsyncRelayCommand InstallCommand { get; }
    public IAsyncRelayCommand ReinstallCommand { get; }
    public IRelayCommand StopCommand { get; }
    public string? Installed => _release?.Installed?.ToString();
    public bool IsInstallationKnown => _release is not null;
    public string? Available => _release?.Available?.Version.ToString();
    public long? AvailableBytes => _release?.Available?.Size;
    public bool IsInstalled => _release?.Installed is not null;
    internal bool HasInstallOffer => _release?.CanInstall == true;

    public PackageEnvironment? Environment
    {
        get => _environment;
        private set => SetProperty(ref _environment, value);
    }

    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value))
                return;
            CheckCommand.NotifyCanExecuteChanged();
            InstallCommand.NotifyCanExecuteChanged();
            ReinstallCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    public NetworkFailure? NetworkError
    {
        get => _networkError;
        private set => SetProperty(ref _networkError, value);
    }

    public DownloadProgress? Transfer
    {
        get => _transfer;
        private set
        {
            if (SetProperty(ref _transfer, value))
                OnPropertyChanged(nameof(Percent));
        }
    }

    public double Percent => Transfer is { TotalBytes: > 0 } value
        ? Math.Clamp(100d * value.ReceivedBytes / value.TotalBytes.Value, 0, 100) : 0;

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    public bool CanPauseDownload
    {
        get => _canPauseDownload;
        private set => SetProperty(ref _canPauseDownload, value);
    }

    public bool IsDownloadPaused
    {
        get => _isDownloadPaused;
        private set => SetProperty(ref _isDownloadPaused, value);
    }

    public async Task LoadInitialInstallationAsync()
    {
        if (_readInstalledVersion is null || _initialInstallationReadStarted || IsInstallationKnown || IsBusy)
            return;

        _initialInstallationReadStarted = true;
        try
        {
            var installed = await _readInstalledVersion(CancellationToken.None);
            if (!IsInstallationKnown)
                SetRelease(new ChatGptReleaseStatus(installed, null));
        }
        catch (Exception error) when (error is IOException or COMException or UnauthorizedAccessException)
        {
            // A manual check can retry the local query and report an error if it still fails.
            if (!IsInstallationKnown && !IsBusy && StatusKey == "InstallReady")
                StatusKey = "InstallLocalQueryFailed";
            await _diagnostics.RecordAsync("install", "local-query-failed");
        }
    }

    private Task ReinstallAsync(CancellationToken cancellationToken) => RunAsync("reinstall", async () =>
    {
        if (!IsInstalled || _reinstall is null)
            return "not-installed";

        StatusKey = "PackageReinstalling";
        using var operation = await Task.Run(_acquireOperation, cancellationToken);
        var result = await _reinstall(cancellationToken);
        if (result == PackageOperationStatus.NotInstalled)
            SetRelease(_release! with { Installed = null });
        if (result == PackageOperationStatus.Cancelled)
            return ReportStopped();
        StatusKey = result == PackageOperationStatus.Completed ? "PackageReinstalled" : "Package" + result;
        return result.DiagnosticOutcome();
    }, cancellationToken);

    public async Task UninstallAsync(bool removeData, bool confirmed)
    {
        if (IsBusy || !IsInstalled)
            return;

        await RunAsync("remove", async () =>
        {
            StatusKey = "PackageRemoving";
            using var operation = await Task.Run(_acquireOperation);
            var result = await _uninstall.ExecuteAsync(removeData, confirmed, CancellationToken.None);
            if (result is PackageOperationStatus.Completed or PackageOperationStatus.NotInstalled)
                SetRelease(_release is null ? null : _release with { Installed = null });
            StatusKey = "Package" + result;
            return result.DiagnosticOutcome();
        }, CancellationToken.None, refreshEnvironment: !removeData || confirmed);
    }

    private Task CheckAsync(CancellationToken cancellationToken) => RunAsync("check", async () =>
    {
        StatusKey = "InstallChecking";
        if (_readEnvironment is not null)
        {
            var environment = await _readEnvironment(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Environment = environment;
            if (environment.Warnings.HasFlag(DeploymentWarning.AppXSvc))
                await _diagnostics.RecordAsync("install", "check-appx-disabled");
            if (environment.Warnings.HasFlag(DeploymentWarning.ClipSVC))
                await _diagnostics.RecordAsync("install", "check-licensing-disabled");
            if (environment.Warnings.HasFlag(DeploymentWarning.Policy))
                await _diagnostics.RecordAsync("install", "check-policy-restricted");
            cancellationToken.ThrowIfCancellationRequested();
            if (!environment.WindowsSupported || environment.Architecture is null)
            {
                SetRelease(null);
                StatusKey = environment.WindowsSupported
                    ? "InstallArchitectureUnsupported" : "InstallWindowsVersionUnsupported";
                return environment.WindowsSupported ? "architecture-unsupported" : "windows-unsupported";
            }
        }

        var release = await _checkRelease(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        SetRelease(release);
        NetworkError = release.NetworkError;
        StatusKey = release.Failure switch
        {
            ChatGptReleaseCheckFailure.SourceUnavailable => "InstallSourceUnreachable",
            ChatGptReleaseCheckFailure.TimedOut => "InstallTimeout",
            ChatGptReleaseCheckFailure.InvalidMetadata => "InstallSourceInvalid",
            _ when IsDownloadPaused => "InstallPaused",
            _ when release.CanInstall => "InstallAvailable",
            _ when release.Available is null => "InstallNoRelease",
            _ => "PackageAlreadyCurrent"
        };
        return release.Failure.DiagnosticOutcome();
    }, cancellationToken);

    private async Task<ChatGptReleaseStatus> CheckWithCoordinatorAsync(CancellationToken cancellationToken)
    {
        var coordinator = await _createCoordinator(cancellationToken);
        return await coordinator.CheckAsync(cancellationToken);
    }

    public async Task InstallLocalAsync(string path)
    {
        if (IsBusy || _installLocal is null)
            return;
        using var cancellation = new CancellationTokenSource();
        _localCancellation = cancellation;
        try
        {
            await RunAsync("deploy", async () =>
            {
                StatusKey = "InstallLocalWorking";
                IsDownloadPaused = false;
                await _diagnostics.RecordAsync("install", "deploy-local");
                using var operation = await Task.Run(_acquireOperation, cancellation.Token);
                var result = await _installLocal(path, cancellation.Token);
                if (result.Status is PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent
                    or PackageOperationStatus.NotInstalled or PackageOperationStatus.RegistrationPending)
                    SetRelease(new ChatGptReleaseStatus(result.Installed, null));
                var outcome = ReportDeployment(result);
                if (result.Status == PackageOperationStatus.RegistrationPending)
                    StatusKey = "PackageLocalPending";
                return outcome;
            }, cancellation.Token, refreshEnvironment: true);
        }
        finally
        {
            _localCancellation = null;
        }
    }

    private Task InstallAsync(CancellationToken cancellationToken) => RunAsync("deploy", async () =>
    {
        if (_release is not { Available: { } release } selected)
            return "failed";
        IsDownloadPaused = false;
        StatusKey = "InstallWorking";
        // Let in-flight callbacks finish before reporting the terminal result.
        var reportGate = new object();
        var reporting = true;
        var update = new Progress<DownloadProgress>(value =>
        {
            lock (reportGate)
            {
                if (!reporting || cancellationToken.IsCancellationRequested)
                    return;

                CanPauseDownload = value.Phase == PackageDownloadPhase.Transferring
                    && value.CanResume && value.ReceivedBytes > 0;
                // A property change handler can complete the operation reentrantly.
                if (reporting)
                    Transfer = value;
                if (reporting)
                    StatusKey = value.Phase switch
                    {
                        PackageDownloadPhase.Verifying => "InstallVerifying",
                        PackageDownloadPhase.Verified => "InstallDeploying",
                        _ => "InstallWorking"
                    };
            }
        });
        ChatGptInstallResult result;
        try
        {
            using var operation = await Task.Run(_acquireOperation, cancellationToken);
            var coordinator = await _createCoordinator(cancellationToken);
            result = await coordinator.InstallAsync(release, update, cancellationToken);
        }
        finally
        {
            lock (reportGate)
                reporting = false;
        }

        if (result.Status is PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent
            or PackageOperationStatus.NotInstalled)
            SetRelease(selected with { Installed = result.Installed });
        else if (result.Status == PackageOperationStatus.SourceChanged)
            SetRelease(selected with { Available = null });
        return ReportDeployment(result);
    }, cancellationToken, refreshEnvironment: true);

    private string ReportDeployment(ChatGptInstallResult result)
    {
        if (result.Status == PackageOperationStatus.Cancelled)
            return ReportStopped();
        StatusKey = result.VerificationFailure is { } failure
            && failure is not (PackageVerificationFailure.None or PackageVerificationFailure.Unverified)
            ? "PackageVerification" + failure : "Package" + result.Status;
        return result.DiagnosticOutcome();
    }

    internal Task ReportActionErrorAsync(string key, string activity)
    {
        if (!IsBusy)
        {
            NetworkError = null;
            StatusKey = key;
        }
        return _diagnostics.RecordAsync("install", activity);
    }

    private bool CanStop() =>
        IsBusy && _activeOperation.CanBeCanceled && !_activeOperation.IsCancellationRequested;

    private void Stop()
    {
        if (!CanStop())
            return;
        _pauseRequested = CanPauseDownload;
        StatusKey = _pauseRequested ? "InstallPausing" : "PackageCancelling";
        _localCancellation?.Cancel();
        CheckCommand.Cancel();
        InstallCommand.Cancel();
        ReinstallCommand.Cancel();
        StopCommand.NotifyCanExecuteChanged();
    }

    private string ReportStopped()
    {
        if (_pauseRequested)
            IsDownloadPaused = true;
        StatusKey = _pauseRequested ? "InstallPaused" : "PackageCancelled";
        return _pauseRequested ? "paused" : "cancelled";
    }

    private async Task RunAsync(string action, Func<Task<string>> operation, CancellationToken cancellationToken,
        bool refreshEnvironment = false)
    {
        if (IsBusy)
            return;
        _activeOperation = cancellationToken;
        _pauseRequested = false;
        IsBusy = true;
        NetworkError = null;
        Transfer = null;
        var elapsed = Stopwatch.StartNew();
        string outcome;
        NetworkFailure? networkError;
        try
        {
            await _diagnostics.RecordAsync("install", action + "-started");
            cancellationToken.ThrowIfCancellationRequested();
            outcome = await operation();
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                outcome = ReportStopped();
            else
            {
                if (action == "check" && _release is { } previous)
                    SetRelease(previous with { Available = null });
                StatusKey = "InstallTimeout";
                outcome = "timeout";
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or COMException or UnauthorizedAccessException)
        {
            if (action == "check" && _release is { } previous)
                SetRelease(previous with { Available = null });
            if (action is "check" or "deploy")
                NetworkError = NetworkFailure.From(error);
            (StatusKey, outcome) = error switch
            {
                UnauthorizedAccessException => ("PackageAccessDenied", "access-denied"),
                IOException { HResult: SharingViolation } => ("PackageBusy", "busy"),
                HttpRequestException or HttpIOException or EndOfStreamException =>
                    (action == "check" ? "InstallSourceUnreachable" : "InstallDownloadFailed", "source-unavailable"),
                InvalidDataException => (action == "check" ? "InstallSourceInvalid" : "InstallDataInvalid", "invalid-data"),
                _ when action == "check" => ("InstallLocalQueryFailed", "failed"),
                _ => ("PackageFailed", "failed")
            };
        }
        finally
        {
            _activeOperation = default;
            CanPauseDownload = false;
            try
            {
                if (refreshEnvironment && _readEnvironment is not null)
                {
                    StopCommand.NotifyCanExecuteChanged();
                    Environment = await _readEnvironment(CancellationToken.None);
                }
            }
            catch (Exception error) when (error is IOException or COMException or UnauthorizedAccessException or OperationCanceledException)
            {
                if (Environment is { } previous)
                    Environment = previous with { DiskSpace = null };
            }
            finally
            {
                networkError = NetworkError;
                IsBusy = false;
            }
        }
        await _diagnostics.RecordElapsedAsync("install", action + "-" + outcome, elapsed, networkError);
    }

    private void SetRelease(ChatGptReleaseStatus? release)
    {
        var revisionChanged = _release?.Available != release?.Available;
        _release = release;
        if (revisionChanged || release?.CanInstall != true)
            IsDownloadPaused = false;
        OnPropertyChanged(nameof(Installed));
        OnPropertyChanged(nameof(IsInstallationKnown));
        OnPropertyChanged(nameof(Available));
        OnPropertyChanged(nameof(AvailableBytes));
        OnPropertyChanged(nameof(IsInstalled));
        InstallCommand.NotifyCanExecuteChanged();
        ReinstallCommand.NotifyCanExecuteChanged();
    }
}
