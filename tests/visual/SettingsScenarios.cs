using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class ShellPage
{
    // The shared screenshots must never include the checkout location, machine policy or local activity.
    private async Task PrepareDisplayPagesAsync()
    {
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N")));
        var store = new LocalDownloadSettings(directory.FullName);
        var displayOnly = Path.Combine(Path.GetPathRoot(directory.FullName)!, "Example", "Downloads");
        await store.WriteAsync(new UserUpdatePreferences(new DownloadPreferences(displayOnly)), CancellationToken.None);
        var model = new SettingsViewModel(new ManagerUpdateCoordinator(new TestRelease(), ManagerDeployment.Version),
            new ManagerInstaller(directory.FullName), settings: store,
            openFolder: _ => throw new InvalidDataException("Unexpected directory launch."));
        _pages[ShellSection.Settings] = new SettingsPage(model, _ => throw new InvalidDataException("Unexpected update."),
            () => throw new InvalidDataException("Unexpected exit."), new LanguageSettings(directory.FullName),
            () => throw new InvalidDataException("Unexpected picker."));
        var log = new TestActivity();
        _pages[ShellSection.Diagnostics] = new DiagnosticsPage(new DiagnosticsViewModel(log, log, _ => Task.FromResult<Version?>(null)));
    }

    private async Task CheckSettingsAsync(ControlActions input, string data, Action<string> observe)
    {
        var directory = Directory.CreateDirectory(Path.Combine(data, "settings")).FullName;
        var store = new LocalDownloadSettings(directory);
        var cache = Path.Combine(directory, "cache");
        string? opened = null;
        var languages = new LanguageSettings(directory);
        var source = new TestRelease();
        using var client = new HttpClient(source);
        var installer = new ManagerInstaller(directory, client, (_, version) => version == TestRelease.Next);
        var viewModel = new SettingsViewModel(new ManagerUpdateCoordinator(source, new Version(1, 0, 0)), installer,
            settings: store, openFolder: folder => opened = folder);
        var launches = 0;
        var settings = new SettingsPage(viewModel, _ => Task.FromResult(++launches > 1),
            () => throw new InvalidDataException("Unexpected window close."), languages, () => Task.FromResult<string?>(cache));
        _pages[ShellSection.Settings] = settings;

        // A sharing violation exercises the real retry path in this fixture's private settings directory.
        using (var locked = new FileStream(Path.Combine(directory, "updates.json"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None))
        {
            await NavigateAsync(input, ShellSection.Settings);
            await UntilAsync(() => !viewModel.IsBusy && viewModel.CacheStatusKey == "SettingsCacheLoadFailed",
                "Missing download settings retry.");
            observe("SettingsRetry");
        }
        await settings.CheckSettingsActionsAsync(input, cache, languages, () => opened, source, observe);
        Require(launches == 2 && (await store.ReadAsync(CancellationToken.None)).Downloads.CacheDirectory == cache,
            "Settings persistence or update handoff failed.");
    }
}

internal sealed class TestRelease : HttpMessageHandler, IManagerReleaseCatalog
{
    private static readonly byte[] InertBytes = "test-only, no executable content"u8.ToArray();
    internal static readonly Version Next = new(2, 0, 0);
    private int _checks;
    internal int Transfers { get; private set; }

    public async Task<ManagerRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        if (++_checks == 1)
            await Task.Delay(Timeout.Infinite, cancellationToken);
        return new(Next, new Uri(GitHubManagerReleaseCatalog.Releases + "tag/v" + Next), "Setup.exe",
            Convert.ToHexString(SHA256.HashData(InertBytes)), InertBytes.Length);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Require(request.RequestUri?.AbsolutePath.EndsWith("/Setup.exe", StringComparison.Ordinal) == true,
            "Unexpected update request.");
        if (++Transfers == 1)
            await Task.Delay(Timeout.Infinite, cancellationToken);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InertBytes) };
    }
}

