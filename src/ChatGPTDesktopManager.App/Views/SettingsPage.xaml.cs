using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class SettingsPage : Page
{
    private readonly Action _openDiagnostics;
    private bool _loadedOnce;

    public SettingsPage(SettingsViewModel viewModel, Action openDiagnostics)
    {
        ViewModel = viewModel;
        _openDiagnostics = openDiagnostics;
        InitializeComponent();
        LiveRegion.WatchText(CacheStatus);
        LiveRegion.WatchText(ManagerStatus);
        ViewModel.PropertyChanged += (_, _) =>
        {
            SaveButton.IsEnabled = CheckButton.IsEnabled = !ViewModel.IsBusy;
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

    private async void OnSave(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync();
    private async void OnCheck(object sender, RoutedEventArgs e) => await ViewModel.CheckManagerAsync();
    private void OnDiagnostics(object sender, RoutedEventArgs e) => _openDiagnostics();
}
