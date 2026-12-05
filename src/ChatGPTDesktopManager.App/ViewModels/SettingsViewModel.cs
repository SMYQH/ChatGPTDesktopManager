using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class SettingsViewModel(ManagerUpdateCoordinator manager, IDiagnosticLog? diagnostics = null) : ObservableObject
{
    private bool _busy;
    private string _cacheDirectory = "";
    private bool _resume = true;
    private string _cacheMessage = "";
    private string _managerMessage = "";
    private Uri? _release;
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
    public Uri? Release { get => _release; private set => SetProperty(ref _release, value); }
    public string? ManagerPackageSha256 { get => _managerPackageSha256; private set => SetProperty(ref _managerPackageSha256, value); }
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }

    public Task LoadAsync() => RunAsync(async () =>
    {
        var preferences = await UpdateSettings.Store.ReadAsync(CancellationToken.None);
        CacheDirectory = preferences.Downloads.CacheDirectory;
        Resume = preferences.Downloads.ResumeAfterRestart;
    }, () => CacheMessage = Strings.Get("SettingsCacheFailed"));

    public Task ChooseCacheDirectoryAsync(Func<Task<string?>> chooseDirectory) => RunAsync(async () =>
    {
        if (await chooseDirectory() is { } path)
        {
            CacheDirectory = path;
            CacheMessage = "";
        }
    }, () => CacheMessage = Strings.Get("SettingsBrowseCacheFailed"));

    public Task SaveAsync()
    {
        var draft = new DownloadPreferences(CacheDirectory, Resume);
        bool IsCurrent() => CacheDirectory == draft.CacheDirectory && Resume == draft.ResumeAfterRestart;

        return RunAsync(async () =>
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

    public Task CheckManagerAsync() => RunAsync(async () =>
    {
        Release = null;
        ManagerPackageSha256 = null;
        ManagerMessage = "";
        var result = await manager.CheckAsync(CancellationToken.None);
        if (result.Status == ManagerUpdateStatus.Available && result.Release is { } release)
        {
            ManagerMessage = string.Format(CultureInfo.CurrentCulture, Strings.Get("SettingsManagerAvailable"),
                DisplayVersion(release.Version), release.PackageFileName);
            Release = release.ReleasePage;
            ManagerPackageSha256 = release.PackageSha256;
        }
        else
            ManagerMessage = Strings.Get("SettingsManager" + result.Status);
    }, () => ManagerMessage = Strings.Get("SettingsManagerFailed"), recordManagerCheck: true);

    private static string DisplayVersion(Version version) =>
        version.Revision == 0 ? version.ToString(3) : version.ToString();

    private async Task RunAsync(Func<Task> operation, Action onFailure, bool recordManagerCheck = false)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        var outcome = "completed";
        try
        {
            await operation();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or HttpRequestException or JsonException or COMException or OperationCanceledException
            or KeyNotFoundException or InvalidOperationException)
        {
            onFailure();
            outcome = "failed";
        }
        finally
        {
            IsBusy = false;
        }
        if (recordManagerCheck)
            await AppActivityLog.RecordAsync(diagnostics, "updates", "manager-check-" + outcome);
    }
}
