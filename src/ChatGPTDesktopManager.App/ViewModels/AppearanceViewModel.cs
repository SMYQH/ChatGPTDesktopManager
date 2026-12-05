using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Core.Appearance;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class AppearanceViewModel(ThemeLibrary library, ThemeApplicationService? session = null,
    IDiagnosticLog? diagnostics = null) : ObservableObject
{
    private IReadOnlyList<ThemeManifest> _themes = [];
    private ThemeManifest? _selected;
    private string _statusKey = "ThemeEmpty";
    private bool _busy;

    public IReadOnlyList<ThemeManifest> Themes
    {
        get => _themes;
        private set => SetProperty(ref _themes, value);
    }

    public ThemeManifest? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    public bool IsBusy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    public CdpPortStatus PortStatus => session?.PortStatus ?? CdpPortStatus.Closed;
    public ThemeApplicationState SessionState => session?.State ?? ThemeApplicationState.NoTheme;

    public void ReportConnectionLost()
    {
        if (PortStatus == CdpPortStatus.Closed)
            return;

        StatusKey = "ThemeConnectionLost";
        OnPropertyChanged(nameof(PortStatus));
        OnPropertyChanged(nameof(SessionState));
    }

    public Task StartSessionAsync(bool consent) =>
        RunSessionAsync(async active => (await active.StartAsync(consent, CancellationToken.None)) switch
        {
            CdpCapability.Started => "ThemeStarted",
            CdpCapability.AppMustExit => "ThemeAppMustExit",
            CdpCapability.AccessDenied => "ThemeAccessDenied",
            CdpCapability.DreamSkinActive => "ThemeDreamSkinActive",
            CdpCapability.DreamSkinStateUnverified => "ThemeDreamSkinStateUnverified",
            _ => "ThemeUnavailable"
        });

    public Task ApplyAsync() => RunSessionAsync(async active =>
    {
        var theme = await PreviewAsync(CancellationToken.None);
        return theme is not null && await active.ApplyAsync(theme, CancellationToken.None)
            ? "ThemeApplied" : "ThemeChangeFailed";
    });

    public Task PauseAsync() => RunSessionAsync(async active =>
        await active.PauseAsync(CancellationToken.None) ? "ThemePaused" : "ThemeChangeFailed");

    public Task ResumeAsync() => RunSessionAsync(async active =>
        await active.ResumeAsync(CancellationToken.None) ? "ThemeApplied" : "ThemeChangeFailed");

    public Task RestoreAsync() => RunSessionAsync(async active =>
    {
        var result = await active.RestoreOfficialAsync(CancellationToken.None);
        return result.PortStatus != CdpPortStatus.Closed ? "ThemeRestorePending"
            : result.RestartFailed ? "ThemeRestartFailed" : "ThemeRestored";
    });

    private async Task RunSessionAsync(Func<ThemeApplicationService, Task<string>> action)
    {
        if (IsBusy || session is null)
            return;

        IsBusy = true;
        string outcome;
        try
        {
            StatusKey = await action(session);
            outcome = StatusKey is "ThemeStarted" or "ThemeApplied" or "ThemePaused" or "ThemeRestored"
                ? "completed" : "failed";
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(PortStatus));
            OnPropertyChanged(nameof(SessionState));
        }
        await AppActivityLog.RecordAsync(diagnostics, "appearance", outcome);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            await LoadThemesAsync(Selected?.Id, cancellationToken);
            StatusKey = Themes.Count == 0 ? "ThemeEmpty" : "ThemeReady";
        }
        catch (Exception error) when (IsFileError(error))
        {
            StatusKey = "ThemeReadFailed";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ImportAsync(Stream content, string name, bool wallpaper, CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            var theme = wallpaper
                ? await library.ImportWallpaperAsync(content, name, cancellationToken)
                : await library.ImportArchiveAsync(content, cancellationToken);
            await LoadThemesAsync(theme.Id, cancellationToken);
            StatusKey = "ThemeImported";
        }
        catch (Exception error) when (IsFileError(error))
        {
            StatusKey = "ThemeInvalid";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<ValidatedTheme?> PreviewAsync(CancellationToken cancellationToken)
    {
        if (Selected is not { } theme)
            return null;

        try
        {
            return await library.LoadAsync(theme.Id, cancellationToken);
        }
        catch (Exception error) when (IsFileError(error))
        {
            cancellationToken.ThrowIfCancellationRequested();
            StatusKey = "ThemeReadFailed";
            return null;
        }
    }

    internal async Task ImportCommunityThemeAsync(Func<CancellationToken, Task<ValidatedTheme>> import,
        CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var theme = await import(cancellationToken);
            await LoadThemesAsync(theme.Manifest.Id, CancellationToken.None);
            StatusKey = "ThemeImported";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadThemesAsync(string? selectedId, CancellationToken cancellationToken)
    {
        var themes = await library.ListAsync(cancellationToken);
        Themes = themes;
        Selected = themes.FirstOrDefault(theme => theme.Id == selectedId);
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException;
}
