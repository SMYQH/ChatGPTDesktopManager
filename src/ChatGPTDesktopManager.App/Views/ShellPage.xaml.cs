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
    private readonly WindowsChatGptRendererSession _renderer = new(AppDataDirectory);
    private InstallViewModel? _installViewModel;
    private readonly Dictionary<ShellSection, UIElement> _pages = new();
    public event Action<bool>? ThemeRiskChanged;
    public bool ThemeRisk => _renderer.PortStatus != CdpPortStatus.Closed;

    public ShellPage(Microsoft.UI.WindowId windowId)
    {
        _viewModel = new ShellViewModel(this);
        _windowId = windowId;
        InitializeComponent();

        ProtocolNotice.Title = Strings.Get("ProtocolReceived");
        ThemeNotice.Title = Strings.Get("ThemeSessionTitle.Text");
        ThemeNotice.Message = Strings.Get("ThemePortWarning.Text");
        SetNotice(ThemeNotice, ThemeRisk);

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
        if (_pages.GetValueOrDefault(ShellSection.Appearance) is AppearancePage current && current.ViewModel.IsBusy)
            return false;
        if (!ThemeRisk)
            return true;

        ThemeNotice.Title = Strings.Get("ThemeMustRestoreBeforeExit");
        Select(ShellSection.Appearance);
        return false;
    }

    public AppearanceViewModel? AppearanceModel =>
        (_pages.GetValueOrDefault(ShellSection.Appearance) as AppearancePage)?.ViewModel;

    public void Select(ShellSection section) =>
        Navigation.SelectedItem = Navigation.MenuItems[(int)section];

    public Task RestoreAppearanceFromTrayAsync()
    {
        Select(ShellSection.Appearance);
        return _pages.GetValueOrDefault(ShellSection.Appearance) is AppearancePage appearance
            ? appearance.ConfirmRestoreAsync(XamlRoot) : Task.CompletedTask;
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

    private UIElement CreateSection(ShellSection section)
    {
        if (section is ShellSection.Install or ShellSection.Updates)
        {
            if (_installViewModel is null)
            {
                var services = new WindowsPackageServices(ElevatedChatGptInstall.RequestAsync);
                var store = UpdateSettings.Store;
                _installViewModel = new InstallViewModel(async token =>
                {
                    var settings = await store.ReadAsync(token).ConfigureAwait(false);
                    return services.CreateCoordinator(settings.Downloads.CacheDirectory, settings.Downloads.ResumeAfterRestart);
                }, store.AcquirePackageOperation, services.CreateUninstall(),
                    token => WindowsPackageServices.ReadEnvironmentAsync(store, token), AppActivityLog.Log,
                    services.CheckAsync, services.ReadInstalledVersionAsync);
                _installViewModel.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(InstallViewModel.IsInstalled)
                        && sender is InstallViewModel { IsInstalled: true })
                        AppearanceModel?.ReportChatGptInstalled();
                };
            }
            if (section == ShellSection.Install)
                return new InstallPage(_installViewModel, showRemoval: true);

            var policy = new ManagedUpdatePolicyService(new ElevatedManagedPolicyCommands(), async (applied, token) =>
            {
                var running = await ChatGptProcesses.ReadAsync(token);
                return !running.HasUnknownProcess && running.StartTimes.Count > 0
                    && running.StartTimes.All(start => start > applied);
            }, TimeProvider.System);
            return new UpdatesPage(_installViewModel, new ManagedUpdatePolicyViewModel(policy, AppActivityLog.Log),
                ManagerDeployment.InstalledExecutable is not null);
        }

        if (section == ShellSection.Appearance)
        {
            var directory = Path.Combine(UpdateSettings.DataDirectory, "Themes");
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(directory, importer);
            var library = new ThemeLibrary(importer, store);
            var session = new ThemeApplicationService(_renderer);
            var model = new AppearanceViewModel(library, session, AppActivityLog.Log);
            session.ConnectionLost += (_, _) => DispatcherQueue.TryEnqueue(model.ReportConnectionLost);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(AppearanceViewModel.PortStatus))
                    return;

                var themeRisk = ThemeRisk;
                SetNotice(ThemeNotice, themeRisk);
                if (!themeRisk)
                    ThemeNotice.Title = Strings.Get("ThemeSessionTitle.Text");
                ThemeRiskChanged?.Invoke(themeRisk);
            };
            var source = CommunityThemeSource.Approved?.CreateService(importer, store);
            var community = source is null ? null : new CommunityThemesViewModel(source, model);
            return new AppearancePage(model, new ThemeFilePicker(_windowId), store, community);
        }

        if (section == ShellSection.Settings)
        {
            var manager = new ManagerUpdateCoordinator(new GitHubManagerReleaseCatalog(), ManagerDeployment.Version);
            return new SettingsPage(new SettingsViewModel(manager, AppActivityLog.Log), _windowId);
        }

        if (section == ShellSection.Diagnostics)
        {
            return new DiagnosticsPage(new DiagnosticsViewModel(AppActivityLog.Log, new WinUiClipboardService()));
        }

        throw new ArgumentOutOfRangeException(nameof(section));
    }

    private static Symbol GetSymbol(ShellSection section) => section switch
    {
        ShellSection.Install => Symbol.Download,
        ShellSection.Updates => Symbol.Refresh,
        ShellSection.Appearance => Symbol.Pictures,
        ShellSection.Settings => Symbol.Setting,
        ShellSection.Diagnostics => Symbol.Document,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };
}
