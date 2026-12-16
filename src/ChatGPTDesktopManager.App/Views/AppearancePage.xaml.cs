using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Core.Community;
using ChatGPTDesktopManager.Windows.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ChatGPTDesktopManager.App.Views;

public sealed partial class AppearancePage : Page
{
    private readonly IThemeFilePicker _picker;
    private readonly LocalThemeStore _store;
    private readonly CommunityThemesPage? _community;
    private CancellationTokenSource? _preview;
    private XamlRoot? _previewRoot;
    private double _previewScale;
    private bool _previewSuspended;
    private bool _pickerOpen;
    private bool _loadedOnce;
    private bool _dialogOpen;
    private readonly DispatcherTimer _transparencyTimer;
    private readonly string _defaultTransparencyFormat = Strings.Get("ThemeTransparencyDefault");
    private readonly string _customTransparencyFormat = Strings.Get("ThemeTransparencyValue");
    private bool _updatingSlider;

    public AppearancePage(AppearanceViewModel viewModel, IThemeFilePicker picker, LocalThemeStore store,
        CommunityThemesViewModel? community = null)
    {
        ViewModel = viewModel;
        _picker = picker;
        _store = store;
        InitializeComponent();
        InitializePalettes();
        LiveRegion.WatchText(DraftHint);
        LiveRegion.WatchText(LibraryStatus);
        LiveRegion.WatchText(SessionStatus);
        if (community is not null)
        {
            _community = new CommunityThemesPage(community, ConfirmCommunityImportAsync);
            Layout.Children.Add(_community);
        }
        AutomationProperties.SetName(ThemeList, Strings.Get("ThemeLibraryLabel.Text"));
        AutomationProperties.SetName(WallpaperPreview, Strings.Get("ThemePreviewLabel"));
        AutomationProperties.SetName(TransparencySlider, Strings.Get("ThemeTransparencyLabel.Text"));
        // A drag reports many values, so the store and the renderer see only the value the person settles on.
        _transparencyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _transparencyTimer.Tick += OnTransparencyTick;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RefreshStatus();
    }

    public AppearanceViewModel ViewModel { get; }

    internal bool HasCommunitySource => _community is not null;

    internal Task OpenCommunityThemeAsync(string versionId) =>
        _community?.OpenVersionAsync(versionId) ?? Task.CompletedTask;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The shell can change theme while this cached page is outside the visual tree.
        RefreshPaletteColors();
        _previewRoot = XamlRoot;
        if (_previewRoot is { } root)
            root.Changed += OnPreviewRootChanged;

