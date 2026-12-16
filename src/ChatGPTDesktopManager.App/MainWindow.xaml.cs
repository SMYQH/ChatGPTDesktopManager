using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Views;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Tray;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace ChatGPTDesktopManager.App;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly string IconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
    private readonly ShellPage _shell;
    private SystemTrayIconService? _tray;
    private bool _hiddenInTray;
    private bool _waitingForTransparencySave;

    public MainWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.SetIcon(IconPath);

        // Navigate the root frame to the main page on startup.
        Title = Strings.Get("AppTitle");
        AppTitleBar.Title = Title;

        _shell = new ShellPage(AppWindow.Id, Close);
        RootFrame.Content = _shell;
        AppWindow.Closing += (_, args) =>
        {
            if (!_shell.ThemeRisk)
            {
                args.Cancel = !CanCloseAfterSaving();
                return;
            }

            args.Cancel = true;
            DispatcherQueue.TryEnqueue(async () =>
                await _shell.ExitThemeSessionAsync(forceClose: false, hideToTray: HideToTray));
        };
        _shell.ThemeRiskChanged += ToggleTray;
        Closed += (_, _) =>
        {
            _shell.DiscardManagerDownload();
            _tray?.Dispose();
        };
        ToggleTray(_shell.ThemeRisk);
    }

    private bool CanCloseAfterSaving()
    {
        if (_waitingForTransparencySave || !_shell.CanClose())
            return false;

        var saving = _shell.FlushWallpaperTransparencyAsync();
        if (saving.IsCompletedSuccessfully)
            return true;

        _waitingForTransparencySave = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await saving;
            }
            finally
            {
                _waitingForTransparencySave = false;
            }

            if (CanCloseAfterSaving())
                Close();
        });
        return false;
    }

    private void ToggleTray(bool show)
    {
        if (!show)
        {
            _tray?.Hide();
            return;
        }

        _tray ??= new SystemTrayIconService(WinRT.Interop.WindowNative.GetWindowHandle(this),
            IconPath, Strings.Get("AppTitle"), () => DispatcherQueue.TryEnqueue(ShowWindow), TrayCommands);
        _tray.Show();
    }

    private bool HideToTray()
    {
        ToggleTray(true);
        if (_tray?.IsVisible != true)
            return false;

        AppWindow.Hide();
        _hiddenInTray = true;
        _shell.SetPreviewSuspended(true);
        return true;
    }

    internal void ShowWindow()
    {
        if (_hiddenInTray)
        {
            AppWindow.Show();
            _hiddenInTray = false;
            _shell.SetPreviewSuspended(false);
        }
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private IReadOnlyList<TrayCommand> TrayCommands() => CreateTrayCommands(_shell, ShowWindow);

    internal static IReadOnlyList<TrayCommand> CreateTrayCommands(ShellPage shell, Action showWindow)
    {
        var model = shell.AppearanceModel;
        var idle = !shell.ExitingThemeSession && model?.IsBusy != true;
        var available = idle && model?.PortStatus == CdpPortStatus.Open;
        return
        [
            new(Strings.Get("TrayOpen"), true, () => shell.DispatcherQueue.TryEnqueue(() => showWindow())),
            new(Strings.Get("ThemePause.Content"), available && model?.SessionState == ThemeApplicationState.Applied,
                () => shell.DispatcherQueue.TryEnqueue(async () => await model!.PauseAsync())),
            new(Strings.Get("ThemeResume.Content"), available && model?.SessionState == ThemeApplicationState.Paused,
                () => shell.DispatcherQueue.TryEnqueue(async () => await model!.ResumeAsync())),
            new(Strings.Get("ThemeRestore.Content"), idle, () => shell.DispatcherQueue.TryEnqueue(async () =>
            {
                showWindow();
                await shell.RestoreAppearanceAsync();
            })),
            new(Strings.Get("TrayExit"), idle, () => shell.DispatcherQueue.TryEnqueue(async () =>
            {
                await shell.ExitThemeSessionAsync(forceClose: false);
                if (shell.ThemeRisk)
                    showWindow();
            }))
        ];
    }

    public Task OpenThemeLinkAsync(string versionId) => _shell.OpenThemeLinkAsync(versionId);

    public void OpenUpdates()
    {
        _shell.Select(ShellSection.Install);
        ShowWindow();
    }
}
