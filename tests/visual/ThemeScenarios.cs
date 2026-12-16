using System.IO.Compression;
using System.Text.Json;
using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Community;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using static ChatGPTDesktopManager.App.Views.VisualHost;

namespace ChatGPTDesktopManager.App.Views;

internal sealed partial class VisualHost
{
    internal static SolidColorBrush Backdrop(ElementTheme theme)
    {
        var level = (byte)(theme == ElementTheme.Light ? 243 : 32);
        return new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, level, level, level));
    }

    private static async Task<List<ControlAction>> CheckActionsAsync(Window window, Grid surface, ShellPage previous,
        HashSet<string> inventory, List<object> observations)
    {
        surface.Children.Remove(previous);
        var actions = new List<ControlAction>();
        var commands = new List<string>();
        var previousTheme = surface.RequestedTheme;
        var trace = Path.Combine(_output, "step.txt");
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            surface.RequestedTheme = theme;
            var renderer = new ShellPage.BlockedRenderer { HoldFirstStart = true };
            var closed = 0;
            var shell = new ShellPage(window.AppWindow.Id, () => closed++, renderer) { RequestedTheme = theme };
            var data = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
            var page = shell.PrepareActions(data);
            var width = theme == ElementTheme.Light ? 1160 : 680;
            var scale = surface.XamlRoot.RasterizationScale;
            window.AppWindow.ResizeClient(new SizeInt32((int)(width * scale), (int)(720 * scale)));
            surface.Background = Backdrop(theme);
            surface.Children.Add(shell);
            await UntilAsync(() => page.IsLoaded && !page.ViewModel.IsBusy && Math.Abs(shell.ActualWidth - width) < 8,
                "Interactive fixture did not settle.");
            void Record(string stage) => Observe(shell, $"{theme}-{stage}", inventory, observations);
            var input = new ControlActions(surface, theme, actions, entry => File.AppendAllText(trace, entry + Environment.NewLine));
            Record("Empty");
            await input.CheckObstructionsAsync(surface, Children(page).OfType<RadioButton>().Single(b => b.Name == "TidepoolPalette"));
            await page.CheckAppearanceActionsAsync(input, renderer, theme, Record);
            await shell.CheckSectionActionsAsync(input, data, Record);
            await shell.CheckTrayAsync(input, renderer, theme, commands);
            await shell.CheckSessionActionsAsync(input, renderer, () => closed, Record);
            input.CheckNoDialog();
            surface.Children.Remove(shell);

            var fresh = new ShellPage.BlockedRenderer();
            var reopened = new ShellPage(window.AppWindow.Id, () => throw new InvalidDataException("Unexpected exit."),
                fresh) { RequestedTheme = theme };
            var restored = reopened.PrepareActions(data);
            surface.Children.Add(reopened);
            await UntilAsync(() => restored.IsLoaded && !restored.ViewModel.IsBusy &&
                restored.ViewModel.SelectedPalette == ThemePalette.Ember && restored.ViewModel.Selected is null &&
                Children(restored).OfType<RadioButton>().Any(r => r.Name == "EmberPalette" && r.IsChecked == true),
                "Last applied palette did not reopen as a local preview.");
            await Task.Delay(200);
            await SnapshotAsync(surface, $"{theme}-Reopened", (byte)(theme == ElementTheme.Light ? 243 : 32));
            Require(!reopened.ThemeRisk && fresh.Starts == 0 && fresh.ThemeWrites == 0,
                "Reopening a saved palette started an unsolicited session.");
            surface.Children.Remove(reopened);
        }
        surface.RequestedTheme = previousTheme;
        surface.Children.Add(previous);
        await UntilAsync(() => previous.IsLoaded, "Unable to resume the layout fixture.");
        File.WriteAllText(Path.Combine(_output, "theme-clicks.json"), JsonSerializer.Serialize(new
        {
            Language = _language, Scope = "Private WinUI. XAML hit tests and automation providers. Simulated external actions.",
            Actions = actions, TrayCommands = commands
        }));
        return actions;
    }
}

internal sealed class FixtureFiles : IThemeFilePicker
{
    internal static byte[] Archive(string id)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("manifest.json").Open())
            JsonSerializer.Serialize(entry, new { schemaVersion = 1, id, name = id, css = "body {font-family:system-ui}" });
        return bytes.ToArray();
    }

    public async Task<(Stream Content, string Name)?> OpenAsync(bool wallpaper)
    {
        if (!wallpaper)
            return (new MemoryStream(Archive("local"), writable: false), "local");

        // A portrait with distinct ends exposes a second, unintended crop in the preview control.
        const int width = 360, height = 640;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = (y * width + x) * 4;
            pixels[offset] = (byte)(220 - y / 4);
            pixels[offset + 1] = (byte)(170 + x / 6);
            pixels[offset + 2] = (byte)(50 + y / 4);
            pixels[offset + 3] = 255;
        }
        using var stream = new MemoryStream();
        using var output = stream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
        await encoder.FlushAsync();
        return (new MemoryStream(stream.ToArray(), writable: false), "Ocean");
    }
}

