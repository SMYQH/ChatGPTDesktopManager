using System.Globalization;
using System.Text.Json;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Packages;
using ManagerVisualTests;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

internal sealed partial class VisualHost
{
    private static bool _installed;

    private static async Task CheckInstalledAsync(Window window)
    {
        var report = Path.Combine(_output, "installed.json");
        var package = await Task.Run(InstalledPackage.Read);
        if (package is null)
        {
            File.WriteAllText(report, JsonSerializer.Serialize(new { Language = _language, Registered = false }));
            return;
        }

        var data = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        var services = new WindowsPackageServices();
        var simulation = new TestPackages(_ => throw new InvalidDataException("Unexpected package action."), data);
        var install = new InstallPage(simulation.Model(services.ReadInstalledVersionAsync),
            () => throw new InvalidDataException("Unexpected navigation."),
            () => throw new InvalidDataException("Opening ChatGPT is forbidden."),
            () => throw new InvalidDataException("Package selection is forbidden."));
        var theme = _language == "en-US" ? ElementTheme.Light : ElementTheme.Dark;
        var scroll = new ScrollViewer { Content = install, Padding = new Thickness(24) };
        var surface = new Grid { Background = Backdrop(theme), RequestedTheme = theme };
        surface.Children.Add(scroll);
        window.Content = surface;
        window.AppWindow.ResizeClient(new SizeInt32(1100, 820));
        window.AppWindow.Show(false);
        await UntilAsync(() => install.IsLoaded && install.ViewModel.IsInstallationKnown, "Installed version query failed.");
        var scale = surface.XamlRoot.RasterizationScale;
        window.AppWindow.ResizeClient(new SizeInt32((int)(1060 * scale), (int)(790 * scale)));
        await UntilAsync(() => Math.Abs(surface.ActualWidth - 1060) < 8, "Private registration window did not settle.");
        install.VerifyInstalled(package.Version);
        await SnapshotAsync(surface, "installed-package");
        var actions = new List<ControlAction>();
        var status = "NoVerifiedProcess";
        var process = await ChatGptProcesses.ReadAsync(CancellationToken.None);
        if (process is { StartTimes.Count: > 0, HasUnknownProcess: false, AccessDenied: false })
        {
            // Keep the real package/process queries. Remove every launch and termination path, even if
            // ChatGPT exits between the first process check and the manager's enable request.
            ChatGptProcessState? observed = null;
            var forbidden = false;
            InvalidDataException Block()
            {
                forbidden = true;
                return new InvalidDataException("Unexpected activation or exit attempt.");
            }
            using var renderer = new WindowsChatGptRendererSession(data, Path.Combine(data, "test-state.json"),
                readProcesses: async token => observed = await ChatGptProcesses.ReadAsync(token),
                findOfficialExecutable: _ => throw Block(), launch: (_, _, _) => throw Block(), forceClose: _ => throw Block());
            var importer = new SafeThemeArchiveImporter();
            var store = new LocalThemeStore(Path.Combine(data, "Themes"), importer);
            var model = new AppearanceViewModel(new ThemeLibrary(importer, store), new ThemeApplicationService(renderer),
                closeForEnable: () => throw Block());
            var page = new AppearancePage(model, new FixtureFiles(), store);
            scroll.Content = page;
            await UntilAsync(() => page.IsLoaded && !model.IsBusy, "Appearance did not load.");
            var input = new ControlActions(surface, theme, actions, _ => { });
            await page.CheckRunningAppAsync(input);
            Require(observed is { StartTimes.Count: > 0, HasUnknownProcess: false, AccessDenied: false } &&
                !forbidden && renderer.PortStatus == CdpPortStatus.Closed &&
                !File.Exists(Path.Combine(data, "renderer-restart.pending")), "Running ChatGPT was not verified or preflight mutated state.");
            await SnapshotAsync(surface, "installed-preflight");
            status = "BlockedAndDismissed";
        }
        Require(package == await Task.Run(InstalledPackage.Read), "ChatGPT registration changed during testing.");
        File.WriteAllText(report, JsonSerializer.Serialize(new
        {
            Language = _language, Registered = true, Family = PackageRelease.OfficialFamily, package.Version,
            Store = true, VersionDisplayed = true, ProcessCheck = status, Actions = actions
        }));
    }
}

public sealed partial class InstallPage
{
    internal void VerifyInstalled(string version)
    {
        UpdateLayout();
        Require(ViewModel.Installed == version && Summary.Visibility == Visibility.Visible &&
            Summary.Text == string.Format(CultureInfo.CurrentCulture, Strings.Get("PackageInstalledVersion"), version) &&
            Summary.ActualHeight > 0 && !Summary.IsTextTrimmed, "Installed version was not displayed.");
        Require(Maintenance.Visibility == Visibility.Visible &&
            new[] { OpenButton, ReinstallButton, UninstallButton }.All(button =>
                button.Visibility == Visibility.Visible && button.IsEnabled && button.ActualHeight > 0),
            "Installed ChatGPT commands were missing.");
    }
}

public sealed partial class AppearancePage
{
    internal async Task CheckRunningAppAsync(ControlActions input)
    {
        await input.SelectAsync(TidepoolPalette, "PreviewTidepool", () => ViewModel.SelectedPalette == ThemePalette.Tidepool);
        await input.ClickAsync(StartButton, "RunningChatGPT", () => ViewModel.CanForceCloseForEnable);
        CheckBlockedEnable();
        Require(SessionStatus.Visibility == Visibility.Visible && SessionStatus.Text == Strings.Get("ThemeAppMustExit"),
            "Missing localized guidance for running ChatGPT.");
        const string title = "ThemeCloseForEnableTitle";
        await input.AnswerAsync(await input.OpenAsync(CloseForEnableButton, title), title, false,
            () => !_dialogOpen && ViewModel.CanForceCloseForEnable && ViewModel.PortStatus == CdpPortStatus.Closed);
        input.CheckNoDialog();
        CheckBlockedEnable();
    }
}
