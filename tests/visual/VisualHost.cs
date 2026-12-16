using System.Diagnostics;
using System.Text.Json;
using ChatGPTDesktopManager.App.Navigation;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Community;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Core.Community;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Appearance;
using ManagerVisualTests;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ChatGPTDesktopManager.App.Views;

// This entry point replaces Program.cs in a private scratch build. No activation registration or tray service.
internal sealed partial class VisualHost : App
{
    private static readonly PrivateDesktop Desktop = new();
    private static readonly Stopwatch Elapsed = Stopwatch.StartNew();
    private static string _language = "";
    private static string _output = "";
    private static int _idleSeconds;
    private static int _code = 1;
    private Window? _fixture;

    private VisualHost() : base(null!, new AppActivationQueue()) { }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["en-US" or "zh-Hans" or "installed-en-US" or "installed-zh-Hans", _, _]
            || !int.TryParse(args[2], out _idleSeconds)
            || _idleSeconds is < 1 or > 3600 || ManagerDeployment.InstalledExecutable is not null)
            return 1;
        _installed = args[0].StartsWith("installed-", StringComparison.Ordinal);
        _language = _installed ? args[0]["installed-".Length..] : args[0];
        _output = args[1];
        try { Desktop.Enter(); }
        catch (InvalidOperationException) { return 2; }
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = _language;
            Microsoft.UI.Xaml.Application.Start(_ =>
            {
                var queue = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
                new VisualHost();
            });
            return _code;
        }
        catch (Exception error)
        {
            RecordError(error);
            return 1;
        }
    }

    private static void RecordError(Exception error)
    {
        var reason = error is InvalidDataException ? error.Message : error.GetType().Name;
        var frames = new StackTrace(error, false).GetFrames().Take(10)
            .Select(frame => frame.GetMethod()).Select(method => $"{method?.DeclaringType?.Name}.{method?.Name}");
        File.WriteAllText(Path.Combine(_output, "error.txt"), $"{reason} 0x{error.HResult:X8} {string.Join(" ", frames)}");
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var inventory = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(_output, "inventory.json")))!
                .ToHashSet(StringComparer.Ordinal);
            var observations = new List<object>();
            _fixture = new Window();
            Desktop.VerifyWindow(WinRT.Interop.WindowNative.GetWindowHandle(_fixture));
            if (_installed)
            {
                await CheckInstalledAsync(_fixture);
                _code = 0;
                return;
            }
            var shell = new ShellPage(_fixture.AppWindow.Id, () => throw new InvalidDataException("Unexpected exit."),
                new ShellPage.BlockedRenderer());
            var appearance = shell.PrepareVisualFixture(out var renderer);
            // RenderTargetBitmap omits the window's system backdrop. Paint a neutral base behind the XAML
            // so transparent navigation pixels remain legible in both light and dark report viewers.
            var surface = new Grid();
            surface.Children.Add(shell);
            _fixture.Content = surface;
            _fixture.AppWindow.ResizeClient(new SizeInt32(1200, 800));
            _fixture.AppWindow.Show(false);
            await UntilAsync(() => shell.IsLoaded && shell.ActualWidth > 0 && appearance.IsLoaded &&
                !appearance.ViewModel.IsBusy, "Private WinUI surface unavailable.");
            Require(Strings.Get("ThemeCloseForEnable.Content") == (_language == "en-US" ? "Force close ChatGPT" : "强制关闭 ChatGPT"),
                "The requested language did not load.");
            var ready = Elapsed.Elapsed.TotalMilliseconds;
            await appearance.CheckWallpaperAsync();
            await appearance.CheckLibraryLayoutAsync(_fixture);
            await appearance.ShowBlockedEnableAsync();
            appearance.CheckBlockedEnable();
            Observe(shell, "Blocked", inventory, observations);
            await SnapshotAsync(appearance, "blocked");
            var initialScale = shell.XamlRoot.RasterizationScale;
            _fixture.AppWindow.ResizeClient(new SizeInt32((int)(420 * initialScale), (int)(720 * initialScale)));
            await UntilAsync(() => Math.Abs(shell.ActualWidth - 420) < 8, "Narrow window did not settle.");
            await appearance.CheckConfirmationAsync(renderer.CompleteClose, stage => Observe(shell, stage, inventory, observations));
            Observe(shell, "Applied", inventory, observations);
            await SnapshotAsync(appearance, "applied");
            var slider = await appearance.CheckRapidSliderAsync(renderer);
            var records = new List<object>();
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            foreach (var width in new[] { 1160, 420 })
            {
                shell.RequestedTheme = theme;
                var level = (byte)(theme == ElementTheme.Light ? 243 : 32);
                surface.Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, level, level, level));
                var scale = shell.XamlRoot.RasterizationScale;
                _fixture.AppWindow.ResizeClient(new SizeInt32((int)(width * scale), (int)(720 * scale)));
                await Task.Delay(250);
                Require(Math.Abs(shell.ActualWidth - width) < 8, "Window resize did not settle.");
                records.Add(await shell.CheckWarningAsync(width, theme, CdpPortStatus.ClosureUnconfirmed));
                await SnapshotAsync(surface, $"{theme}-{width}-recovery", level);
                records.Add(await shell.CheckWarningAsync(width, theme, CdpPortStatus.Open));
                Observe(shell, $"{theme}-{width}", inventory, observations);
                await SnapshotAsync(surface, $"{theme}-{width}", level);
            }
            await shell.CheckLargeTextAsync();
            var pages = await shell.CheckPagesAsync(_fixture, stage => Observe(shell, stage, inventory, observations));
            shell.Select(ShellSection.Appearance);
            await UntilAsync(() => appearance.IsLoaded, "Appearance did not load again.");
            await appearance.CheckCatalogAsync(stage => Observe(shell, stage, inventory, observations));
            var actions = await CheckActionsAsync(_fixture, surface, shell, inventory, observations);
            var suspension = await MeasureSuspensionAsync(shell, appearance, _fixture);
            var exercised = actions.Select(action => action.Id).Where(inventory.Contains).Distinct().Order().ToArray();
            Require(exercised.All(id => inventory.Contains(id)), "An exercised control is missing from the inventory.");
            File.WriteAllText(Path.Combine(_output, "layout.json"),
                JsonSerializer.Serialize(new { Language = _language, FixtureReadyMs = ready, Checks = records,
                    Pages = pages, Slider = slider, Suspension = suspension, Controls = observations, Exercised = exercised }));
            _code = 0;
        }
        catch (Exception error) { RecordError(error); }
        finally
        {
            _fixture?.Close();
            Exit();
        }
    }

    private static void Observe(ShellPage shell, string stage, HashSet<string> inventory, List<object> observations)
    {
        shell.UpdateLayout();
        var buttons = new List<(string Id, double X, double Y, double Right, double Bottom)>();
        var fields = new Dictionary<string, (double Right, double Bottom)>();
        foreach (var element in Children(shell).OfType<FrameworkElement>())
        {
            var id = AutomationProperties.GetAutomationId(element);
            if (string.IsNullOrEmpty(id))
                id = element.Name;
            if (!inventory.Contains(id) || (id == "Feedback" && element is not InfoBar))
                continue;
            // No user-facing text, field values, paths, or dynamically generated identifiers.
            var laidOut = element.IsLoaded && element.ActualWidth > 0 && element.ActualHeight > 0;
            for (DependencyObject? parent = element; parent is UIElement item; parent = VisualTreeHelper.GetParent(parent))
                laidOut &= item.Visibility == Visibility.Visible;
            var origin = laidOut ? element.TransformToVisual(shell).TransformPoint(new Point()) : default;
            if (laidOut && id is "ScheduleMode" or "CacheDirectoryInput" or "ThemeList")
                fields[id] = (origin.X + element.ActualWidth, origin.Y + element.ActualHeight);
            if (laidOut && id == "WallpaperPreview" && fields.TryGetValue("ThemeList", out var list))
                Require(shell.ActualWidth < 900 ? origin.Y >= list.Bottom + 7 : origin.X >= list.Right + 7,
                    $"{stage} wallpaper preview overlapped the library or used the wrong column.");
            if (laidOut && element is Button or HyperlinkButton)
            {
                var button = (Control)element;
                var right = origin.X + element.ActualWidth;
                var bottom = origin.Y + element.ActualHeight;
                Require(origin.X >= -1 && right <= shell.ActualWidth + 1, $"{stage} clipped {id} horizontally.");
                Require(!Children(button).OfType<TextBlock>().Any(t => t.IsTextTrimmed), $"{stage} trimmed {id}.");
                if (button.IsEnabled)
                {
                    var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
                    Require(button.IsTabStop && button.IsHitTestVisible && !string.IsNullOrWhiteSpace(peer?.GetName()) &&
                        peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider, $"{stage} inaccessible button {id}.");
                }
                // Body controls can scroll behind the fixed warning. Compare only the painted rectangles.
                var top = origin.Y;
                for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                {
                    if (parent is not ScrollViewer viewport)
                        continue;
                    var y = viewport.TransformToVisual(shell).TransformPoint(new Point()).Y;
                    top = Math.Max(top, y);
                    bottom = Math.Min(bottom, y + viewport.ActualHeight);
                }
                if (bottom > top)
                {
                    foreach (var other in buttons)
                        Require(origin.X >= other.Right - 1 || right <= other.X + 1 ||
                            top >= other.Bottom - 1 || bottom <= other.Y + 1, $"{stage} overlapping {other.Id} and {id}.");
                    buttons.Add((id, origin.X, top, right, bottom));
                }
                var (field, wideAt) = id switch
                {
                    "Save" => ("ScheduleMode", 720),
                    "BrowseCacheFolder" => ("CacheDirectoryInput", 640),
                    _ => (null, 0)
                };
                if (field is not null && fields.TryGetValue(field, out var box))
                    Require(shell.ActualWidth < wideAt ? origin.Y >= box.Bottom + 7 : origin.X >= box.Right + 7,
                        $"{stage} unexpected field layout for {id} at width {shell.ActualWidth}.");
            }
            observations.Add(new
            {
                Stage = stage, Id = id, Kind = element.GetType().Name, LaidOut = laidOut, Enabled = (element as Control)?.IsEnabled,
                HitTest = element.IsHitTestVisible, TabStop = element.IsTabStop,
                Selected = (element as NavigationViewItem)?.IsSelected,
                X = Math.Round(origin.X, 1), Y = Math.Round(origin.Y, 1),
                Width = laidOut ? Math.Round(element.ActualWidth, 1) : 0,
                Height = laidOut ? Math.Round(element.ActualHeight, 1) : 0
            });
        }
    }

    internal static void Toggle(CheckBox box)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(box);
        if (!box.IsEnabled || !box.IsTabStop || peer?.GetPattern(PatternInterface.Toggle) is not IToggleProvider toggle)
            throw new InvalidDataException("Expected an enabled, keyboard-accessible toggle.");
        toggle.Toggle();
    }

    private static async Task<object> MeasureSuspensionAsync(ShellPage shell, AppearancePage page, Window window)
    {
        shell.Select(ShellSection.Appearance);
        await UntilAsync(() => page.IsLoaded && page.HasFixturePreview, "Preview unavailable after navigation.");
        using var process = Process.GetCurrentProcess();
        object Sample()
        {
            process.Refresh();
            return new { Ms = Elapsed.ElapsedMilliseconds, CpuMs = process.TotalProcessorTime.TotalMilliseconds,
                PrivateBytes = process.PrivateMemorySize64, WorkingBytes = process.WorkingSet64, Handles = process.HandleCount };
        }
        var before = Sample();
        const int cycles = 60;
        var previews = new List<WeakReference>();
        var batches = new List<object>();
        for (var i = 0; i < cycles; i++)
        {
            previews.Add(page.PreviewReference);
            shell.SetPreviewSuspended(true);
            Require(!page.HasFixturePreview, "Suspended preview retained its image.");
            shell.SetPreviewSuspended(false);
            await UntilAsync(() => page.HasFixturePreview, "Preview did not resume.");
            if ((i + 1) % 10 == 0)
                batches.Add(Sample());
        }
        var after = Sample();
        shell.SetPreviewSuspended(true);
        window.AppWindow.Hide();
        await Task.Delay(500);
        var samples = new List<object> { Sample() };
        var cpu = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        for (var left = _idleSeconds; left > 0; left -= 30)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(left, 30)));
            Require(!page.HasFixturePreview, "Hidden window recreated its preview.");
            samples.Add(Sample());
        }
        var cpuPercent = 100 * (process.TotalProcessorTime - cpu).TotalSeconds /
            watch.Elapsed.TotalSeconds / Environment.ProcessorCount;
        // Keep the unforced idle measurements above. Only the test process forces collection to check for rooted images.
        await Task.Run(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });
        await Task.Delay(200);
        var alive = previews.Count(p => p.IsAlive);
        Require(alive <= 1, $"Suspended preview retained {alive} of {cycles} old image sources.");
        return new { Scope = "Hidden private WinUI fixture. No tray service or live renderer.", Cycles = cycles,
            Before = before, Batches = batches, After = after, Idle = samples, IdleSeconds = _idleSeconds,
            CpuPercent = Math.Round(cpuPercent, 3), AfterTestCollection = Sample(), RetainedPreviewSources = alive };
    }

    internal static void Require(bool value, string reason)
    {
        if (!value)
            throw new InvalidDataException(reason);
    }

    internal static async Task UntilAsync(Func<bool> predicate, string reason)
    {
        var watch = Stopwatch.StartNew();
        while (!predicate() && watch.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(50);
        Require(predicate(), reason);
    }

    internal static IEnumerable<DependencyObject> Children(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var nested in Children(child))
                yield return nested;
        }
    }

    internal static async Task SnapshotAsync(UIElement target, string name, byte? backdrop = null)
    {
        var render = new RenderTargetBitmap();
        await render.RenderAsync(target);
        var buffer = await render.GetPixelsAsync();
        using var reader = DataReader.FromBuffer(buffer);
        var pixels = new byte[buffer.Length];
        reader.ReadBytes(pixels);
        Require(render.PixelWidth > 100 && render.PixelHeight > 80 && pixels.Distinct().Take(16).Count() == 16,
            "WinUI snapshot was empty.");
        if (backdrop is { } level)
        {
            var contrasting = 0;
            var matching = 0;
            for (var index = 0; index < pixels.Length; index += 4)
            {
                if (pixels[index + 3] != 255)
                    throw new InvalidDataException("Incomplete background in the private window snapshot.");
                var difference = Math.Abs(pixels[index + 1] - level);
                if (difference <= 1) matching++;
                if (difference > 90) contrasting++;
            }
            Require(matching >= pixels.Length / 400 && contrasting >= pixels.Length / 4000,
                "The private window snapshot is blank or has the wrong theme.");
        }
        else
        {
            // Cropped pages and dialogs do not include the shell's background. Composite their
            // premultiplied pixels on the same neutral base for PNG viewers with a white canvas.
            var baseColor = target is FrameworkElement { ActualTheme: ElementTheme.Dark } ? 32 : 243;
            for (var index = 0; index < pixels.Length; index += 4)
            {
                if (pixels[index + 3] == 255)
                    continue;
                var contribution = (baseColor * (255 - pixels[index + 3]) + 127) / 255;
                for (var channel = 0; channel < 3; channel++)
                    pixels[index + channel] = (byte)Math.Min(255, pixels[index + channel] + contribution);
                pixels[index + 3] = 255;
            }
        }
        await using var file = new FileStream(Path.Combine(_output, name + ".png"), FileMode.CreateNew, FileAccess.Write);
        using var output = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)render.PixelWidth,
            (uint)render.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
    }
}

