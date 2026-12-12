using System.Globalization;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class InstallPage : Page
{
    private const double BytesPerGibibyte = 1024d * 1024 * 1024;
    private readonly Microsoft.UI.WindowId _windowId;
    private bool _choosingLocal;

    public InstallPage(InstallViewModel viewModel, Microsoft.UI.WindowId windowId)
    {
        _windowId = windowId;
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
        InstallButton.Content = Strings.Get(ViewModel.StatusKey == "PackageRegistrationPending"
            ? "PackageFinishUpdate" : ViewModel.IsDownloadPaused ? "PackageResume.Content" : "PackageInstall.Content");
        InstallButton.Visibility = ViewModel.HasInstallOffer ? Visibility.Visible : Visibility.Collapsed;
        LocalButton.IsEnabled = !ViewModel.IsBusy && !_choosingLocal;
        OpenButton.Visibility = ViewModel.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.IsEnabled = !ViewModel.IsBusy;
        ReinstallButton.Visibility = ViewModel.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Content = Strings.Get(ViewModel.CanPauseDownload ? "PackagePause.Content" : "PackageCancel.Content");
        StopButton.Visibility = ViewModel.IsBusy ? Visibility.Visible : Visibility.Collapsed;
        var indeterminate = ViewModel.StatusKey is "InstallVerifying" or "InstallDeploying" or "PackageReinstalling"
            or "InstallLocalWorking";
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
        var warnings = new List<string>();
        if (environment.Warnings.HasFlag(DeploymentWarning.AppXSvc))
            warnings.Add(Strings.Get("PackageAppXDisabled"));
        if (environment.Warnings.HasFlag(DeploymentWarning.ClipSVC))
            warnings.Add(Strings.Get("PackageLicensingDisabled"));
        if (environment.Warnings.HasFlag(DeploymentWarning.Policy))
            warnings.Add(Strings.Get("PackagePolicyWarning"));
        DeploymentWarnings.Text = string.Join(Environment.NewLine, warnings);
        DeploymentWarnings.Visibility = warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EnvironmentDetails.Visibility = Visibility.Visible;
    }

    private async void OnOpen(object sender, RoutedEventArgs args)
    {
        try
        {
            await WindowsPackageServices.OpenChatGptAsync();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException
            or UnauthorizedAccessException or IOException)
        {
            ShowError("PackageOpenFailed");
        }
    }

    private void ShowError(string key)
    {
        OperationStatus.Text = Strings.Get(key);
        OperationStatus.Visibility = Visibility.Visible;
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        args.AcceptedOperation = LocalButton.IsEnabled && args.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy : DataPackageOperation.None;
    }

    private async void OnChooseLocal(object sender, RoutedEventArgs args) => await ChooseLocalAsync(null);

    private async void OnDrop(object sender, DragEventArgs args) => await ChooseLocalAsync(args.DataView);

    private async Task ChooseLocalAsync(DataPackageView? drop)
    {
        if (_choosingLocal || ViewModel.IsBusy)
            return;
        _choosingLocal = true;
        LocalButton.IsEnabled = false;
        try
        {
            string? path;
            if (drop is null)
            {
                var picker = new FileOpenPicker(_windowId);
                picker.FileTypeFilter.Add(".msix");
                path = (await picker.PickSingleFileAsync())?.Path;
                if (path is null)
                    return;
            }
            else
            {
                var items = await drop.GetStorageItemsAsync();
                path = items.Count == 1 && items[0] is StorageFile file ? file.Path : null;
            }
            if (string.IsNullOrEmpty(path) || !Path.GetExtension(path).Equals(".msix", StringComparison.OrdinalIgnoreCase))
            {
                ShowError("PackageLocalFailed");
                return;
            }
            if (XamlRoot is null || ViewModel.IsBusy)
                return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = Strings.Get("PackageLocalTitle"),
                Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = Strings.Get("PackageLocalConfirm"),
                CloseButtonText = Strings.Get("PackageCancel.Content"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await ViewModel.InstallLocalAsync(path);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException
            or ArgumentException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            ShowError("PackageLocalFailed");
        }
        finally
        {
            _choosingLocal = false;
            LocalButton.IsEnabled = !ViewModel.IsBusy;
        }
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
