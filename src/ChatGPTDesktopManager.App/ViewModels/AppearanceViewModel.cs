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
    private string? _libraryStatusKey = "ThemeEmpty";
    private string? _sessionStatusKey =
        session?.PortStatus == CdpPortStatus.ClosureUnconfirmed ? "ThemeRestorePending" : null;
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

    public string? LibraryStatusKey
    {
        get => _libraryStatusKey;
        private set => SetProperty(ref _libraryStatusKey, value);
    }

    public string? SessionStatusKey
    {
        get => _sessionStatusKey;
        private set => SetProperty(ref _sessionStatusKey, value);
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

        if (SessionStatusKey != "ThemeRestoreRecordBlocked")
            SessionStatusKey = "ThemeConnectionLost";
        OnPropertyChanged(nameof(PortStatus));
        OnPropertyChanged(nameof(SessionState));
    }

    public void ReportChatGptInstalled()
    {
        if (SessionStatusKey == "ThemeOfficialAppUnavailable")
            SessionStatusKey = null;
    }

    public Task StartSessionAsync(bool consent, bool useWallpaperProfile = false) =>
        RunSessionAsync("start", async (active, token) => (await active.StartAsync(consent, token, useWallpaperProfile)) switch
        {
            CdpCapability.Started when useWallpaperProfile => ("ThemeWallpaperProfileStarted", "completed"),
            CdpCapability.Started => ("ThemeStarted", "completed"),
            CdpCapability.AppMustExit => ("ThemeAppMustExit", "app-must-exit"),
            CdpCapability.AccessDenied => ("ThemeAccessDenied", "access-denied"),
            CdpCapability.DreamSkinActive => ("ThemeDreamSkinActive", "dream-skin-active"),
            CdpCapability.DreamSkinStateUnverified => ("ThemeDreamSkinStateUnverified", "dream-skin-unverified"),
            CdpCapability.OfficialAppUnavailable => ("ThemeOfficialAppUnavailable", "app-unavailable"),
            CdpCapability.AppActivationFailed => ("ThemeActivationFailed", "activation-failed"),
            CdpCapability.DebugLaunchDenied => ("ThemeDebugLaunchDenied", "debug-launch-denied"),
            CdpCapability.ProcessUnverified => ("ThemeProcessUnverified", "process-unverified"),
            CdpCapability.NoVerifiedListener => (useWallpaperProfile ? "ThemeWallpaperProfileUnavailable" : "ThemeListenerUnverified",
                "listener-unverified"),
            CdpCapability.RendererUnverified => ("ThemeUnavailable", "renderer-unverified"),
            CdpCapability.UnsupportedDefaultProfile => ("ThemeUnavailable", "profile-unsupported"),
            CdpCapability.ConsentRequired => ("ThemeUnavailable", "consent-required"),
            _ => ("ThemeUnavailable", "failed")
        });

    public Task ApplyAsync() => RunSessionAsync("apply", async (active, token) =>
    {
        if (Selected is not { } selected)
            return ("ThemeChangeFailed", "failed");

        ValidatedTheme theme;
        try
        {
            theme = await library.LoadAsync(selected.Id, token);
        }
        catch (Exception error) when (IsFileError(error))
        {
            token.ThrowIfCancellationRequested();
            return ("ThemeReadFailed", "theme-unreadable");
        }

        return ApplyStatus(await active.ApplyAsync(theme, token));
    });

    public Task PauseAsync() => RunSessionAsync("pause", async (active, token) =>
        await active.PauseAsync(token) == ThemeChangeResult.Completed
            ? ("ThemePaused", "completed") : ("ThemeChangeFailed", "failed"));

    public Task ResumeAsync() => RunSessionAsync("resume", async (active, token) =>
        ApplyStatus(await active.ResumeAsync(token)));

    private static (string StatusKey, string Outcome) ApplyStatus(ThemeChangeResult result) => result switch
    {
        ThemeChangeResult.Completed => ("ThemeApplied", "completed"),
        ThemeChangeResult.WallpaperSurfaceUnavailable => ("ThemeWallpaperSurfaceUnavailable", "surface-unavailable"),
        _ => ("ThemeChangeFailed", "failed")
    };

    public Task RestoreAsync() => RunSessionAsync("restore", async (active, token) =>
    {
        var result = await active.RestoreOfficialAsync(token);
        if (result.RecordCleanupFailed)
            return ("ThemeRestoreRecordBlocked", "record-blocked");
        if (result.PortStatus != CdpPortStatus.Closed)
            return ("ThemeRestorePending", "pending");
        return result.RestartFailed ? ("ThemeRestartFailed", "restart-failed") : ("ThemeRestored", "completed");
    });

    private async Task RunSessionAsync(string operation,
        Func<ThemeApplicationService, CancellationToken, Task<(string StatusKey, string Outcome)>> action)
    {
        if (IsBusy || session is null)
            return;

        var outcome = "cancelled";
        try
        {
            await RunOperationAsync(async token =>
            {
                var result = await action(session, token);
                outcome = result.Outcome;
                SessionStatusKey = result.StatusKey;
            }, sessionOperation: true);
        }
        finally
        {
            OnPropertyChanged(nameof(PortStatus));
            OnPropertyChanged(nameof(SessionState));
        }
        await AppActivityLog.RecordAsync(diagnostics, "appearance", $"{operation}-{outcome}");
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default, bool sessionOperation = false)
    {
        if (IsBusy)
            return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _operation = operation;
        IsBusy = true;
        if (sessionOperation)
            SessionStatusKey = "ThemeWorking";
        else
            LibraryStatusKey = "ThemeWorking";
        OnPropertyChanged(nameof(CanCancel));
        try
        {
            operation.Token.ThrowIfCancellationRequested();
            await action(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (sessionOperation)
                SessionStatusKey = PortStatus == CdpPortStatus.Closed
                    ? "ThemeOperationCancelled" : "ThemeOperationCancelledWithDebugger";
            else
                LibraryStatusKey = "ThemeOperationCancelled";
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
            LibraryStatusKey = Themes.Count == 0 ? "ThemeEmpty" : null;
        }
        catch (Exception error) when (IsFileError(error))
        {
            LibraryStatusKey = "ThemeReadFailed";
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
            LibraryStatusKey = "ThemeImported";
        }
        catch (Exception error) when (IsFileError(error))
        {
            LibraryStatusKey = "ThemeInvalid";
        }
    }, cancellationToken);

    internal async Task ImportCommunityThemeAsync(Func<CancellationToken, Task<ValidatedTheme>> import,
        CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var theme = await import(cancellationToken);
            await LoadThemesAsync(theme.Manifest.Id, CancellationToken.None);
            LibraryStatusKey = "ThemeImported";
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
