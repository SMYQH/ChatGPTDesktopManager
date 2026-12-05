using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly WindowId _windowId;
    private readonly Action _openDiagnostics;
    private bool _loadedOnce;

    public SettingsPage(SettingsViewModel viewModel, WindowId windowId, Action openDiagnostics)
    {
        ViewModel = viewModel;
        _windowId = windowId;
        _openDiagnostics = openDiagnostics;
        InitializeComponent();
        LiveRegion.WatchText(CacheStatus);
        LiveRegion.WatchText(ManagerStatus);
        ViewModel.PropertyChanged += (_, _) =>
        {
            SaveButton.IsEnabled = BrowseCacheFolder.IsEnabled = CheckButton.IsEnabled = !ViewModel.IsBusy;
            ReleaseLink.Visibility = ViewModel.Release is null ? Visibility.Collapsed : Visibility.Visible;
            ManagerDigest.Visibility = ViewModel.ManagerPackageSha256 is null ? Visibility.Collapsed : Visibility.Visible;
        };
        Loaded += OnLoaded;
    }

    public SettingsViewModel ViewModel { get; }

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
    private async void OnCheck(object sender, RoutedEventArgs e) => await ViewModel.CheckManagerAsync();
    private void OnDiagnostics(object sender, RoutedEventArgs e) => _openDiagnostics();
}
