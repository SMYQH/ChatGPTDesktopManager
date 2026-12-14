using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Packages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class ShellPage : Page, IAppNavigationService
{
    private readonly ShellViewModel _viewModel;
    private readonly Microsoft.UI.WindowId _windowId;
    private static string AppDataDirectory => UpdateSettings.DataDirectory;
    private readonly WindowsChatGptRendererSession _renderer = new(AppDataDirectory, AppActivityLog.Log);
    private readonly Dictionary<ShellSection, UIElement> _pages = new();
    public event Action<bool>? ThemeRiskChanged;
    public bool ThemeRisk => _renderer.PortStatus != CdpPortStatus.Closed;

    private readonly Action _closeWindow;
    private bool _startingUpdate;
    public bool ExitingThemeSession { get; private set; }

    public ShellPage(Microsoft.UI.WindowId windowId, Action closeWindow)
    {
        _closeWindow = closeWindow;
        _viewModel = new ShellViewModel(this);
        _windowId = windowId;
        InitializeComponent();

        ProtocolNotice.Title = Strings.Get("ProtocolReceived");
        ThemeNotice.Title = Strings.Get("ThemeSessionTitle.Text");
        ThemeNotice.Message = Strings.Get("ThemePortWarning.Text");
        SetNotice(ThemeNotice, ThemeRisk);
        _renderer.RecoveryStateChanged += (_, _) => QueueThemeRiskUpdate();

        foreach (var section in _viewModel.Sections)
        {
            var label = Strings.Get(section.ToString());
            var item = new NavigationViewItem
            {
                Content = label,
                Tag = section,
                Icon = new SymbolIcon(GetSymbol(section))
            };
            AutomationProperties.SetName(item, label);
            AutomationProperties.SetAutomationId(item, $"Navigation{section}");
            Navigation.MenuItems.Add(item);
        }

        Navigate(_viewModel.CurrentSection);
        Select(_viewModel.CurrentSection);
    }

    public bool CanClose()
    {
        if (_startingUpdate || ExitingThemeSession)
            return false;
        if (_pages.GetValueOrDefault(ShellSection.Appearance) is AppearancePage current && current.ViewModel.IsBusy)
            return false;
        if (!ThemeRisk)
            return true;

        ThemeNotice.Title = Strings.Get("ThemeMustRestoreBeforeExit");
        Select(ShellSection.Appearance);
        return false;
    }

    private async void OnForceExit(object sender, RoutedEventArgs args)
    {
        if (!ThemeRisk || ExitingThemeSession || AppearanceModel?.IsBusy == true)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.Get("ThemeForceExitTitle"),
            Content = new TextBlock { Text = Strings.Get("ThemeForceExitMessage"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("ThemeForceExit.Content"),
            CloseButtonText = Strings.Get("ThemeCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        ContentDialogResult choice;
        ExitingThemeSession = true;
        try
        {
            choice = await dialog.ShowAsync();
        }
        finally
        {
            ExitingThemeSession = false;
        }
        if (choice == ContentDialogResult.Primary)
            await ExitThemeSessionAsync(forceClose: true);
    }

    public async Task ExitThemeSessionAsync(bool forceClose, Func<bool>? hideToTray = null)
    {
        if (!ThemeRisk || ExitingThemeSession || _startingUpdate || AppearanceModel?.IsBusy == true)
            return;

        ExitingThemeSession = true;
        Navigation.IsEnabled = false;
        try
        {
            await FlushWallpaperTransparencyAsync();
            var result = await _renderer.PrepareForExitAsync(forceClose);
            if (result.PortStatus != CdpPortStatus.Closed || ThemeRisk)
            {
                if (!result.RecordCleanupFailed && hideToTray?.Invoke() == true)
                    return;

                ThemeNotice.Title = Strings.Get(result.RecordCleanupFailed ? "ThemeRestoreRecordBlocked" :
                    forceClose ? "ThemeForceExitFailed" : "ThemeMustRestoreBeforeExit");
                return;
            }
        }
        finally
        {
            Navigation.IsEnabled = true;
            ExitingThemeSession = false;
        }
        _closeWindow();
    }

    internal void DiscardManagerDownload()
    {
        if (_pages.GetValueOrDefault(ShellSection.Settings) is SettingsPage settings)
        {
            settings.ViewModel.CancelCheck();
            settings.ViewModel.DiscardDownload();
        }
    }

    private async Task<bool> StartManagerUpdateAsync(VerifiedManagerInstaller installer)
    {
        if (!CanClose() || _pages.GetValueOrDefault(ShellSection.Install) is UpdatesPage { IsBusy: true })
            return false;
        _startingUpdate = true;
        Navigation.IsEnabled = false;
        try
        {
            using var operation = UpdateSettings.Store.AcquirePackageOperation();
            await FlushWallpaperTransparencyAsync();
            if (ThemeRisk || AppearanceModel?.IsBusy == true)
                return false;
            return await Task.Run(() => installer.LaunchAsync(ManagerDeployment.InstalledExecutable is not null));
        }
        finally
        {
            _startingUpdate = false;
            Navigation.IsEnabled = true;
        }
    }

    public AppearanceViewModel? AppearanceModel =>
        (_pages.GetValueOrDefault(ShellSection.Appearance) as AppearancePage)?.ViewModel;

    internal Task FlushWallpaperTransparencyAsync() =>
        (_pages.GetValueOrDefault(ShellSection.Appearance) as AppearancePage)?.FlushPendingTransparencyAsync()
        ?? Task.CompletedTask;

    public void Select(ShellSection section) =>
        Navigation.SelectedItem = Navigation.MenuItems[(int)section];

    private async void OnRestoreTheme(object sender, RoutedEventArgs args) => await RestoreAppearanceAsync();

    public Task RestoreAppearanceAsync()
    {
        Select(ShellSection.Appearance);
        var appearance = (AppearancePage)GetOrCreateSection(ShellSection.Appearance);
        return appearance.ConfirmRestoreAsync(XamlRoot);
    }

    public Task OpenThemeLinkAsync(string versionId)
    {
        Select(ShellSection.Appearance);
        var appearance = (AppearancePage)GetOrCreateSection(ShellSection.Appearance);
        SetNotice(ProtocolNotice, !appearance.HasCommunitySource);
        return appearance.OpenCommunityThemeAsync(versionId);
    }

    public void Navigate(ShellSection destination)
    {
        Heading.Text = Strings.Get(destination.ToString());
        SectionContent.Content = GetOrCreateSection(destination);
        BodyScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private static void SetNotice(InfoBar notice, bool open)
    {
        notice.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        notice.IsOpen = open;
    }

    private void QueueThemeRiskUpdate() => DispatcherQueue.TryEnqueue(() =>
    {
        var themeRisk = ThemeRisk;
        SetNotice(ThemeNotice, themeRisk);
        if (!themeRisk)
            ThemeNotice.Title = Strings.Get("ThemeSessionTitle.Text");
        ThemeRiskChanged?.Invoke(themeRisk);
    });

    private void OnProtocolNoticeClosed(InfoBar sender, InfoBarClosedEventArgs args) =>
        sender.Visibility = Visibility.Collapsed;

    private UIElement GetOrCreateSection(ShellSection section)
    {
        if (_pages.TryGetValue(section, out var page))
            return page;

        page = CreateSection(section);
        _pages.Add(section, page);
        return page;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: ShellSection section })
            _viewModel.NavigateCommand.Execute(section);
    }

    private Task<bool> ConfirmPackageCloseAsync(CancellationToken token)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            if (token.IsCancellationRequested || _viewModel.CurrentSection != ShellSection.Install || XamlRoot is null)
            {
                answer.TrySetResult(false);
                return;
            }

            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = Strings.Get("PackageCloseTitle"),
                    Content = new TextBlock { Text = Strings.Get("PackageCloseMessage"), TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = Strings.Get("PackageCloseConfirm"),
                    CloseButtonText = Strings.Get("PackageCloseLater"),
                    DefaultButton = ContentDialogButton.Close
                };
                answer.TrySetResult(await dialog.ShowAsync() == ContentDialogResult.Primary);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException
                or OperationCanceledException)
            {
                // Another dialog or window shutdown must never authorize closing ChatGPT.
                answer.TrySetResult(false);
            }
        }))
            answer.TrySetResult(false);
        return answer.Task;
    }

    private UIElement CreateSection(ShellSection section)
    {
        if (section == ShellSection.Install)
        {
            var services = new WindowsPackageServices(ElevatedChatGptInstall.RequestAsync, AppActivityLog.Log,
                ConfirmPackageCloseAsync);
            var store = UpdateSettings.Store;
            var packages = new InstallViewModel(async token =>
            {
                var settings = await store.ReadAsync(token).ConfigureAwait(false);
                return services.CreateCoordinator(settings.Downloads);
            }, store.AcquirePackageOperation, services.CreateUninstall(),
                token => WindowsPackageServices.ReadEnvironmentAsync(store, token), AppActivityLog.Log,
                services.CheckAsync, services.ReadInstalledVersionAsync, services.ReinstallAsync, services.InstallLocalAsync);
            packages.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(InstallViewModel.IsInstalled) && packages.IsInstalled)
                    AppearanceModel?.ReportChatGptInstalled();
            };

            var policy = new ManagedUpdatePolicyService(new ElevatedManagedPolicyCommands(), async (applied, token) =>
            {
                var running = await ChatGptProcesses.ReadAsync(token);
                return !running.HasUnknownProcess && running.StartTimes.Count > 0
                    && running.StartTimes.All(start => start > applied);
            }, TimeProvider.System);
            return new UpdatesPage(packages, _windowId, new ManagedUpdatePolicyViewModel(policy, AppActivityLog.Log),
                ManagerDeployment.InstalledExecutable is not null, () => Select(ShellSection.Diagnostics));
        }

        if (section == ShellSection.Appearance)
        {
            var directory = Path.Combine(UpdateSettings.DataDirectory, "Themes");
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(directory, importer);
            var library = new ThemeLibrary(importer, store);
            var session = new ThemeApplicationService(_renderer);
            var model = new AppearanceViewModel(library, session, AppActivityLog.Log,
                new LocalWallpaperTransparencyStore(UpdateSettings.DataDirectory));
            session.ConnectionLost += (_, _) => DispatcherQueue.TryEnqueue(model.ReportConnectionLost);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(AppearanceViewModel.IsBusy))
                {
                    DispatcherQueue.TryEnqueue(() => RestoreThemeButton.IsEnabled = ForceExitButton.IsEnabled = !model.IsBusy);
                    return;
                }
                if (args.PropertyName != nameof(AppearanceViewModel.PortStatus))
                    return;

                // The renderer reports completion from a worker thread. Keep every WinUI update on this page's thread.
                QueueThemeRiskUpdate();
            };
            var source = CommunityThemeSource.Approved?.CreateService(importer, store);
            var community = source is null ? null : new CommunityThemesViewModel(source, model, AppActivityLog.Log);
            return new AppearancePage(model, new ThemeFilePicker(_windowId), store, community);
        }

        if (section == ShellSection.Settings)
        {
            var manager = new ManagerUpdateCoordinator(new GitHubManagerReleaseCatalog(), ManagerDeployment.Version);
            return new SettingsPage(new SettingsViewModel(manager, new ManagerInstaller(AppDataDirectory), AppActivityLog.Log),
                _windowId, StartManagerUpdateAsync, _closeWindow);
        }

        if (section == ShellSection.Diagnostics)
        {
            return new DiagnosticsPage(new DiagnosticsViewModel(AppActivityLog.Log, new WinUiClipboardService(),
                new WindowsPackageServices().ReadInstalledVersionAsync));
        }

        throw new ArgumentOutOfRangeException(nameof(section));
    }

    private static Symbol GetSymbol(ShellSection section) => section switch
    {
        ShellSection.Install => Symbol.Download,
        ShellSection.Appearance => Symbol.Pictures,
        ShellSection.Settings => Symbol.Setting,
        ShellSection.Diagnostics => Symbol.Document,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };
}