public sealed partial class AppearancePage
{
    internal bool HasFixturePreview => WallpaperPreview.Source is not null;
    internal WeakReference PreviewReference => new(WallpaperPreview.Source);

    internal Task CheckCatalogAsync(Action<string> observe) => _community!.CheckCatalogAsync(observe);

    internal static void Invoke(Button button)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        if (!button.IsEnabled || button.Visibility != Visibility.Visible ||
            peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider provider)
            throw new InvalidDataException("Expected an enabled WinUI button with an invoke provider.");
        provider.Invoke();
    }

    internal async Task CheckWallpaperAsync()
    {
        using var stream = new MemoryStream();
        using var output = stream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        const int width = 640, height = 360;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = (y * width + x) * 4;
            pixels[index] = (byte)(130 + x / 6);
            pixels[index + 1] = (byte)(50 + y / 2);
            pixels[index + 2] = (byte)(10 + x / 6);
            pixels[index + 3] = 255;
        }
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Position = 0;
        await ViewModel.ImportAsync(stream, "Fixture", true, CancellationToken.None);
        await VisualHost.UntilAsync(() => WallpaperPreview.Source is not null, "Preview did not load.");
        SetPreviewSuspended(true);
        VisualHost.Require(WallpaperPreview.Source is null && PreviewFrame.Visibility == Visibility.Collapsed,
            "Tray suspension did not release the preview.");
        SetPreviewSuspended(false);
        await VisualHost.UntilAsync(() => WallpaperPreview.Source is not null, "Preview did not resume.");
        TransparencySlider.Value = 63;
        await FlushPendingTransparencyAsync();
        VisualHost.Require(ViewModel.Transparency == 63 && TransparencyValue.Text.Contains("63"), "Tint label did not refresh.");
        Invoke(TransparencyResetButton);
        await VisualHost.UntilAsync(() => ViewModel.FollowsDefault && !TransparencyResetButton.IsEnabled,
            "Reset did not follow the default transparency.");
        TransparencySlider.Value = 63;
        await FlushPendingTransparencyAsync();
        var previous = ViewModel.Themes;
        Invoke(RefreshLibraryButton);
        await VisualHost.UntilAsync(() => !ReferenceEquals(previous, ViewModel.Themes) && !ViewModel.IsBusy &&
            HasFixturePreview && !ViewModel.IsTransparencyLoading, "Refresh did not restore the selected wallpaper.");
        VisualHost.Require(ViewModel.Transparency == 63, "Refresh lost the stored transparency.");
    }

    internal async Task<object> CheckRapidSliderAsync(ShellPage.BlockedRenderer renderer)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(TransparencySlider);
        if (!TransparencySlider.IsEnabled || peer?.GetPattern(PatternInterface.RangeValue) is not IRangeValueProvider slider)
            throw new InvalidDataException("Missing slider range provider.");
        VisualHost.Require(renderer.LastTheme == ViewModel.Selected?.Id && renderer.LastTransparency == 63,
            "Retry did not apply the selected wallpaper and transparency.");
        var fullWrites = renderer.ThemeWrites;
        var tintWrites = renderer.TintWrites;
        var elapsed = Stopwatch.StartNew();
        for (var value = 5; value <= 36; value++)
            slider.SetValue(value);
        var dispatch = elapsed.Elapsed.TotalMilliseconds;
        await VisualHost.UntilAsync(() => renderer.TintWrites > tintWrites && !ViewModel.IsBusy, "Slider changes did not settle.");
        var settled = elapsed.Elapsed.TotalMilliseconds;
        await Task.Delay(300);
        VisualHost.Require(renderer.ThemeWrites == fullWrites && renderer.TintWrites == tintWrites + 1 &&
            renderer.LastTransparency == 36 && TransparencyValue.Text.Contains("36"), "Rapid input repeated writes or lost the last value.");
        return new { Changes = 32, DispatchMs = dispatch, SettledMs = settled,
            ThemeWrites = renderer.ThemeWrites - fullWrites, TintWrites = renderer.TintWrites - tintWrites };
    }

    internal async Task ShowBlockedEnableAsync()
    {
        Invoke(StartButton);
        await VisualHost.UntilAsync(() => ViewModel.CanForceCloseForEnable, "Enable did not detect the simulated running app.");
        await Task.Delay(150);
    }

    internal async Task CheckConfirmationAsync(Action<ChatGptCloseResult> finishClose, Action<string> observe)
    {
        ContentDialog? Dialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
            .Where(p => p.IsOpen && p.Child is not null)
            .SelectMany(p => VisualHost.Children(p.Child).Prepend(p.Child)).OfType<ContentDialog>().FirstOrDefault();
        foreach (var response in new ChatGptCloseResult?[] { null, ChatGptCloseResult.AccessDenied, ChatGptCloseResult.Exited })
        {
            Invoke(CloseForEnableButton);
            await VisualHost.UntilAsync(() => _dialogOpen, "Confirmation did not open.");
            await VisualHost.UntilAsync(() => Dialog() is not null, "Expected the pre-enable confirmation.");
            var dialog = Dialog()!;
            VisualHost.Require(dialog.DefaultButton == ContentDialogButton.Close &&
                dialog.Title?.ToString() == Strings.Get("ThemeCloseForEnableTitle"), "Incorrect confirmation or default action.");
            var buttons = VisualHost.Children(dialog).OfType<Button>().ToArray();
            var primary = buttons.Single(b => b.Name == "PrimaryButton");
            if (response is null)
            {
                await Task.Delay(250);
                await VisualHost.SnapshotAsync(dialog, "confirmation");
                VisualHost.Require(!VisualHost.Children(primary).OfType<TextBlock>().Any(t => t.IsTextTrimmed),
                    "Confirmation action is truncated.");
                Invoke(buttons.Single(b => b.Name == "CloseButton"));
            }
            else
            {
                Invoke(primary);
                await VisualHost.UntilAsync(() => ViewModel.SessionStatusKey == "ThemeClosingForEnable",
                    "Missing progress while closing.");
                VisualHost.Require(ViewModel.IsBusy && !ViewModel.CanCancel && !StartButton.IsEnabled &&
                    CloseForEnableButton.Visibility == Visibility.Collapsed && SessionProgress.IsActive,
                    "Close action allowed duplicate requests or did not show progress.");
                observe("Closing");
                finishClose(response.Value);
            }
            await VisualHost.UntilAsync(() => !_dialogOpen && !ViewModel.IsBusy, "Confirmation did not complete.");
            if (response != ChatGptCloseResult.Exited)
                CheckBlockedEnable();
            if (response == ChatGptCloseResult.AccessDenied)
            {
                VisualHost.Require(SessionStatus.Text == Strings.Get("ThemeCloseDenied") && !SessionProgress.IsActive,
                    "The retry guidance was missing.");
                observe("AccessDenied");
                await VisualHost.SnapshotAsync(this, "retry");
            }
        }
        await VisualHost.UntilAsync(() => ViewModel.SessionState == ThemeApplicationState.Applied,
            "Confirmed close did not continue to apply.");
        VisualHost.Require(CloseForEnableButton.Visibility == Visibility.Collapsed && PauseButton.IsEnabled,
            "Post-enable actions are inconsistent.");
        Invoke(PauseButton);
        await VisualHost.UntilAsync(() => ResumeButton.IsEnabled, "Pause failed.");
        observe("Paused");
        Invoke(ResumeButton);
        await VisualHost.UntilAsync(() => PauseButton.IsEnabled, "Resume failed.");
    }

    internal void CheckBlockedEnable()
    {
        VisualHost.Require(CloseForEnableButton.Visibility == Visibility.Visible && CloseForEnableButton.IsEnabled
            && StartButton.Visibility == Visibility.Visible && ApplyButton.Visibility == Visibility.Collapsed,
            "Missing in-place pre-enable close action.");
        VisualHost.Require(CloseForEnableButton.Content?.ToString() == Strings.Get("ThemeCloseForEnable.Content"),
            "Pre-enable action localization mismatch.");
    }
}

