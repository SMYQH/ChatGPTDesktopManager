using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class SettingsViewModel(ManagerUpdateCoordinator manager, ManagerInstaller installer,
    IDiagnosticLog? diagnostics = null, LocalDownloadSettings? settings = null, Action<string>? openFolder = null) : ObservableObject
{
    private readonly LocalDownloadSettings _settings = settings ?? UpdateSettings.Store;
    private DownloadPreferences? _saved;
    private bool _busy;
    private string _cacheDirectory = "";
    private bool _resume = true;
    private bool _keepPackage = true;
    private string? _cacheStatusKey;
    private string? _managerStatusKey;
    private bool _hasChanges;
    private CancellationTokenSource? _check;
    private ManagerRelease? _release;
    private VerifiedManagerInstaller? _prepared;
    private CancellationTokenSource? _download;
    private int _percent;
    private string? _managerPackageSha256;

    public string InstalledVersionText => string.Format(CultureInfo.CurrentCulture,
        Strings.Get("SettingsInstalledVersion"), DisplayVersion(manager.InstalledVersion));
    public string CacheDirectory
    {
        get => _cacheDirectory;
        set
        {
            if (SetProperty(ref _cacheDirectory, value))
                UpdateDraft();
        }
    }

    public bool Resume
    {
        get => _resume;
        set
        {
            if (SetProperty(ref _resume, value))
                UpdateDraft();
        }
    }

    public string? CacheStatusKey { get => _cacheStatusKey; private set => SetProperty(ref _cacheStatusKey, value); }
    public bool HasChanges { get => _hasChanges; private set => SetProperty(ref _hasChanges, value); }
    public bool HasLoadedDownloads => _saved is not null;
    public bool CanRevert => HasLoadedDownloads && HasChanges;
    public string? ManagerStatusKey { get => _managerStatusKey; private set => SetProperty(ref _managerStatusKey, value); }
    public NetworkFailure? NetworkError { get; private set; }
    public bool IsChecking => _check is not null;
    public ManagerRelease? Release { get => _release; private set => SetProperty(ref _release, value); }
    public bool ReadyToInstall => _prepared is not null;
    public bool IsDownloading => _download is not null;
    public int Percent { get => _percent; private set => SetProperty(ref _percent, value); }
    public string? ManagerPackageSha256 { get => _managerPackageSha256; private set => SetProperty(ref _managerPackageSha256, value); }
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }

    public bool KeepPackage
    {
        get => _keepPackage;
        set
        {
            if (SetProperty(ref _keepPackage, value))
                UpdateDraft();
        }
    }

    private void UpdateDraft()
    {
        CacheStatusKey = null;
        HasChanges = _saved is null || CacheDirectory != _saved.CacheDirectory || Resume != _saved.ResumeAfterRestart
            || KeepPackage != _saved.KeepPackage;
    }

    public void Revert()
    {
        if (_saved is null)
            return;
        CacheDirectory = _saved.CacheDirectory;
        Resume = _saved.ResumeAfterRestart;
        KeepPackage = _saved.KeepPackage;
        UpdateDraft();
    }

    public Task OpenCacheAsync() => RunAsync("settings", "cache-open", () => Task.Run(async () =>
    {
        var saved = await _settings.ReadAsync(CancellationToken.None).ConfigureAwait(false);
        var folder = LocalDownloadSettings.ValidateLocalDirectory(saved.Downloads.CacheDirectory);
        Directory.CreateDirectory(folder);
        (openFolder ?? ShowFolder)(folder);
    }), _ => ("SettingsOpenCacheFailed", "failed"));

    private static void ShowFolder(string folder)
    {
        using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    public Task LoadAsync() => RunAsync("settings", "cache-load", async () =>
    {
        var preferences = await Task.Run(() => _settings.ReadAsync(CancellationToken.None));
        _saved = preferences.Downloads;
        Revert();
    }, _ => ("SettingsCacheLoadFailed", "failed"));

    public Task ChooseCacheDirectoryAsync(Func<Task<string?>> chooseDirectory)
    {
        var outcome = "cancelled";
        return RunAsync("settings", "cache-browse", async () =>
        {
            if (await chooseDirectory() is { } path)
            {
                CacheDirectory = path;
                outcome = "completed";
            }
        }, _ => ("SettingsBrowseCacheFailed", "failed"), () => outcome);
    }

    public Task SaveAsync()
    {
        var draft = new DownloadPreferences(CacheDirectory, Resume, KeepPackage);
        bool IsCurrent() => CacheDirectory == draft.CacheDirectory && Resume == draft.ResumeAfterRestart
            && KeepPackage == draft.KeepPackage;

        return RunAsync("settings", "cache-save", async () =>
        {
            CacheStatusKey = "SettingsSaving";
            var cache = new LocalDownloadCacheManager(_settings);
            _saved = await cache.SavePreferencesAsync(draft, CancellationToken.None);
            if (IsCurrent())
            {
                Revert();
                CacheStatusKey = "SettingsSaved";
            }
            else
                UpdateDraft();
        }, error => error switch
        {
            _ when !IsCurrent() => (null, "failed"),
            ArgumentException or NotSupportedException => ("SettingsCacheInvalid", "invalid"),
            UnauthorizedAccessException => ("SettingsCacheAccessDenied", "access-denied"),
            IOException { HResult: unchecked((int)0x80070020) } => ("SettingsCacheBusy", "busy"),
            _ => ("SettingsCacheFailed", "failed")
        });
    }

    public Task CheckManagerAsync()
    {
        var outcome = "unavailable";
        return RunAsync("updates", "manager-check", async () =>
        {
            DiscardDownload();
            Release = null;
            ManagerPackageSha256 = null;
            using var cancel = new CancellationTokenSource();
            _check = cancel;
            OnPropertyChanged(nameof(IsChecking));
            ManagerStatusKey = "SettingsManagerChecking";
            try
            {
                var result = await manager.CheckAsync(cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                outcome = result.Status switch
                {
                    ManagerUpdateStatus.Available => "available",
                    ManagerUpdateStatus.Current => "current",
                    _ => "unavailable"
                };
                if (result.Status == ManagerUpdateStatus.Available && result.Release is { } release)
                {
                    if (!ManagerInstaller.CanDownload(release, manager.InstalledVersion))
                    {
                        ManagerStatusKey = "SettingsManagerUnverified";
                        outcome = "unverified";
                        return;
                    }
                    Release = release;
                    ManagerPackageSha256 = release.PackageSha256;
                }
                ManagerStatusKey = "SettingsManager" + result.Status;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                outcome = "cancelled";
                ManagerStatusKey = "SettingsManagerCheckCancelled";
            }
            finally
            {
                _check = null;
                OnPropertyChanged(nameof(IsChecking));
            }
        }, error => error switch
        {
            OperationCanceledException => ("SettingsManagerTimeout", "timeout"),
            JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException =>
                ("SettingsManagerInvalidResponse", "invalid-metadata"),
            _ => ("SettingsManagerFailed", "failed")
        }, () => outcome);
    }

    public void CancelCheck() => _check?.Cancel();

    public void CancelDownload() => _download?.Cancel();

    public void DiscardDownload()
    {
        CancelDownload();
        _prepared?.Dispose();
        _prepared = null;
        OnPropertyChanged(nameof(ReadyToInstall));
    }

    public Task DownloadManagerAsync()
    {
        if (Release is not { } release || ReadyToInstall)
            return Task.CompletedTask;
        var outcome = "verified";
        return RunAsync("updates", "manager-download", async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
            using var cancel = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancel.Token);
            _download = cancel;
            Percent = 0;
            OnPropertyChanged(nameof(IsDownloading));
            ManagerStatusKey = "SettingsManagerDownloading";
            var progress = new Progress<int>(value =>
            {
                if (_download == cancel)
                    Percent = value;
            });
            try
            {
                _prepared = await Task.Run(() => installer.DownloadAsync(release, manager.InstalledVersion,
                    progress, linked.Token));
                if (cancel.IsCancellationRequested)
                {
                    DiscardDownload();
                    cancel.Token.ThrowIfCancellationRequested();
                }
                OnPropertyChanged(nameof(ReadyToInstall));
                ManagerStatusKey = ManagerDeployment.InstalledExecutable is null ? "SettingsManagerPortable" : "SettingsManagerReady";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                outcome = "cancelled";
                ManagerStatusKey = "SettingsManagerCancelled";
            }
            catch (InvalidDataException)
            {
                outcome = "invalid";
                ManagerStatusKey = "SettingsManagerUnverified";
            }
            finally
            {
                _download = null;
                OnPropertyChanged(nameof(IsDownloading));
            }
        }, error => error switch
        {
            OperationCanceledException => ("SettingsManagerTimeout", "timeout"),
            UnauthorizedAccessException => ("SettingsManagerAccessDenied", "access-denied"),
            _ => ("SettingsManagerDownloadFailed", "failed")
        }, () => outcome);
    }

    public async Task<bool> LaunchManagerAsync(Func<VerifiedManagerInstaller, Task<bool>> launch)
    {
        var started = false;
        if (_prepared is not { } prepared)
            return false;
        await RunAsync("updates", "manager-install", async () =>
        {
            ManagerStatusKey = "SettingsManagerStarting";
            started = await launch(prepared);
            ManagerStatusKey = started ? "SettingsManagerStarted" : "SettingsManagerNotStarted";
            if (started)
            {
                DiscardDownload();
                Release = null;
                ManagerPackageSha256 = null;
            }
        }, _ => ("SettingsManagerNotStarted", "failed"), () => started ? "launched" : "cancelled");
        return started;
    }

    public string ManagerMessage
    {
        get
        {
            if (ManagerStatusKey is not { } key)
                return "";
            if (NetworkError is { } error)
                return NetworkErrorText.Describe(key == "SettingsManagerFailed"
                    ? "SettingsManagerCheckError" : "SettingsManagerDownloadError", error);
            var message = Strings.Get(key);
            return Release is { } release
                ? string.Format(CultureInfo.CurrentCulture, message, DisplayVersion(release.Version), release.PackageSize / 1048576d)
                : message;
        }
    }

    private static string DisplayVersion(Version version) =>
        version.Revision == 0 ? version.ToString(3) : version.ToString();

    private async Task RunAsync(string feature, string activity, Func<Task> operation,
        Func<Exception, (string? Key, string Outcome)> failure, Func<string>? successOutcome = null)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        if (feature == "updates")
            NetworkError = null;
        var elapsed = Stopwatch.StartNew();
        var outcome = "completed";
        NetworkFailure? networkError = null;
        try
        {
            await diagnostics.RecordAsync(feature, activity + "-started");
            await operation();
            outcome = successOutcome?.Invoke() ?? "completed";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or HttpRequestException or JsonException or COMException or OperationCanceledException
            or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception
            or InvalidDataException or NotSupportedException)
        {
            if (activity is "manager-check" or "manager-download")
                NetworkError = networkError = NetworkFailure.From(error);
            var result = failure(error);
            outcome = result.Outcome;
            if (feature == "updates")
                ManagerStatusKey = result.Key;
            else
                CacheStatusKey = result.Key;
        }
        finally
        {
            IsBusy = false;
        }
        await diagnostics.RecordElapsedAsync(feature, activity + "-" + outcome, elapsed, networkError);
    }
}
