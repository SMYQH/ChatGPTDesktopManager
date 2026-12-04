using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class InstallPage : Page
{
    public InstallPage(InstallViewModel viewModel, bool showRemoval)
    {
        ViewModel = viewModel;
        InitializeComponent();
        RemovalOptions.Visibility = showRemoval ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(InstallViewModel.Percent))
                UpdateStatus();
        };
        UpdateStatus();
    }

    public InstallViewModel ViewModel { get; }

    private void UpdateStatus()
    {
        Summary.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Get("PackageVersions"),
            ViewModel.Installed ?? Strings.Get(ViewModel.IsInstallationKnown ? "PackageNotInstalledVersion" : "PackageUnknown"),
            ViewModel.Available ?? Strings.Get("PackageUnknown"));
        OperationStatus.Text = Strings.Get(ViewModel.StatusKey);
        InstallButton.Content = Strings.Get(ViewModel.IsDownloadPaused ? "PackageResume.Content" : "PackageInstall.Content");
        StopButton.Content = Strings.Get(ViewModel.CanPauseDownload ? "PackagePause.Content" : "PackageCancel.Content");
        PackageProgress.Visibility = ViewModel.StatusKey == "InstallWorking" ? Visibility.Visible : Visibility.Collapsed;
        Cleanup.IsEnabled = UninstallButton.IsEnabled = ViewModel.IsInstalled && !ViewModel.IsBusy;
    }

    private async void OnUninstall(object sender, RoutedEventArgs args)
    {
        var removeData = Cleanup.IsChecked == true;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.Get(removeData ? "PackageCleanupTitle" : "PackageUninstallTitle"),
            Content = Strings.Get(removeData ? "PackageCleanupMessage" : "PackageUninstallMessage"),
            PrimaryButtonText = Strings.Get("PackageUninstallTitle"),
            CloseButtonText = Strings.Get("PackageCancel.Content"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.UninstallAsync(removeData, confirmed: removeData);
        Cleanup.IsChecked = false;
    }
}
