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
    private const double BytesPerMebibyte = 1024d * 1024;
    private const double BytesPerGibibyte = 1024d * 1024 * 1024;
    private readonly Func<Task> _openChatGpt;
    private readonly Func<Task<string?>> _pickPackage;
    private bool _choosingLocal;

    public InstallPage(InstallViewModel viewModel, Microsoft.UI.WindowId windowId, Action openDiagnostics)
        : this(viewModel, openDiagnostics, WindowsPackageServices.OpenChatGptAsync, async () =>
        {
            var picker = new FileOpenPicker(windowId);
            picker.FileTypeFilter.Add(".msix");
            return (await picker.PickSingleFileAsync())?.Path;
        }) { }

    internal InstallPage(InstallViewModel viewModel, Action openDiagnostics, Func<Task> openChatGpt,
        Func<Task<string?>> pickPackage)
    {
        _openChatGpt = openChatGpt;
        _pickPackage = pickPackage;
        ViewModel = viewModel;
        InitializeComponent();
        DiagnosticLink.Click += (_, _) => openDiagnostics();
        var reinstallHelp = Strings.Get("PackageReinstallHelp");
        AutomationProperties.SetHelpText(ReinstallButton, reinstallHelp);
        ToolTipService.SetToolTip(ReinstallButton, reinstallHelp);
        LiveRegion.WatchText(OperationStatus);
        Loaded += async (_, _) => await ViewModel.LoadInitialInstallationAsync();
        ViewModel.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(InstallViewModel.Environment):
                    UpdateEnvironment();
                    break;
                case nameof(InstallViewModel.Transfer):
                    UpdateTransfer();
                    break;
                case nameof(InstallViewModel.CanPauseDownload):
                    StopButton.Content = Strings.Get(ViewModel.CanPauseDownload ? "PackagePause.Content" : "PackageCancel.Content");
                    break;
                case nameof(InstallViewModel.IsBusy):
                case nameof(InstallViewModel.IsInstallationKnown):
                case nameof(InstallViewModel.StatusKey):
                case nameof(InstallViewModel.IsDownloadPaused):
                    UpdateStatus();
                    break;
            }
        };
        UpdateStatus();
        UpdateEnvironment();
    }

    public InstallViewModel ViewModel { get; }

    private void UpdateStatus()
    {
        var key = ViewModel.StatusKey;
        var ready = key == "InstallReady";
        LocalHint.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Feedback.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        var success = key is "PackageCompleted" or "PackageAlreadyCurrent" or "PackageReinstalled";
        var warning = !success && !ViewModel.IsBusy && key is not ("InstallReady" or "InstallAvailable"
            or "InstallPaused" or "PackageCancelled" or "PackageNotInstalled");
        SuccessIcon.Visibility = success ? Visibility.Visible : Visibility.Collapsed;
        WarningIcon.Visibility = DiagnosticLink.Visibility = warning ? Visibility.Visible : Visibility.Collapsed;
        OperationStatus.Text = key switch
        {
            "PackageCompleted" => Strings.Get(ViewModel.IsInstalled ? "PackageInstalled" : "PackageRemoved"),
            "InstallSourceUnreachable" or "InstallDownloadFailed" when ViewModel.NetworkError is { } network =>
                NetworkErrorText.Describe(key == "InstallSourceUnreachable" ? "InstallCheckError" : "InstallDownloadError", network),
            _ => Strings.Get(key)
        };
        var summary = (ViewModel.Installed, ViewModel.Available) switch
        {
            (var installed, { } available) => string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageVersions"),
                installed ?? Strings.Get("PackageNotInstalledVersion"), available),
            ({ } installed, null) => string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageInstalledVersion"), installed),
            _ => Strings.Get("PackageNotInstalled")
        };
        if (ViewModel.HasInstallOffer && ViewModel.AvailableBytes is { } bytes)
            summary += string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageDownloadSize"), bytes / BytesPerMebibyte);
        Summary.Text = summary;
        Summary.Visibility = ViewModel.IsInstallationKnown && summary != OperationStatus.Text
            ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.Content = Strings.Get(key == "PackageRegistrationPending"
            ? "PackageFinishUpdate" : ViewModel.IsDownloadPaused ? "PackageResume.Content" : "PackageInstall.Content");
        var offer = ViewModel.HasInstallOffer && !ViewModel.IsBusy;
        if (offer != (InstallButton.Visibility == Visibility.Visible))
        {
            InstallButton.Visibility = offer ? Visibility.Visible : Visibility.Collapsed;
            CheckButton.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                offer ? "DefaultButtonStyle" : "AccentButtonStyle"];
        }
        LocalButton.IsEnabled = !ViewModel.IsBusy && !_choosingLocal;
        OpenButton.Visibility = ViewModel.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.IsEnabled = !ViewModel.IsBusy;
        StopButton.Content = Strings.Get(ViewModel.CanPauseDownload ? "PackagePause.Content" : "PackageCancel.Content");
        StopButton.Visibility = ViewModel.StopCommand.CanExecute(null) ? Visibility.Visible : Visibility.Collapsed;
        var indeterminate = key is "InstallChecking" or "InstallVerifying" or "InstallDeploying" or "PackageReinstalling"
            or "InstallLocalWorking" or "PackageRemoving" or "InstallPausing" or "PackageCancelling";
        PackageProgress.IsIndeterminate = indeterminate;
        PackageProgress.Visibility = indeterminate || key == "InstallWorking"
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateTransfer();
        Maintenance.Visibility = ViewModel.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        UninstallButton.IsEnabled = ViewModel.IsInstalled && !ViewModel.IsBusy;
    }

    private void UpdateTransfer()
    {
        if (ViewModel.StatusKey is not ("InstallWorking" or "InstallPaused")
            || ViewModel.Transfer is not { TotalBytes: > 0, Phase: PackageDownloadPhase.Transferring } transfer)
        {
            TransferDetails.Visibility = Visibility.Collapsed;
            return;
        }

        TransferDetails.Text = string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageTransfer"),
            Math.Floor(ViewModel.Percent), transfer.ReceivedBytes / BytesPerMebibyte, transfer.TotalBytes.Value / BytesPerMebibyte);
        TransferDetails.Visibility = Visibility.Visible;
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
            await _openChatGpt();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException
            or UnauthorizedAccessException or IOException)
        {
            await ViewModel.ReportActionErrorAsync("PackageOpenFailed", "open-failed");
        }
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
                path = await _pickPackage();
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
                await ViewModel.ReportActionErrorAsync("PackageLocalFailed", "local-selection-invalid");
                return;
            }
            if (XamlRoot is null || ViewModel.IsBusy)
                return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Strings.Get("PackageLocalTitle"),
                Content = new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = Strings.Get("PackageLocalConfirm"),
                CloseButtonText = Strings.Get("PackageCancel.Content"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await ViewModel.InstallLocalAsync(path);
        }
        catch (OperationCanceledException)
        {
            // Closing the file picker leaves the previous package status intact.
        }
        catch (UnauthorizedAccessException)
        {
            await ViewModel.ReportActionErrorAsync("PackageLocalDenied", "local-access-denied");
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException
            or ArgumentException or InvalidOperationException)
        {
            await ViewModel.ReportActionErrorAsync("PackagePickerFailed", "local-picker-failed");
        }
        finally
        {
            _choosingLocal = false;
            LocalButton.IsEnabled = !ViewModel.IsBusy;
        }
    }

    private async void OnUninstall(object sender, RoutedEventArgs args)
    {
        var cleanup = new CheckBox
        {
            Content = new TextBlock { Text = Strings.Get("PackageCleanup.Content"), TextWrapping = TextWrapping.Wrap },
            IsChecked = false
        };
        AutomationProperties.SetAutomationId(cleanup, "Cleanup");
        AutomationProperties.SetName(cleanup, Strings.Get("PackageCleanup.Content"));
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("PackageUninstallTitle"),
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = Strings.Get("PackageUninstallMessage"), TextWrapping = TextWrapping.Wrap },
                    cleanup
                }
            },
            PrimaryButtonText = Strings.Get("PackageUninstallTitle"),
            CloseButtonText = Strings.Get("PackageCancel.Content"),
            DefaultButton = ContentDialogButton.Close
        };
        cleanup.Checked += (_, _) => dialog.PrimaryButtonText = Strings.Get("PackageCleanupContinue");
        cleanup.Unchecked += (_, _) => dialog.PrimaryButtonText = Strings.Get("PackageUninstallTitle");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        if (cleanup.IsChecked != true)
        {
            await ViewModel.UninstallAsync(removeData: false, confirmed: false);
            return;
        }

        var confirmation = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("PackageCleanupTitle"),
            Content = new TextBlock { Text = Strings.Get("PackageCleanupMessage"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("PackageCleanupConfirm"),
            CloseButtonText = Strings.Get("PackageCancel.Content"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirmation.ShowAsync() == ContentDialogResult.Primary)
            await ViewModel.UninstallAsync(removeData: true, confirmed: true);
    }
}
