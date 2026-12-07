using System.Globalization;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Core.Packages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class InstallPage : Page
{
    private const double BytesPerGibibyte = 1024d * 1024 * 1024;
    public InstallPage(InstallViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        var reinstallHelp = Strings.Get("PackageReinstallHelp");
        AutomationProperties.SetHelpText(ReinstallButton, reinstallHelp);
        ToolTipService.SetToolTip(ReinstallButton, reinstallHelp);
        LiveRegion.WatchText(OperationStatus);
        Loaded += async (_, _) => await ViewModel.LoadInitialInstallationAsync();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(InstallViewModel.Percent))
                UpdateStatus();
            if (args.PropertyName == nameof(InstallViewModel.Environment))
                UpdateEnvironment();
        };
        UpdateStatus();
        UpdateEnvironment();
    }

    public InstallViewModel ViewModel { get; }

    private void UpdateStatus()
    {
        OperationStatus.Visibility = ViewModel.StatusKey == "InstallReady" ? Visibility.Collapsed : Visibility.Visible;
        OperationStatus.Text = Strings.Get(ViewModel.StatusKey);
        Summary.Text = (ViewModel.Installed, ViewModel.Available) switch
        {
            (var installed, { } available) => string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageVersions"),
                installed ?? Strings.Get("PackageNotInstalledVersion"), available),
            ({ } installed, null) => string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageInstalledVersion"), installed),
            _ => Strings.Get("PackageNotInstalled")
        };
        Summary.Visibility = ViewModel.IsInstallationKnown && Summary.Text != OperationStatus.Text
            ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Content = Strings.Get(ViewModel.IsDownloadPaused ? "PackageResume.Content" : "PackageInstall.Content");
        InstallButton.Visibility = ViewModel.HasInstallOffer ? Visibility.Visible : Visibility.Collapsed;
        ReinstallButton.Visibility = ViewModel.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Content = Strings.Get(ViewModel.CanPauseDownload ? "PackagePause.Content" : "PackageCancel.Content");
        StopButton.Visibility = ViewModel.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        var indeterminate = ViewModel.StatusKey is "InstallVerifying" or "InstallDeploying" or "PackageReinstalling";
        PackageProgress.IsIndeterminate = indeterminate;
        PackageProgress.Visibility = indeterminate || ViewModel.StatusKey == "InstallWorking"
            ? Visibility.Visible : Visibility.Collapsed;
        RemovalOptions.Visibility = ViewModel.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        Cleanup.IsEnabled = UninstallButton.IsEnabled = ViewModel.IsInstalled && !ViewModel.IsBusy;
    }

    private void UpdateEnvironment()
    {
        if (ViewModel.Environment is not { } environment)
            return;

        var culture = CultureInfo.CurrentCulture;
        var architecture = environment.Architecture is { } target
            ? PackageRelease.GetArchitectureLabel(target) : Strings.Get("PackageUnknown");
        PlatformDetails.Text = string.Format(culture, Strings.Get("InstallPlatformDetails"),
            environment.WindowsVersion.Build, architecture);
        StorageDetails.Text = environment.DiskSpace switch
        {
            { SharedVolume: true } space => string.Format(culture, Strings.Get("InstallSharedStorageDetails"),
                space.WindowsFreeBytes / BytesPerGibibyte),
            { } space => string.Format(culture, Strings.Get("InstallSeparateStorageDetails"),
                space.CacheFreeBytes / BytesPerGibibyte, space.WindowsFreeBytes / BytesPerGibibyte),
            _ => Strings.Get("InstallStorageUnavailable")
        };
        EnvironmentDetails.Visibility = Visibility.Visible;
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