public sealed partial class SettingsPage
{
    internal async Task CheckDraftAsync(Action<string> observe)
    {
        await VisualHost.UntilAsync(() => ViewModel.HasLoadedDownloads && !ViewModel.IsBusy, "Test preferences unavailable.");
        var resume = ViewModel.Resume;
        var keep = ViewModel.KeepPackage;
        VisualHost.Toggle(ResumeDownloads);
        VisualHost.Toggle(KeepPackage);
        await VisualHost.UntilAsync(() => ViewModel.Resume != resume && ViewModel.KeepPackage != keep &&
            UndoButton.Visibility == Visibility.Visible && SaveButton.IsEnabled, "Settings draft missing.");
        observe("DownloadDraft");
        AppearancePage.Invoke(UndoButton);
        await VisualHost.UntilAsync(() => !ViewModel.HasChanges && !SaveButton.IsEnabled &&
            ResumeDownloads.IsChecked == resume && KeepPackage.IsChecked == keep, "Undo did not revert both settings.");
    }
}

public sealed partial class DiagnosticsPage
{
    internal async Task CheckFilterAsync(Action<string> observe)
    {
        await VisualHost.UntilAsync(() => !ViewModel.IsBusy, "Diagnostics are busy.");
        var original = ViewModel.IssuesOnly;
        VisualHost.Toggle(IssueFilter);
        await VisualHost.UntilAsync(() => ViewModel.IssuesOnly != original, "Diagnostics filter did not change.");
        observe("FilterChanged");
        VisualHost.Toggle(IssueFilter);
        await VisualHost.UntilAsync(() => ViewModel.IssuesOnly == original, "Diagnostics filter did not revert.");
        var refresh = VisualHost.Children(this).OfType<Button>()
            .Single(b => AutomationProperties.GetAutomationId(b) == "RefreshDiagnostics");
        var started = false;
        void OnRefreshStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ViewModel.IsBusy) && ViewModel.IsBusy)
                started = true;
        }
        ViewModel.PropertyChanged += OnRefreshStateChanged;
        try
        {
            AppearancePage.Invoke(refresh);
            await VisualHost.UntilAsync(() => started && !ViewModel.IsBusy && ViewModel.Status == DiagnosticStatus.None,
                "Diagnostics refresh failed.");
        }
        finally { ViewModel.PropertyChanged -= OnRefreshStateChanged; }
    }
}