public sealed partial class SettingsPage
{
    internal async Task CheckSettingsActionsAsync(ControlActions input, string cache, LanguageSettings languages,
        Func<string?> opened, TestRelease source, Action<string> observe)
    {
        await input.ClickAsync(RetryDownloads, "RetrySettings", () => !ViewModel.IsBusy &&
            ViewModel.HasLoadedDownloads && RetryDownloads.Visibility == Visibility.Collapsed);
        var previous = ViewModel.CacheDirectory;
        await input.ToggleAsync(ResumeDownloads, "DisableResume", () => !ViewModel.Resume && ViewModel.HasChanges);
        await input.ToggleAsync(KeepPackage, "DisableKeep", () => !ViewModel.KeepPackage);
        await input.SetTextAsync(CacheDirectoryInput, "draft", () => ViewModel.CacheDirectory == "draft");
        Require(CacheDirectoryInput.Focus(FocusState.Programmatic), "Unable to focus the private cache editor.");
        var clear = Children(CacheDirectoryInput).OfType<Button>().Single(b => b.Name == "DeleteButton");
        await input.ClickAsync(clear, "ClearDraft", () => ViewModel.CacheDirectory.Length == 0, "CacheDirectoryInput.DeleteButton");
        await input.SetTextAsync(CacheDirectoryInput, "relative", () => ViewModel.CacheDirectory == "relative");
        await input.ClickAsync(SaveButton, "RejectRelativePath", () => ViewModel.CacheStatusKey == "SettingsCacheInvalid"
            && !ViewModel.IsBusy && ViewModel.CanRevert);
        await input.ClickAsync(UndoButton, "UndoDraft", () => !ViewModel.HasChanges && ViewModel.Resume
            && ViewModel.KeepPackage && ViewModel.CacheDirectory == previous);
        await input.ClickAsync(BrowseCacheFolder, "ChooseFolder", () => !ViewModel.IsBusy && ViewModel.CacheDirectory == cache);
        await input.ClickAsync(SaveButton, "SaveFolder", () => !ViewModel.IsBusy && !ViewModel.HasChanges &&
            ViewModel.CacheStatusKey == "SettingsSaved");
        await input.ClickAsync(OpenCacheButton, "OpenSavedFolder", () => opened() == cache && !ViewModel.IsBusy);
        foreach (var (index, value) in new[] { (1, "en-US"), (2, "zh-Hans"), (0, "") })
            await input.ChooseAsync(LanguageChoice, index, "Language-" + index, () => LanguageChoice.IsEnabled &&
                languages.Read() == value && LanguageStatus.Text == Strings.Get("SettingsLanguageRestart"));

        await input.ClickAsync(CheckButton, "CheckManager", () => ViewModel.IsChecking && ManagerProgress.IsIndeterminate);
        observe("ManagerChecking");
        await input.ClickAsync(CheckButton, "CancelManagerCheck", () => !ViewModel.IsBusy &&
            ViewModel.ManagerStatusKey == "SettingsManagerCheckCancelled");
        await input.ClickAsync(CheckButton, "ManagerOffer", () => !ViewModel.IsBusy && ViewModel.Release is not null &&
            ManagerDigest.Text.Length == 64 && ManagerDigest.IsReadOnly && ManagerDigest.Visibility == Visibility.Visible);
        observe("ManagerOffer");
        await input.ClickAsync(ManagerAction, "StartDownload", () => ViewModel.IsDownloading && source.Transfers == 1);
        await input.ClickAsync(ManagerAction, "CancelDownload", () => !ViewModel.IsBusy &&
            ViewModel.ManagerStatusKey == "SettingsManagerCancelled" && !ViewModel.ReadyToInstall);
        await input.ClickAsync(ManagerAction, "VerifyDownload", () => !ViewModel.IsBusy && ViewModel.ReadyToInstall &&
            ViewModel.ManagerStatusKey == "SettingsManagerPortable");
        await input.ClickAsync(ManagerAction, "DeclinedHandoff", () => !ViewModel.IsBusy && ViewModel.ReadyToInstall &&
            ViewModel.ManagerStatusKey == "SettingsManagerNotStarted");
        await input.ClickAsync(ManagerAction, "AcceptedHandoff", () => !ViewModel.IsBusy && !ViewModel.ReadyToInstall &&
            ViewModel.ManagerStatusKey == "SettingsManagerStarted" && ManagerAction.Visibility == Visibility.Collapsed);
    }
}
