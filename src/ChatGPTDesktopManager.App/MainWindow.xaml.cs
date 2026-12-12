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
        AppWindow.Closing += (_, args) => args.Cancel = !CanCloseAfterSaving();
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

    private void ShowWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private IReadOnlyList<TrayCommand> TrayCommands()
    {
        var model = _shell.AppearanceModel;
        var available = model is { IsBusy: false, PortStatus: CdpPortStatus.Open };
        return
        [
            new(Strings.Get("TrayOpen"), true, () => DispatcherQueue.TryEnqueue(ShowWindow)),
            new(Strings.Get("ThemePause.Content"), available && model?.SessionState == ThemeApplicationState.Applied,
                () => DispatcherQueue.TryEnqueue(async () => await model!.PauseAsync())),
            new(Strings.Get("ThemeResume.Content"), available && model?.SessionState == ThemeApplicationState.Paused,
                () => DispatcherQueue.TryEnqueue(async () => await model!.ResumeAsync())),
            new(Strings.Get("ThemeRestore.Content"), model?.IsBusy != true, () => DispatcherQueue.TryEnqueue(async () =>
            {
                ShowWindow();
                await _shell.RestoreAppearanceAsync();
            })),
            new(Strings.Get("TrayExit"), true, () => DispatcherQueue.TryEnqueue(() =>
            {
                ShowWindow();
                if (CanCloseAfterSaving())
                    Close();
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