public sealed partial class CommunityThemesPage
{
    internal async Task CheckCatalogAsync(Action<string> observe)
    {
        AppearancePage.Invoke(LoadButton);
        await VisualHost.UntilAsync(() => ViewModel.IsBusy && CancelButton.Visibility == Visibility.Visible,
            "Catalog progress missing.");
        observe("CatalogLoading");
        AppearancePage.Invoke(CancelButton);
        await VisualHost.UntilAsync(() => !ViewModel.IsBusy && ViewModel.StatusKey == "CommunityCanceled",
            "Catalog cancellation failed.");
        AppearancePage.Invoke(LoadButton);
        await VisualHost.UntilAsync(() => !ViewModel.IsBusy && CommunityList.Items.Count > 0,
            "Catalog retry failed.");
        CommunityList.SelectedIndex = 0;
        await VisualHost.UntilAsync(() => ImportButton.IsEnabled, "Catalog selection did not enable import.");
        observe("CatalogReady");
    }
}

public sealed partial class UpdatesPage
{
    internal void PrepareInstalledFixture(Microsoft.UI.WindowId windowId)
    {
        PreparePortableCards();
        // Keep maintenance visible on machines without ChatGPT. No deployment command may run here.
        var packages = new InstallViewModel(_ => throw new InvalidDataException("Unexpected package check."),
            () => throw new InvalidDataException("Unexpected package operation."), new UninstallChatGpt(new NoDeployment()),
            readInstalledVersion: _ => Task.FromResult<Version?>(new Version(1, 0, 0, 0)),
            reinstall: _ => throw new InvalidDataException("Unexpected reinstall."));
        Package.Content = new InstallPage(packages, windowId, () => throw new InvalidDataException("Unexpected navigation."));
    }

