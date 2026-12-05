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
using Microsoft.UI.Xaml.Automation.Peers;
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
    private readonly TextBlock _header = new() { TextWrapping = TextWrapping.Wrap };
    private readonly InfoBar _themeNotice = new() { Severity = InfoBarSeverity.Warning, IsClosable = false };
    public event Action<bool>? ThemeRiskChanged;
    public bool ThemeRisk => _renderer.PortStatus != CdpPortStatus.Closed;

    private readonly InfoBar _protocolNotice = new() { Severity = InfoBarSeverity.Informational };

    public ShellPage(Microsoft.UI.WindowId windowId)
    {
        _viewModel = new ShellViewModel(this);
        _windowId = windowId;
        InitializeComponent();

        _header.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["TitleTextBlockStyle"];
        AutomationProperties.SetHeadingLevel(_header, AutomationHeadingLevel.Level1);
        _protocolNotice.Title = Strings.Get("ProtocolReceived");
        Body.Children.Add(_header);
        Body.Children.Add(_protocolNotice);
        _themeNotice.Title = Strings.Get("ThemeSessionTitle.Text");
        _themeNotice.Message = Strings.Get("ThemePortWarning.Text");
        _themeNotice.IsOpen = ThemeRisk;
        Body.Children.Add(_themeNotice);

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
            Navigation.MenuItems.Add(item);
        }

        Navigate(ShellSection.Home);
        Navigation.SelectedItem = Navigation.MenuItems[0];
    }

    public bool CanClose()
    {
        if (_pages.GetValueOrDefault(ShellSection.Appearance) is AppearancePage current && current.ViewModel.IsBusy)
            return false;
        if (!ThemeRisk)
            return true;

        _themeNotice.Title = Strings.Get("ThemeMustRestoreBeforeExit");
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
        _protocolNotice.IsOpen = !appearance.HasCommunitySource;
        return appearance.OpenCommunityThemeAsync(versionId);
    }

    public void Navigate(ShellSection destination)
    {
        _header.Text = Strings.Get(destination.ToString());
        var page = GetOrCreateSection(destination);

        if (Body.Children.Count > 3)
            Body.Children.RemoveAt(3);
        Body.Children.Add(page);
        BodyScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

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
        if (section == ShellSection.Home)
            return CreateHome();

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
                    token => WindowsPackageServices.ReadEnvironmentAsync(store, token), AppActivityLog.Log, services.CheckAsync);
            }
            if (section == ShellSection.Install)
                return new InstallPage(_installViewModel, showRemoval: true);

            var policy = new ManagedUpdatePolicyService(new ElevatedManagedPolicyCommands(), async (applied, token) =>
            {
                var running = await ChatGptProcesses.ReadAsync(token);
                return !running.HasUnknownProcess && running.StartTimes.Count > 0
                    && running.StartTimes.All(start => start > applied);
            }, TimeProvider.System);
            var updates = new StackPanel { Spacing = 24 };
            updates.Children.Add(new InstallPage(_installViewModel, showRemoval: false));
            updates.Children.Add(new UpdateSchedulePage());
            updates.Children.Add(new ManagedUpdatePolicyPage(new ManagedUpdatePolicyViewModel(policy, AppActivityLog.Log),
                ManagerDeployment.InstalledExecutable is not null));
            return updates;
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

                _themeNotice.IsOpen = ThemeRisk;
                if (!_themeNotice.IsOpen)
                    _themeNotice.Title = Strings.Get("ThemeSessionTitle.Text");
                ThemeRiskChanged?.Invoke(_themeNotice.IsOpen);
            };
            var source = CommunityThemeSource.Approved?.CreateService(importer, store);
            var community = source is null ? null : new CommunityThemesViewModel(source, model);
            return new AppearancePage(model, new ThemeFilePicker(_windowId), store, community);
        }

        if (section == ShellSection.Settings)
        {
            var manager = new ManagerUpdateCoordinator(new GitHubManagerReleaseCatalog(), ManagerDeployment.Version);
            return new SettingsPage(new SettingsViewModel(manager, AppActivityLog.Log), _windowId, () =>
                Navigation.SelectedItem = Navigation.MenuItems[(int)ShellSection.Diagnostics]);
        }

        if (section == ShellSection.Diagnostics)
        {
            return new DiagnosticsPage(new DiagnosticsViewModel(AppActivityLog.Log, new WinUiClipboardService()));
        }

        throw new ArgumentOutOfRangeException(nameof(section));
    }

    private StackPanel CreateHome()
    {
        var actions = new StackPanel { Spacing = 12 };
        foreach (var destination in new[] { ShellSection.Install, ShellSection.Updates, ShellSection.Appearance })
        {
            var title = Strings.Get(destination.ToString());
            var description = Strings.Get($"Home{destination}Description");
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock
            {
                Text = title,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["BodyStrongTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap
            });
            text.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });

            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new SymbolIcon(GetSymbol(destination)) { VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var button = new Button
            {
                Content = row,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(16, 12, 16, 12)
            };
            AutomationProperties.SetAutomationId(button, $"Home{destination}");
            AutomationProperties.SetName(button, title);
            AutomationProperties.SetHelpText(button, description);
            button.Click += (_, _) => Select(destination);
            actions.Children.Add(button);
        }
        return actions;
    }

    private static Symbol GetSymbol(ShellSection section) => section switch
    {
        ShellSection.Home => Symbol.Home,
        ShellSection.Install => Symbol.Download,
        ShellSection.Updates => Symbol.Refresh,
        ShellSection.Appearance => Symbol.Pictures,
        ShellSection.Settings => Symbol.Setting,
        ShellSection.Diagnostics => Symbol.Document,
        _ => throw new ArgumentOutOfRangeException(nameof(section))
    };
}
