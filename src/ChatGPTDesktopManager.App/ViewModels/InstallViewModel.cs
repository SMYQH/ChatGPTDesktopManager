using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using ChatGPTDesktopManager.Windows.Packages;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class InstallViewModel : ObservableObject
{
    private readonly WindowsPackageServices _packages;
    private readonly LocalDownloadSettings _settings;
    private readonly UninstallChatGpt _uninstall;
    private ChatGptReleaseStatus? _release;
    private bool _busy;
    private double _percent;
    private string _statusKey = "InstallReady";

    public InstallViewModel(WindowsPackageServices packages, LocalDownloadSettings settings)
    {
        _packages = packages;
        _settings = settings;
        _uninstall = packages.CreateUninstall();
        CheckCommand = new AsyncRelayCommand(CheckAsync, () => !IsBusy);
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => !IsBusy && _release?.CanInstall == true);
        CancelCommand = new RelayCommand(() =>
        {
            CheckCommand.Cancel();
            InstallCommand.Cancel();
        }, () => IsBusy);
    }

    public IAsyncRelayCommand CheckCommand { get; }
    public IAsyncRelayCommand InstallCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public string? Installed => _release?.Installed?.ToString();
    public string? Available => _release?.Available?.Version.ToString();
    public bool IsInstalled => _release?.Installed is not null;

    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value))
                return;
            CheckCommand.NotifyCanExecuteChanged();
            InstallCommand.NotifyCanExecuteChanged();
            CancelCommand.NotifyCanExecuteChanged();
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

    public async Task UninstallAsync(bool removeData, bool confirmed)
    {
        if (IsBusy || !IsInstalled)
            return;

        await RunAsync(async () =>
        {
            using var operation = await Task.Run(_settings.AcquirePackageOperation);
            var result = await _uninstall.ExecuteAsync(removeData, confirmed, CancellationToken.None);
            if (result == PackageOperationStatus.Completed)
                SetRelease(_release is null ? null : _release with { Installed = null });
            StatusKey = "Package" + result;
        }, CancellationToken.None);
    }

    private Task CheckAsync(CancellationToken cancellationToken) => RunAsync(async () =>
    {
        StatusKey = "InstallChecking";
        var coordinator = await CreateCoordinatorAsync(cancellationToken);
        SetRelease(await coordinator.CheckAsync(cancellationToken));
        StatusKey = _release?.CanInstall == true ? "InstallAvailable"
            : _release?.Available is null ? "InstallNoRelease" : "PackageAlreadyCurrent";
    }, cancellationToken);

    private Task InstallAsync(CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (_release?.Available is not { } release)
            return;
        StatusKey = "InstallWorking";
        Percent = 0;
        var update = new Progress<ChatGPTDesktopManager.Core.Packages.DownloadProgress>(value =>
            Percent = value.TotalBytes is > 0 ? 100d * value.ReceivedBytes / value.TotalBytes.Value : 0);
        using var operation = await Task.Run(_settings.AcquirePackageOperation, cancellationToken);
        var coordinator = await CreateCoordinatorAsync(cancellationToken);
        var result = await coordinator.InstallAsync(release, update, cancellationToken);
        if (result is PackageOperationStatus.Completed or PackageOperationStatus.AlreadyCurrent)
            SetRelease(_release with { Installed = release.Version });
        StatusKey = "Package" + result;
    }, cancellationToken);

    private async Task<ChatGptUpdateCoordinator> CreateCoordinatorAsync(CancellationToken cancellationToken)
    {
        var settings = await _settings.ReadAsync(cancellationToken);
        return _packages.CreateCoordinator(settings.Downloads.CacheDirectory, settings.Downloads.ResumeAfterRestart);
    }

    private async Task RunAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            StatusKey = cancellationToken.IsCancellationRequested ? "PackageCancelled" : "InstallTimeout";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or COMException or UnauthorizedAccessException)
        {
            StatusKey = "PackageFailed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetRelease(ChatGptReleaseStatus? release)
    {
        _release = release;
        OnPropertyChanged(nameof(Installed));
        OnPropertyChanged(nameof(Available));
        OnPropertyChanged(nameof(IsInstalled));
        InstallCommand.NotifyCanExecuteChanged();
    }
}