    private sealed class NoDeployment : IChatGptPackageInstaller
    {
        public Task<PackageOperationStatus> InstallAsync(string verifiedPackagePath, PackageRelease release,
            CancellationToken cancellationToken, Func<CancellationToken, Task<PackageOperationStatus?>>? checkDeployment = null) =>
            throw new InvalidDataException("Unexpected installation.");

        public Task<PackageOperationStatus> UninstallAsync(bool removeAppData, CancellationToken cancellationToken) =>
            throw new InvalidDataException("Unexpected removal.");
    }
}

public sealed partial class ShellPage
{
    internal AppearancePage PrepareVisualFixture(out BlockedRenderer renderer)
    {
        ((UpdatesPage)_pages[ShellSection.Install]).PrepareInstalledFixture(_windowId);
        var importer = new SafeThemeArchiveImporter();
        var data = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        var store = new LocalThemeStore(Path.Combine(data, "Themes"), importer);
        renderer = new BlockedRenderer();
        var model = new AppearanceViewModel(new ThemeLibrary(importer, store), new ThemeApplicationService(renderer),
            transparencyStore: new LocalWallpaperTransparencyStore(data), closeForEnable: renderer.CloseAsync);
        var catalog = new PrivateCatalog();
        var source = new CommunityThemeDownloadService("test", PrivateCatalog.Origin, catalog, catalog, importer, store, TimeProvider.System);
        var page = new AppearancePage(model, new ThemeFilePicker(_windowId), store, new CommunityThemesViewModel(source, model));
        _pages[ShellSection.Appearance] = page;
        Select(ShellSection.Appearance);
        return page;
    }

