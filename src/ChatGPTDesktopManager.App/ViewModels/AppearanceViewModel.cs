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
    private CancellationTokenSource? _operation;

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
    public bool CanCancel => _operation is { IsCancellationRequested: false };

    public void CancelOperation()
    {
        if (_operation is not { IsCancellationRequested: false } operation)
            return;
        operation.Cancel();
        OnPropertyChanged(nameof(CanCancel));
    }

    public void ReportConnectionLost()
    {
        if (PortStatus == CdpPortStatus.Closed)
            return;

        StatusKey = "ThemeConnectionLost";
        OnPropertyChanged(nameof(PortStatus));
        OnPropertyChanged(nameof(SessionState));
    }

    public Task StartSessionAsync(bool consent) =>
        RunSessionAsync(async (active, token) => (await active.StartAsync(consent, token)) switch
        {
            CdpCapability.Started => "ThemeStarted",
            CdpCapability.AppMustExit => "ThemeAppMustExit",
            CdpCapability.AccessDenied => "ThemeAccessDenied",
            CdpCapability.DreamSkinActive => "ThemeDreamSkinActive",
            CdpCapability.DreamSkinStateUnverified => "ThemeDreamSkinStateUnverified",
            _ => "ThemeUnavailable"
        });

    public Task ApplyAsync() => RunSessionAsync(async (active, token) =>
    {
        var theme = await PreviewAsync(token);
        return theme is not null && await active.ApplyAsync(theme, token)
            ? "ThemeApplied" : "ThemeChangeFailed";
    });

    public Task PauseAsync() => RunSessionAsync(async (active, token) =>
        await active.PauseAsync(token) ? "ThemePaused" : "ThemeChangeFailed");

    public Task ResumeAsync() => RunSessionAsync(async (active, token) =>
        await active.ResumeAsync(token) ? "ThemeApplied" : "ThemeChangeFailed");

    public Task RestoreAsync() => RunSessionAsync(async (active, token) =>
    {
        var result = await active.RestoreOfficialAsync(token);
        return result.PortStatus != CdpPortStatus.Closed ? "ThemeRestorePending"
            : result.RestartFailed ? "ThemeRestartFailed" : "ThemeRestored";
    });

    private async Task RunSessionAsync(Func<ThemeApplicationService, CancellationToken, Task<string>> action)
    {
        if (IsBusy || session is null)
            return;

        try
        {
            await RunOperationAsync(async token => StatusKey = await action(session, token));
        }
        finally
        {
            OnPropertyChanged(nameof(PortStatus));
            OnPropertyChanged(nameof(SessionState));
        }
        var outcome = StatusKey switch
        {
            "ThemeStarted" or "ThemeApplied" or "ThemePaused" or "ThemeRestored" => "completed",
            "ThemeOperationCancelled" or "ThemeOperationCancelledWithDebugger" => "cancelled",
            _ => "failed"
        };
        await AppActivityLog.RecordAsync(diagnostics, "appearance", outcome);
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        if (IsBusy)
            return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _operation = operation;
        IsBusy = true;
        StatusKey = "ThemeWorking";
        OnPropertyChanged(nameof(CanCancel));
        try
        {
            operation.Token.ThrowIfCancellationRequested();
            await action(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            StatusKey = PortStatus == CdpPortStatus.Closed
                ? "ThemeOperationCancelled" : "ThemeOperationCancelledWithDebugger";
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            _operation = null;
            IsBusy = false;
            OnPropertyChanged(nameof(CanCancel));
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken) => RunOperationAsync(async token =>
    {
        try
        {
            await LoadThemesAsync(Selected?.Id, token);
            StatusKey = Themes.Count == 0 ? "ThemeEmpty" : "ThemeReady";
        }
        catch (Exception error) when (IsFileError(error))
        {
            StatusKey = "ThemeReadFailed";
        }
    }, cancellationToken);

    public Task ImportAsync(Stream content, string name, bool wallpaper, CancellationToken cancellationToken) => RunOperationAsync(async token =>
    {
        try
        {
            var theme = wallpaper
                ? await library.ImportWallpaperAsync(content, name, token)
                : await library.ImportArchiveAsync(content, token);
            _operation = null;
            OnPropertyChanged(nameof(CanCancel));
            await LoadThemesAsync(theme.Id, CancellationToken.None);
            StatusKey = "ThemeImported";
        }
        catch (Exception error) when (IsFileError(error))
        {
            StatusKey = "ThemeInvalid";
        }
    }, cancellationToken);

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
        cancellationToken.ThrowIfCancellationRequested();
        Themes = themes;
        Selected = themes.FirstOrDefault(theme => theme.Id == selectedId);
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException;
}
