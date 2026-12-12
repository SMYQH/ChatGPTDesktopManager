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
    IDiagnosticLog? diagnostics = null) : ObservableObject
{
    private bool _busy;
    private string _cacheDirectory = "";
    private bool _resume = true;
    private bool _keepPackage = true;
    private string _cacheMessage = "";
    private string _managerMessage = "";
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
                CacheMessage = "";
        }
    }

    public bool Resume
    {
        get => _resume;
        set
        {
            if (SetProperty(ref _resume, value))
                CacheMessage = "";
        }
    }

    public string CacheMessage { get => _cacheMessage; private set => SetProperty(ref _cacheMessage, value); }
    public string ManagerMessage { get => _managerMessage; private set => SetProperty(ref _managerMessage, value); }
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
                CacheMessage = "";
        }
    }

    public Task OpenCacheAsync() => RunAsync("settings", "cache-open", async () =>
    {
        var saved = await UpdateSettings.Store.ReadAsync(CancellationToken.None);
        var folder = LocalDownloadSettings.ValidateLocalDirectory(saved.Downloads.CacheDirectory);
        Directory.CreateDirectory(folder);
        using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }, () => CacheMessage = Strings.Get("SettingsOpenCacheFailed"));

    public Task LoadAsync() => RunAsync("settings", "cache-load", async () =>
    {
        var preferences = await UpdateSettings.Store.ReadAsync(CancellationToken.None);
        CacheDirectory = preferences.Downloads.CacheDirectory;
        Resume = preferences.Downloads.ResumeAfterRestart;
        KeepPackage = preferences.Downloads.KeepPackage;
    }, () => CacheMessage = Strings.Get("SettingsCacheFailed"));

    public Task ChooseCacheDirectoryAsync(Func<Task<string?>> chooseDirectory)
    {
        var outcome = "cancelled";
        return RunAsync("settings", "cache-browse", async () =>
        {
            if (await chooseDirectory() is { } path)
            {
                CacheDirectory = path;
                CacheMessage = "";
                outcome = "completed";
            }
        }, () => CacheMessage = Strings.Get("SettingsBrowseCacheFailed"), () => outcome);
    }

    public Task SaveAsync()
    {
        var draft = new DownloadPreferences(CacheDirectory, Resume, KeepPackage);
        bool IsCurrent() => CacheDirectory == draft.CacheDirectory && Resume == draft.ResumeAfterRestart
            && KeepPackage == draft.KeepPackage;

        return RunAsync("settings", "cache-save", async () =>
        {
            var cache = new LocalDownloadCacheManager(UpdateSettings.Store);
            await cache.SavePreferencesAsync(draft, CancellationToken.None);
            if (IsCurrent())
                CacheMessage = Strings.Get("SettingsSaved");
        }, () =>
        {
            if (IsCurrent())
                CacheMessage = Strings.Get("SettingsCacheFailed");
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
            ManagerMessage = "";
            var result = await manager.CheckAsync(CancellationToken.None);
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
                    ManagerMessage = Strings.Get("SettingsManagerUnverified");
                    outcome = "unverified";
                    return;
                }
                ManagerMessage = string.Format(CultureInfo.CurrentCulture, Strings.Get("SettingsManagerAvailable"),
                    DisplayVersion(release.Version), release.PackageSize / 1048576d);
                Release = release;
                ManagerPackageSha256 = release.PackageSha256;
            }
            else
                ManagerMessage = Strings.Get("SettingsManager" + result.Status);
        }, () => ManagerMessage = Strings.Get("SettingsManagerFailed"), () => outcome);
    }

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
            ManagerMessage = Strings.Get("SettingsManagerDownloading");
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
                ManagerMessage = string.Format(CultureInfo.CurrentCulture,
                    Strings.Get(ManagerDeployment.InstalledExecutable is null ? "SettingsManagerPortable" : "SettingsManagerReady"),
                    DisplayVersion(release.Version));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                outcome = "cancelled";
                ManagerMessage = Strings.Get("SettingsManagerCancelled");
            }
            catch (InvalidDataException)
            {
                outcome = "invalid";
                ManagerMessage = Strings.Get("SettingsManagerUnverified");
            }
            finally
            {
                _download = null;
                OnPropertyChanged(nameof(IsDownloading));
            }
        }, () => ManagerMessage = Strings.Get("SettingsManagerDownloadFailed"), () => outcome);
    }

    public async Task<bool> LaunchManagerAsync(Func<VerifiedManagerInstaller, Task<bool>> launch)
    {
        var started = false;
        if (_prepared is not { } prepared)
            return false;
        await RunAsync("updates", "manager-install", async () =>
        {
            ManagerMessage = Strings.Get("SettingsManagerStarting");
            started = await launch(prepared);
            ManagerMessage = Strings.Get(started ? "SettingsManagerStarted" : "SettingsManagerNotStarted");
            if (started)
            {
                DiscardDownload();
                Release = null;
                ManagerPackageSha256 = null;
            }
        }, () => ManagerMessage = Strings.Get("SettingsManagerNotStarted"), () => started ? "launched" : "cancelled");
        return started;
    }

    private static string DisplayVersion(Version version) =>
        version.Revision == 0 ? version.ToString(3) : version.ToString();

    private async Task RunAsync(string feature, string activity, Func<Task> operation, Action onFailure,
        Func<string>? successOutcome = null)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        var elapsed = Stopwatch.StartNew();
        var outcome = "completed";
        try
        {
            await diagnostics.RecordAsync(feature, activity + "-started");
            await operation();
            outcome = successOutcome?.Invoke() ?? "completed";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or HttpRequestException or JsonException or COMException or OperationCanceledException
            or KeyNotFoundException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            onFailure();
            outcome = "failed";
        }
        finally
        {
            IsBusy = false;
        }
        await diagnostics.RecordElapsedAsync(feature, activity + "-" + outcome, elapsed);
    }
}