    internal async Task<object> CheckWarningAsync(int width, ElementTheme theme, CdpPortStatus status)
    {
        // Show the production InfoBar over a normal manager page without starting a renderer or opening a port.
        Select(ShellSection.Appearance);
        SectionContent.MinHeight = 1000;
        RefreshThemeNotice(status);
        var expected = status == CdpPortStatus.Open ? "ThemePortWarning.Text" : "ThemeRecoveryWarning";
        VisualHost.Require(ThemeNotice.Message == Strings.Get(expected), $"Wrong warning for {status}.");
        await Task.Delay(200);
        UpdateLayout();
        var first = RestoreThemeButton.TransformToVisual(ThemeNotice).TransformPoint(new Point());
        var last = ForceExitButton.TransformToVisual(ThemeNotice).TransformPoint(new Point());
        var bottom = ThemeNotice.ActualHeight - Math.Max(first.Y + RestoreThemeButton.ActualHeight,
            last.Y + ForceExitButton.ActualHeight);
        var right = ThemeNotice.ActualWidth - Math.Max(first.X + RestoreThemeButton.ActualWidth,
            last.X + ForceExitButton.ActualWidth);
        var wrapped = last.Y > first.Y;
        var gap = wrapped ? last.Y - first.Y - RestoreThemeButton.ActualHeight
            : last.X - first.X - RestoreThemeButton.ActualWidth;
        VisualHost.Require(ThemeNotice.IsOpen && ForceExitButton.ActualHeight > 0 && RestoreThemeButton.ActualHeight > 0
            && bottom >= 15 && right >= 15 && gap >= 7 && (width == 420 ? wrapped : !wrapped),
            $"Warning layout at {width}. Bottom {bottom}, right {right}, gap {gap}, wrapped {wrapped}.");
        var message = VisualHost.Children(ThemeNotice).OfType<TextBlock>().Single(block => block.Name == "Message");
        var textGap = first.Y - message.TransformToVisual(ThemeNotice).TransformPoint(new Point()).Y - message.ActualHeight;
        VisualHost.Require(textGap is >= 8 and <= 22, $"Unexpected message spacing {textGap}.");
        var y = ThemeNotice.TransformToVisual(this).TransformPoint(new Point()).Y;
        BodyScroll.ChangeView(null, BodyScroll.ScrollableHeight, null, true);
        await Task.Delay(100);
        var offset = BodyScroll.VerticalOffset;
        VisualHost.Require(offset > 0 && ThemeNotice.TransformToVisual(this).TransformPoint(new Point()).Y == y,
            "Warning moved with the body.");
        BodyScroll.ChangeView(null, 0, null, true);
        await Task.Delay(100);
        return new { Width = width, Theme = theme.ToString(), Status = status.ToString(), Scale = XamlRoot.RasterizationScale,
            Bottom = bottom, Right = right, Gap = gap, TextGap = textGap, Wrapped = wrapped, VerticalOffset = offset };
    }

