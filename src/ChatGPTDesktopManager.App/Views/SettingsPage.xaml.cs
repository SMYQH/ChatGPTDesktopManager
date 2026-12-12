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
    private readonly WindowId _windowId;
    private readonly Func<VerifiedManagerInstaller, Task<bool>> _launch;
    private readonly Action _closeAfterUpdate;
    private bool _loadedOnce;

    public SettingsPage(SettingsViewModel viewModel, WindowId windowId,
        Func<VerifiedManagerInstaller, Task<bool>> launch, Action closeAfterUpdate)
    {
        ViewModel = viewModel;
        _launch = launch;
        _closeAfterUpdate = closeAfterUpdate;
        _windowId = windowId;
        InitializeComponent();
        LiveRegion.WatchText(CacheStatus);
        LiveRegion.WatchText(ManagerStatus);
        LiveRegion.WatchText(LanguageStatus);
        var languages = new LanguageSettings(ManagerDeployment.DataDirectory);
        LanguageChoice.SelectedIndex = languages.Read() switch { "en-US" => 1, "zh-Hans" => 2, _ => 0 };
        LanguageChoice.SelectionChanged += async (_, _) =>
        {
            LanguageChoice.IsEnabled = false;
            try
            {
                var language = LanguageChoice.SelectedIndex switch { 1 => "en-US", 2 => "zh-Hans", _ => "" };
                await Task.Run(() => languages.Save(language));
                ShowStatus(LanguageStatus, Strings.Get("SettingsLanguageRestart"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ShowStatus(LanguageStatus, Strings.Get("SettingsLanguageFailed"));
            }
            finally
            {
                LanguageChoice.IsEnabled = true;
            }
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.Percent))
                return;
            OpenCacheButton.IsEnabled = SaveButton.IsEnabled = BrowseCacheFolder.IsEnabled = CheckButton.IsEnabled = !ViewModel.IsBusy;
            ManagerProgress.Visibility = ViewModel.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
            ManagerAction.Visibility = ViewModel.Release is null ? Visibility.Collapsed : Visibility.Visible;
            ManagerAction.IsEnabled = !ViewModel.IsBusy || ViewModel.IsDownloading;
            ManagerAction.Content = Strings.Get(ViewModel.IsDownloading ? "PackageCancel.Content"
                : !ViewModel.ReadyToInstall ? "SettingsManagerDownload"
                : ManagerDeployment.InstalledExecutable is null ? "SettingsManagerRun" : "SettingsManagerInstall");
            ManagerDigest.Visibility = ViewModel.ManagerPackageSha256 is null ? Visibility.Collapsed : Visibility.Visible;
            if (args.PropertyName == nameof(SettingsViewModel.CacheMessage))
                ShowStatus(CacheStatus, ViewModel.CacheMessage);
            if (args.PropertyName == nameof(SettingsViewModel.ManagerMessage))
                ShowStatus(ManagerStatus, ViewModel.ManagerMessage);
        };
        Loaded += OnLoaded;
    }

    public SettingsViewModel ViewModel { get; }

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

    private async void OnBrowse(object sender, RoutedEventArgs e) => await ViewModel.ChooseCacheDirectoryAsync(async () =>
        (await new FolderPicker(_windowId).PickSingleFolderAsync())?.Path);

    private async void OnSave(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync();
    private async void OnOpenCache(object sender, RoutedEventArgs e) => await ViewModel.OpenCacheAsync();
    private async void OnCheck(object sender, RoutedEventArgs e) => await ViewModel.CheckManagerAsync();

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