public sealed partial class ShellPage
{
    internal AppearancePage PrepareActions(string data)
    {
        var importer = new SafeThemeArchiveImporter();
        var store = new LocalThemeStore(Path.Combine(data, "Themes"), importer);
        var preferences = new LocalWallpaperTransparencyStore(data);
        var model = new AppearanceViewModel(new ThemeLibrary(importer, store), ThemeSession,
            transparencyStore: preferences, closeForEnable: _renderer.CloseForEnableAsync, paletteStore: preferences);
        ObserveSession(model);
        var catalog = new PrivateCatalog();
        var source = new CommunityThemeDownloadService("test", PrivateCatalog.Origin, catalog, catalog, importer, store, TimeProvider.System);
        var page = new AppearancePage(model, new FixtureFiles(), store, new CommunityThemesViewModel(source, model));
        _pages[ShellSection.Appearance] = page;
        Select(ShellSection.Appearance);
        return page;
    }

    internal async Task CheckTrayAsync(ControlActions input, BlockedRenderer renderer, ElementTheme theme,
        List<string> commands)
    {
        var shows = 0;
        var model = AppearanceModel!;
        var selected = renderer.Applied;
        void Run(string key, string? disabled = null)
        {
            var menu = MainWindow.CreateTrayCommands(this, () => shows++);
            Require(menu.Count == 5 && (disabled is null || !menu.Single(c => c.Text == Strings.Get(disabled)).Enabled),
                $"Wrong tray state {key}.");
            var command = menu.Single(c => c.Text == Strings.Get(key));
            Require(command.Enabled, $"Unavailable tray command {key}.");
            command.Execute();
            commands.Add($"{theme}/{key}");
        }

        Run("TrayOpen");
        await UntilAsync(() => shows == 1, "The tray Open command did not request the manager.");
        Run("ThemePause.Content", "ThemeResume.Content");
        await UntilAsync(() => renderer.Applied is null && model.SessionState == ThemeApplicationState.Paused && !model.IsBusy,
            "Tray pause failed.");
        Run("ThemeResume.Content", "ThemePause.Content");
        await UntilAsync(() => renderer.Applied == selected && model.SessionState == ThemeApplicationState.Applied && !model.IsBusy,
            "Tray resume changed the selected theme.");
        Run("ThemeRestore.Content");
        const string title = "ThemeRestoreTitle";
        await input.AnswerAsync(await input.DialogAsync(title), title, false, () => shows == 2 && renderer.Restores == 0);
        Run("TrayExit");
        await UntilAsync(() => shows == 3 && renderer.NormalExits == 1 && renderer.ForcedExits == 0 &&
            !ExitingThemeSession && ThemeRisk && ThemeNotice.IsOpen && renderer.Applied == selected,
            "The tray exit bypassed the safety warning.");
    }

    internal async Task CheckSessionActionsAsync(ControlActions input, BlockedRenderer renderer, Func<int> exits,
        Action<string> observe)
    {
        var page = (AppearancePage)_pages[ShellSection.Appearance];
        await UntilAsync(() => ThemeNotice.IsOpen && RestoreThemeButton.IsEnabled, "Missing live session warning.");
        var applied = renderer.Applied;
        await input.ScrollAsync(BodyScroll, 100);
        await input.ScrollAsync(BodyScroll, 0);
        const string restore = "ThemeRestoreTitle";
        await input.AnswerAsync(await input.OpenAsync(RestoreThemeButton, restore), restore, false,
            () => renderer.Restores == 0 && renderer.Applied == applied);
        await input.AnswerAsync(await input.OpenAsync(RestoreThemeButton, restore), restore, true,
            () => renderer.Restores == 1 && renderer.Applied is null && !page.ViewModel.IsBusy &&
                page.ViewModel.SessionStatusKey == "ThemeRestoredConnected" && ThemeNotice.IsOpen);
        observe("Restored");
        const string force = "ThemeForceExitTitle";
        await input.AnswerAsync(await input.OpenAsync(ForceExitButton, force), force, false,
            () => !ExitingThemeSession && renderer.ForcedExits == 0 && exits() == 0);
        await input.AnswerAsync(await input.OpenAsync(ForceExitButton, force), force, true,
            () => !ExitingThemeSession && renderer.ForcedExits == 1 && exits() == 0 && Navigation.IsEnabled &&
                ThemeNotice.Title?.ToString() == Strings.Get("ThemeForceExitFailed"));
        observe("FailedExit");
        await input.AnswerAsync(await input.OpenAsync(ForceExitButton, force), force, true,
            () => !ExitingThemeSession && renderer.ForcedExits == 2 && exits() == 1 && !ThemeRisk && !ThemeNotice.IsOpen);
    }
}