    internal async Task CheckLargeTextAsync()
    {
        RestoreThemeButton.FontSize = ForceExitButton.FontSize = 24;
        await Task.Delay(150);
        VisualHost.Require(ForceExitButton.ActualHeight > 45 && WarningViewport.ActualHeight <= ActualHeight * 0.61
            && BodyScroll.ActualHeight > 0, "Large-text warning is not reachable.");
        SectionContent.MinHeight = 0;
    }

    internal async Task<object[]> CheckPagesAsync(Window window, Action<string> observe)
    {
        await PrepareDisplayPagesAsync();
        SetNotice(ThemeNotice, false);
        var timings = new List<object>();
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        // At 680 DIPs the cache action is beside its field while scheduling and maintenance still stack.
        foreach (var width in theme == ElementTheme.Light ? new[] { 420, 680, 1160 } : new[] { 1160, 680, 420 })
        {
            RequestedTheme = theme;
            if (window.Content is Grid surface)
                surface.Background = VisualHost.Backdrop(theme);
            var scale = XamlRoot.RasterizationScale;
            window.AppWindow.ResizeClient(new SizeInt32((int)(width * scale), (int)(720 * scale)));
            await Task.Delay(200);
            VisualHost.Require(Math.Abs(ActualWidth - width) < 8, "Manager page resize did not settle.");
            foreach (var section in _viewModel.Sections)
            {
                var clock = Stopwatch.StartNew();
                Select(section);
                await VisualHost.UntilAsync(() => SectionContent.Content is FrameworkElement { IsLoaded: true, ActualWidth: > 0 }
                    && Heading.Text == Strings.Get(section.ToString()), "Manager page failed to load.");
                timings.Add(new { Section = section.ToString(), Width = width, Theme = theme.ToString(),
                    ReadyMs = clock.Elapsed.TotalMilliseconds });
                await Task.Delay(200);
                observe($"{section}-{theme}-{width}");
                if (SectionContent.Content is AppearancePage colors)
                    colors.CheckSwatches(theme);
                if (width != 680)
                    await VisualHost.SnapshotAsync(window.Content, $"{section}-{theme}-{width}", (byte)(theme == ElementTheme.Light ? 243 : 32));
                if (section == ShellSection.Install)
                {
                    var help = VisualHost.Children(this).OfType<FrameworkElement>().Single(item => item.Name == "MaintenanceText");
                    var actions = VisualHost.Children(this).OfType<FrameworkElement>().Single(item => item.Name == "MaintenanceActions");
                    VisualHost.Require(help.ActualWidth > 0 && actions.ActualWidth > 0, "Missing maintenance layout.");
                    var text = help.TransformToVisual(this).TransformPoint(new Point());
                    var row = actions.TransformToVisual(this).TransformPoint(new Point());
                    VisualHost.Require(width < 820 ? row.Y >= text.Y + help.ActualHeight + 7 :
                        row.X >= text.X + help.ActualWidth + 11, "Maintenance actions did not adapt after navigation.");
                }
                if (theme != ElementTheme.Dark || width != 420)
                    continue;
                if (SectionContent.Content is SettingsPage settings)
                    await settings.CheckDraftAsync(observe);
                if (SectionContent.Content is DiagnosticsPage diagnostics)
                    await diagnostics.CheckFilterAsync(observe);
            }
        }
        return timings.ToArray();
    }

