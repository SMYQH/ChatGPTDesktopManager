using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Packages;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class InstallViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<ChatGptUpdateCoordinator>> _createCoordinator;
    private readonly Func<IDisposable> _acquireOperation;
    private readonly UninstallChatGpt _uninstall;
    private readonly Func<CancellationToken, Task<PackageEnvironment>>? _readEnvironment;
    private ChatGptReleaseStatus? _release;
    private PackageEnvironment? _environment;
    private CancellationToken _activeOperation;
    private bool _busy;
    private bool _canPauseDownload;
    private bool _isDownloadPaused;
    private bool _pauseRequested;
    private double _percent;
    private string _statusKey = "InstallReady";

    public InstallViewModel(Func<CancellationToken, Task<ChatGptUpdateCoordinator>> createCoordinator,
        Func<IDisposable> acquireOperation, UninstallChatGpt uninstall,
        Func<CancellationToken, Task<PackageEnvironment>>? readEnvironment = null)
    {
        _createCoordinator = createCoordinator;
        _acquireOperation = acquireOperation;
        _uninstall = uninstall;
        _readEnvironment = readEnvironment;
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !IsBusy);
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => !IsBusy && _release?.CanInstall == true);
        StopCommand = new RelayCommand(Stop, CanStop);
    }

    public IAsyncRelayCommand CheckCommand { get; }
    public IAsyncRelayCommand InstallCommand { get; }
    public IRelayCommand StopCommand { get; }
    public string? Installed => _release?.Installed?.ToString();
    public bool IsInstallationKnown => _release is not null;
    public string? Available => _release?.Available?.Version.ToString();
    public bool IsInstalled => _release?.Installed is not null;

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
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    public double Percent
    {
        get => _percent;
        private set => SetProperty(ref _percent, value);
    }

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

    public async Task UninstallAsync(bool removeData, bool confirmed)
    {
        if (IsBusy || !IsInstalled)
            return;

        await RunAsync(async () =>
        {
            using var operation = await Task.Run(_acquireOperation);
            var result = await _uninstall.ExecuteAsync(removeData, confirmed, CancellationToken.None);
            if (result == PackageOperationStatus.Completed)
                SetRelease(_release is null ? null : _release with { Installed = null });
            StatusKey = "Package" + result;
        }, CancellationToken.None);
    }

    private Task CheckAsync(CancellationToken cancellationToken) => RunAsync(async () =>
    {
        StatusKey = "InstallChecking";
        if (_readEnvironment is not null)
        {
            var environment = await _readEnvironment(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Environment = environment;
            if (!environment.WindowsSupported || environment.Architecture is null)
            {
                SetRelease(null);
                StatusKey = environment.WindowsSupported
                    ? "InstallArchitectureUnsupported" : "InstallWindowsVersionUnsupported";
                return;
            }
        }

        var coordinator = await _createCoordinator(cancellationToken);
        var release = await coordinator.CheckAsync(cancellationToken);
        SetRelease(release);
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
    }, cancellationToken);

    private Task InstallAsync(CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (_release?.Available is not { } release)
            return;
        IsDownloadPaused = false;
        StatusKey = "InstallWorking";
        Percent = 0;
        var update = new Progress<DownloadProgress>(value =>
        {
            if (_activeOperation != cancellationToken || cancellationToken.IsCancellationRequested)
                return;

            CanPauseDownload = value.CanResume && value.ReceivedBytes > 0;
            Percent = value.TotalBytes is > 0 ? 100d * value.ReceivedBytes / value.TotalBytes.Value : 0;
        });
        using var operation = await Task.Run(_acquireOperation, cancellationToken);
        var coordinator = await _createCoordinator(cancellationToken);
        var result = await coordinator.InstallAsync(release, update, cancellationToken);
        if (result is PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent)
            SetRelease(_release with { Installed = release.Version });
        if (result == PackageOperationStatus.Cancelled)
            ReportStopped();
        else
            StatusKey = "Package" + result;
    }, cancellationToken);

    private bool CanStop() =>
        IsBusy && _activeOperation.CanBeCanceled && !_activeOperation.IsCancellationRequested;

    private void Stop()
    {
        if (!CanStop())
            return;
        _pauseRequested = CanPauseDownload;
        CheckCommand.Cancel();
        InstallCommand.Cancel();
        StopCommand.NotifyCanExecuteChanged();
    }

    private void ReportStopped()
    {
        if (_pauseRequested)
            IsDownloadPaused = true;
        StatusKey = _pauseRequested ? "InstallPaused" : "PackageCancelled";
    }

    private async Task RunAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;
        _activeOperation = cancellationToken;
        _pauseRequested = false;
        IsBusy = true;
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                ReportStopped();
            else
                StatusKey = "InstallTimeout";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or COMException or UnauthorizedAccessException)
        {
            StatusKey = "PackageFailed";
        }
        finally
        {
            _activeOperation = default;
            CanPauseDownload = false;
            IsBusy = false;
        }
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
        OnPropertyChanged(nameof(IsInstalled));
        InstallCommand.NotifyCanExecuteChanged();
    }
}