        if (!_loadedOnce)
        {
            _loadedOnce = true;
            await ViewModel.RefreshAsync(CancellationToken.None);
            if (_preview is not null || WallpaperPreview.Source is not null)
                return;
        }
        await ShowPreviewAsync();
    }

    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_previewRoot is { } root)
            root.Changed -= OnPreviewRootChanged;
        _previewRoot = null;
        ReleasePreview();
        await FlushPendingTransparencyAsync();
    }

    internal void SetPreviewSuspended(bool suspended)
    {
        if (_previewSuspended == suspended)
            return;
        _previewSuspended = suspended;
        if (suspended)
            ReleasePreview();
        else
            _ = ShowPreviewAsync();
    }

    private void ReleasePreview()
    {
        _preview?.Cancel();
        SetPreview(null);
    }

    private async void OnPreviewRootChanged(XamlRoot sender, XamlRootChangedEventArgs e)
    {
        if (sender.RasterizationScale != _previewScale && ViewModel.Selected?.Wallpaper is not null)
            await ShowPreviewAsync(keepCurrentImage: true);
    }

    private async void OnImportArchive(object sender, RoutedEventArgs e) => await ImportAsync(wallpaper: false);

    private async void OnImportWallpaper(object sender, RoutedEventArgs e) => await ImportAsync(wallpaper: true);
    private void OnClearSelection(object sender, RoutedEventArgs e) => ViewModel.Selected = null;
    private async void OnRefreshLibrary(object sender, RoutedEventArgs e) => await ViewModel.RefreshAsync(CancellationToken.None);

    private async Task ImportAsync(bool wallpaper)
    {
        if (_pickerOpen || ViewModel.IsBusy)
            return;

        _pickerOpen = true;
        RefreshStatus();
        try
        {
            if (await _picker.OpenAsync(wallpaper) is { } file)
            {
                await using var content = file.Content;
                await ViewModel.ImportAsync(content, file.Name, wallpaper, CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // Dismissing the picker keeps the current selection.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            RefreshStatus();
            ShowStatus(LibraryStatus, "ThemeOpenFailed");
            await AppActivityLog.RecordAsync("appearance", wallpaper ? "wallpaper-picker-failed" : "theme-picker-failed");
        }
        finally
        {
            _pickerOpen = false;
            RefreshImportAvailability();
        }
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // File and renderer work can finish on a thread-pool thread. WinUI properties belong to the UI thread.
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        if (e.PropertyName is nameof(AppearanceViewModel.Transparency) or nameof(AppearanceViewModel.FollowsDefault)
            or nameof(AppearanceViewModel.IsTransparencyLoading))
        {
            RefreshTransparencyControls();
            return;
        }

        if (e.PropertyName == nameof(AppearanceViewModel.SelectedPalette))
            UpdatePalette();
        RefreshStatus();
        if (e.PropertyName == nameof(AppearanceViewModel.Selected))
        {
            var selection = ViewModel.Selected;
            await FlushPendingTransparencyAsync();
            if (ReferenceEquals(selection, ViewModel.Selected))
                await ShowPreviewAsync();
        }
    }

    private (uint Width, uint Height) PreviewPixelBounds(double scale) =>
        ((uint)Math.Ceiling(PreviewSurface.Width * scale), (uint)Math.Ceiling(PreviewSurface.Height * scale));

    private async Task ShowPreviewAsync(bool keepCurrentImage = false)
    {
        if (_previewSuspended || !IsLoaded || _previewRoot is not { } root)
            return;

        _preview?.Cancel();
        if (!keepCurrentImage)
            SetPreview(null);
        if (ViewModel.Selected is not { Wallpaper: not null } selected)
            return;

        // Reuse one preview across wide and narrow window layouts.
        _previewScale = root.RasterizationScale;
        var pixelBounds = PreviewPixelBounds(_previewScale);
        using var request = new CancellationTokenSource();
        _preview = request;
        SoftwareBitmapSource? image = null;

        try
        {
            using var bitmap = await _store.LoadPreviewAsync(selected.Id, pixelBounds, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (bitmap is null)
            {
                SetPreview(null);
                return;
            }
            image = new SoftwareBitmapSource();
            await image.SetBitmapAsync(bitmap);
            request.Token.ThrowIfCancellationRequested();

            SetPreview(image);
            image = null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is COMException or IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException)
        {
            if (!request.IsCancellationRequested)
            {
                SetPreview(null);
                ShowStatus(LibraryStatus, "ThemeImagePreviewFailed");
                var outcome = error switch
                {
                    UnauthorizedAccessException => "wallpaper-preview-access-denied",
                    InvalidDataException => "wallpaper-preview-invalid",
                    _ => "wallpaper-preview-failed"
                };
                await AppActivityLog.RecordAsync("appearance", outcome);
            }
        }
        finally
        {
            image?.Dispose();
            if (ReferenceEquals(_preview, request))
                _preview = null;
        }
    }

    private async void OnStartSession(object sender, RoutedEventArgs e) =>
        await ViewModel.StartSessionAsync(consent: true);

    private async void OnCloseForEnable(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanForceCloseForEnable)
            return;
        var confirmed = await ConfirmAsync("ThemeCloseForEnableTitle", Strings.Get("ThemeCloseForEnableMessage"),
            "ThemeCloseForEnableConfirm");
        await ViewModel.ForceCloseAndStartAsync(confirmed);
    }

    private async void OnApply(object sender, RoutedEventArgs e) => await ViewModel.ApplyAsync();
    private async void OnPause(object sender, RoutedEventArgs e) => await ViewModel.PauseAsync();
    private async void OnResume(object sender, RoutedEventArgs e) => await ViewModel.ResumeAsync();
    private void OnCancelOperation(object sender, RoutedEventArgs e) => ViewModel.CancelOperation();

    private void OnTransparencyChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingSlider || ViewModel.IsTransparencyLoading)
            return;

        ViewModel.ChooseTransparency((int)Math.Round(e.NewValue, MidpointRounding.AwayFromZero));
        _transparencyTimer.Stop();
        _transparencyTimer.Start();
    }

    private async void OnTransparencyTick(object? sender, object e)
    {
        await FlushPendingTransparencyAsync();
    }

    internal async Task FlushPendingTransparencyAsync()
    {
        _transparencyTimer.Stop();
        try
        {
            await ViewModel.CommitPendingTransparencyAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or COMException)
        {
            ShowStatus(LibraryStatus, "ThemeTransparencySaveFailed");
        }
    }

    private async void OnTransparencyReset(object sender, RoutedEventArgs e)
    {
        _transparencyTimer.Stop();
        try
        {
            await ViewModel.ResetTransparencyAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or COMException)
        {
            ShowStatus(LibraryStatus, "ThemeTransparencySaveFailed");
        }
    }

    private void UpdateTransparencyLabel() => TransparencyValue.Text = string.Format(CultureInfo.CurrentCulture,
        ViewModel.FollowsDefault ? _defaultTransparencyFormat : _customTransparencyFormat,
        ViewModel.Transparency);

    public async Task ConfirmRestoreAsync(XamlRoot? owner)
    {
        if (await ConfirmAsync("ThemeRestoreTitle", Strings.Get("ThemeRestoreMessage"), "ThemeRestoreConfirm", owner))
            await ViewModel.RestoreAsync();
    }

    private Task<bool> ConfirmCommunityImportAsync(CommunityThemeEntry entry) => ConfirmAsync(
        "CommunityConfirmTitle", string.Format(System.Globalization.CultureInfo.CurrentCulture,
            Strings.Get("CommunityConfirmMessage"), entry.Name, entry.VersionId), "CommunityImport.Content");

    private async Task<bool> ConfirmAsync(string title, string content, string primary, XamlRoot? owner = null)
    {
        var root = owner ?? XamlRoot;
        if (root is null || _dialogOpen || _pickerOpen || ViewModel.IsBusy)
            return false;

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ActualTheme,
            Title = Strings.Get(title),
            Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get(primary),
            CloseButtonText = Strings.Get("ThemeCancel"),
            DefaultButton = ContentDialogButton.Close
        };
        _dialogOpen = true;
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void SetPreview(SoftwareBitmapSource? image)
    {
        var previous = WallpaperPreview.Source as SoftwareBitmapSource;
        if (previous is null && image is null)
        {
            // Palette-only previews still need to hide in the tray and return on resume.
            var visible = PreviewFrame.Visibility == Visibility.Visible;
            if (visible != (!_previewSuspended && ViewModel.SelectedPalette is not null))
                UpdatePreviewSurface();
            return;
        }
        WallpaperPreview.Source = image;
        previous?.Dispose();
        WallpaperPreview.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        UpdatePreviewSurface();
    }

    private void RefreshStatus()
    {
        var library = ViewModel.LibraryStatusKey;
        ShowStatus(LibraryStatus, library == "ThemeEmpty" && ViewModel.SelectedPalette is not null ? null : library);
        var draft = ViewModel.IsBusy ? null : ViewModel.DraftStatusKey;
        var status = ViewModel.SessionStatusKey;
        ShowStatus(DraftHint, draft);
        ShowStatus(SessionStatus, draft is not null && status is "ThemeApplied" or "ThemeStarted" ? null : status);
        var open = ViewModel.PortStatus == CdpPortStatus.Open;
        var risk = ViewModel.PortStatus != CdpPortStatus.Closed;
        var available = !ViewModel.IsBusy;
        var canPause = open && ViewModel.SessionState == ThemeApplicationState.Applied;
        var canResume = open && ViewModel.SessionState == ThemeApplicationState.Paused;
        SessionHint.Visibility = risk ? Visibility.Collapsed : Visibility.Visible;
        var working = ViewModel.IsBusy && ViewModel.SessionStatusKey is "ThemeClosingForEnable" or "ThemeStarting" or "ThemeWorking";
        SessionProgress.IsActive = working;
        SessionProgress.Visibility = working ? Visibility.Visible : Visibility.Collapsed;
        CloseForEnableButton.Visibility = ViewModel.CanForceCloseForEnable ? Visibility.Visible : Visibility.Collapsed;
        ThemeList.Visibility = ViewModel.Themes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSelectionButton.Visibility = ViewModel.Selected is null ? Visibility.Collapsed : Visibility.Visible;
        StartButton.Visibility = risk ? Visibility.Collapsed : Visibility.Visible;
        ApplyButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.Visibility = canPause ? Visibility.Visible : Visibility.Collapsed;
        ResumeButton.Visibility = canResume ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = available && !risk;
        ApplyButton.IsEnabled = available && open && ViewModel.HasSelection;
        PauseButton.IsEnabled = available && canPause;
        ResumeButton.IsEnabled = available && canResume;
        CancelOperationButton.Visibility = ViewModel.CanCancel ? Visibility.Visible : Visibility.Collapsed;
        RefreshTransparencyControls();
        RefreshImportAvailability();
    }

    private void RefreshTransparencyControls()
    {
        var adjustable = ViewModel.CanAdjustTransparency;
        var loading = ViewModel.IsTransparencyLoading;
        var available = !ViewModel.IsBusy && !loading;
        WallpaperPreview.Opacity = ViewModel.Transparency / 100d;
        TransparencyPanel.Visibility = adjustable ? Visibility.Visible : Visibility.Collapsed;
        TransparencySlider.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        TransparencySlider.IsEnabled = available && adjustable;
        TransparencyResetButton.IsEnabled = available && adjustable && !ViewModel.FollowsDefault;
        if (Math.Abs(TransparencySlider.Value - ViewModel.Transparency) > 0.5)
        {
            _updatingSlider = true;
            TransparencySlider.Value = ViewModel.Transparency;
            _updatingSlider = false;
        }
        if (loading)
            TransparencyValue.Text = Strings.Get("ThemeTransparencyLoading");
        else
            UpdateTransparencyLabel();
    }

    private static void ShowStatus(TextBlock status, string? key)
    {
        status.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
        status.Text = key is null ? "" : Strings.Get(key);
    }

    private void RefreshImportAvailability()
    {
        var available = !_pickerOpen && !ViewModel.IsBusy;
        ArchiveButton.IsEnabled = WallpaperButton.IsEnabled = available;
        RefreshLibraryButton.IsEnabled = ThemeList.IsEnabled = available;
        ClearSelectionButton.IsEnabled = PaletteChooser.IsEnabled = available;
        _community?.SetAppearanceAvailable(available);
    }
}