    private sealed class PrivateCatalog : ICommunityThemeCatalog, ICommunityThemeTransport
    {
        internal static readonly Uri Origin = new("https://fixtures.invalid/");
        private readonly byte[] _archive = FixtureFiles.Archive("example");
        private bool _first = true;
        public async Task<CommunityCatalog> GetAsync(CancellationToken cancellationToken)
        {
            if (_first)
            {
                _first = false;
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return new CommunityCatalog(DateTimeOffset.UtcNow.AddHours(1), [
                new CommunityThemeEntry("example", "ver_1", "Fixture", "test", new Uri(Origin, "ver_1.zip"),
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_archive)), _archive.Length,
                    true, ThemeManifest.CurrentSchema)
            ]);
        }

        public Task<int> ReadPackageAsync(Uri fixedPackageUri, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            VisualHost.Require(fixedPackageUri == new Uri(Origin, "ver_1.zip"), "Unexpected catalog entry.");
            _archive.CopyTo(buffer);
            return Task.FromResult(_archive.Length);
        }
    }

    internal sealed class BlockedRenderer : IChatGptSessionLifetime
    {
        public event EventHandler? RecoveryStateChanged;
        public event EventHandler? ConnectionLost { add { } remove { } }
        public int ForcedExits { get; private set; }
        public int NormalExits { get; private set; }
        public int Starts { get; private set; }
        public int Restores { get; private set; }
        public bool HoldFirstStart { get; set; }
        public Task<ChatGptCloseResult> CloseForEnableAsync() => CloseAsync();
        public Task<RendererRestoreResult> PrepareForExitAsync(bool forceClose)
        {
            if (!forceClose)
            {
                NormalExits++;
                return Task.FromResult(new RendererRestoreResult(false, PortStatus));
            }
            if (++ForcedExits == 1)
                return Task.FromResult(new RendererRestoreResult(false, PortStatus));
            PortStatus = CdpPortStatus.Closed;
            RecoveryStateChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(new RendererRestoreResult(true, PortStatus));
        }
        private bool _closed;
        private TaskCompletionSource<ChatGptCloseResult>? _pending;
        public CdpPortStatus PortStatus { get; private set; }
        public async Task<ChatGptCloseResult> CloseAsync()
        {
            VisualHost.Require(!_closed && _pending is null, "Repeated close.");
            _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = await _pending.Task;
            _closed = result == ChatGptCloseResult.Exited;
            _pending = null;
            return result;
        }
        public void CompleteClose(ChatGptCloseResult result) => _pending!.SetResult(result);
        public Task<RendererConnectionResult> StartAsync(CancellationToken token, bool useWallpaperProfile = false)
        {
            Starts++;
            VisualHost.Require(!useWallpaperProfile, "Expected the current profile.");
            if (HoldFirstStart)
            {
                HoldFirstStart = false;
                return WaitForCancelAsync(token);
            }
            if (_closed)
            {
                PortStatus = CdpPortStatus.Open;
                RecoveryStateChanged?.Invoke(this, EventArgs.Empty);
            }
            return Task.FromResult(new RendererConnectionResult(_closed ? CdpCapability.Started : CdpCapability.AppMustExit, PortStatus));
        }
        private static async Task<RendererConnectionResult> WaitForCancelAsync(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidDataException("Missing cancellation.");
        }
        public ValidatedTheme? Applied { get; private set; }
        public int ThemeWrites { get; private set; }
        public int TintWrites { get; private set; }
        public string? LastTheme { get; private set; }
        public int LastTransparency { get; private set; }
        public Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency, CancellationToken token)
        {
            ThemeWrites++;
            Applied = theme;
            LastTheme = theme?.Manifest.Id;
            LastTransparency = transparency;
            return Task.FromResult(ThemeChangeResult.Completed);
        }
        public Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken token, ThemePalette? palette = null) => Task.FromResult(true);
        public Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken token)
        {
            TintWrites++;
            LastTransparency = transparency;
            return Task.FromResult(ThemeChangeResult.Completed);
        }
        public Task<RendererRestoreResult> RestoreAsync(CancellationToken token)
        {
            Restores++;
            Applied = null;
            return Task.FromResult(new RendererRestoreResult(true, PortStatus));
        }
    }
}
