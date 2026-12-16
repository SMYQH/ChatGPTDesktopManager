using System.Globalization;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly Func<Task<string?>> _chooseFolder;
    private readonly Func<VerifiedManagerInstaller, Task<bool>> _launch;
    private readonly Action _closeAfterUpdate;
    private bool _loadedOnce;

    public SettingsPage(SettingsViewModel viewModel, WindowId windowId,
        Func<VerifiedManagerInstaller, Task<bool>> launch, Action closeAfterUpdate)
        : this(viewModel, launch, closeAfterUpdate, new LanguageSettings(ManagerDeployment.DataDirectory),
            async () => (await new FolderPicker(windowId).PickSingleFolderAsync())?.Path) { }

    internal SettingsPage(SettingsViewModel viewModel, Func<VerifiedManagerInstaller, Task<bool>> launch,
        Action closeAfterUpdate, LanguageSettings languages, Func<Task<string?>> chooseFolder)
    {
        ViewModel = viewModel;
        _launch = launch;
        _closeAfterUpdate = closeAfterUpdate;
        _chooseFolder = chooseFolder;
        InitializeComponent();
        LiveRegion.WatchText(CacheStatus);
        LiveRegion.WatchText(ManagerStatus);
        LiveRegion.WatchText(LanguageStatus);
        LanguageChoice.SelectedIndex = languages.Read() switch { "en-US" => 1, "zh-Hans" => 2, _ => 0 };
        var savedLanguage = LanguageChoice.SelectedIndex;
        LanguageChoice.SelectionChanged += async (_, _) =>
        {
            if (LanguageChoice.SelectedIndex == savedLanguage)
                return;
            LanguageChoice.IsEnabled = false;
            try
            {
                var language = LanguageChoice.SelectedIndex switch { 1 => "en-US", 2 => "zh-Hans", _ => "" };
                await Task.Run(() => languages.Save(language));
                savedLanguage = LanguageChoice.SelectedIndex;
                ShowStatus(LanguageStatus, Strings.Get("SettingsLanguageRestart"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LanguageChoice.SelectedIndex = savedLanguage;
                ShowStatus(LanguageStatus, Strings.Get("SettingsLanguageFailed"));
            }
            finally
            {
                LanguageChoice.IsEnabled = true;
            }
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(SettingsViewModel.IsBusy):
                    UpdateCacheControls();
                    UpdateManagerControls();
                    break;
                case nameof(SettingsViewModel.HasChanges):
                case nameof(SettingsViewModel.CacheStatusKey):
                    UpdateCacheControls();
                    break;
                case nameof(SettingsViewModel.ManagerStatusKey):
                    ShowStatus(ManagerStatus, ViewModel.ManagerMessage);
                    break;
                case nameof(SettingsViewModel.Percent):
                    UpdateDownloadProgress();
                    break;
                case nameof(SettingsViewModel.Release):
                case nameof(SettingsViewModel.IsChecking):
                case nameof(SettingsViewModel.IsDownloading):
                case nameof(SettingsViewModel.ReadyToInstall):
                case nameof(SettingsViewModel.ManagerPackageSha256):
                    UpdateManagerControls();
                    break;
            }
        };
        Loaded += OnLoaded;
    }

    public SettingsViewModel ViewModel { get; }

    private void UpdateCacheControls()
    {
        var editable = !ViewModel.IsBusy && ViewModel.HasLoadedDownloads;
        RetryDownloads.Visibility = ViewModel.CacheStatusKey == "SettingsCacheLoadFailed"
            ? Visibility.Visible : Visibility.Collapsed;
        RetryDownloads.IsEnabled = !ViewModel.IsBusy;
        CacheDirectoryInput.IsEnabled = ResumeDownloads.IsEnabled = KeepPackage.IsEnabled = editable;
        OpenCacheButton.IsEnabled = BrowseCacheFolder.IsEnabled = editable;
        SaveButton.IsEnabled = editable && ViewModel.HasChanges;
        UndoButton.IsEnabled = editable;
        UndoButton.Visibility = ViewModel.CanRevert ? Visibility.Visible : Visibility.Collapsed;
        var key = ViewModel.CacheStatusKey ?? (ViewModel.HasChanges ? "SettingsUnsaved" : null);
        ShowStatus(CacheStatus, key is null ? "" : Strings.Get(key));
    }

    private void UpdateManagerControls()
    {
        CheckButton.IsEnabled = !ViewModel.IsBusy || ViewModel.IsChecking;
        CheckButton.Content = Strings.Get(ViewModel.IsChecking ? "SettingsCancelCheck" : "SettingsManagerCheck.Content");
        ManagerProgress.IsIndeterminate = ViewModel.IsChecking;
        ManagerProgress.Visibility = ViewModel.IsChecking || ViewModel.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
        ManagerAction.Visibility = ViewModel.Release is null ? Visibility.Collapsed : Visibility.Visible;
        ManagerAction.IsEnabled = !ViewModel.IsBusy || ViewModel.IsDownloading;
        ManagerAction.Content = Strings.Get(ViewModel.IsDownloading ? "PackageCancel.Content"
            : !ViewModel.ReadyToInstall ? "SettingsManagerDownload"
            : ManagerDeployment.InstalledExecutable is null ? "SettingsManagerRun" : "SettingsManagerInstall");
        ManagerDigest.Visibility = ViewModel.ManagerPackageSha256 is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateDownloadProgress();
    }

    private void UpdateDownloadProgress()
    {
        ManagerPercent.Visibility = ViewModel.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
        if (ViewModel.IsDownloading && ViewModel.Release is { } release)
            ManagerPercent.Text = ViewModel.Percent == 100 ? Strings.Get("SettingsManagerVerifying")
                : string.Format(CultureInfo.CurrentCulture, Strings.Get("SettingsManagerProgress"),
                    ViewModel.Percent, release.PackageSize / 1048576d);
    }

    private static void ShowStatus(TextBlock status, string message)
    {
        status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        status.Text = message;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_loadedOnce)
        {
            _loadedOnce = true;
            await ViewModel.LoadAsync();
        }
    }

    private async void OnBrowse(object sender, RoutedEventArgs e) => await ViewModel.ChooseCacheDirectoryAsync(_chooseFolder);

    private async void OnSave(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync();
    private async void OnRetryDownloads(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();
    private void OnUndo(object sender, RoutedEventArgs e) => ViewModel.Revert();
    private async void OnOpenCache(object sender, RoutedEventArgs e) => await ViewModel.OpenCacheAsync();
    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsChecking)
            ViewModel.CancelCheck();
        else
            await ViewModel.CheckManagerAsync();
    }

    private async void OnManagerAction(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsDownloading)
            ViewModel.CancelDownload();
        else if (!ViewModel.ReadyToInstall)
            await ViewModel.DownloadManagerAsync();
        else if (await ViewModel.LaunchManagerAsync(_launch) && ManagerDeployment.InstalledExecutable is not null)
            _closeAfterUpdate();
    }
}
