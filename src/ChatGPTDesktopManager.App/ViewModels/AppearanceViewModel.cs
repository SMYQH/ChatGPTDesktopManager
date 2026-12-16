using System.Diagnostics;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Core.Appearance;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class AppearanceViewModel(ThemeLibrary library, ThemeApplicationService? session = null,
    IDiagnosticLog? diagnostics = null, IWallpaperTransparencyStore? transparencyStore = null,
    Func<Task<ChatGptCloseResult>>? closeForEnable = null, IThemePaletteStore? paletteStore = null) : ObservableObject
{
    private IReadOnlyList<ThemeManifest> _themes = [];
    private ThemeManifest? _selected;
    private ThemePalette? _selectedPalette;
    private ThemePalette? _sessionPalette;
    private ThemePalette? _savedPalette;
    private bool _savedPaletteKnown;
    private bool _paletteInitialized;
    private string? _libraryStatusKey = "ThemeEmpty";
    private string? _sessionStatusKey =
        session?.RecordCleanupFailed == true ? "ThemeRestoreRecordBlocked" :
        session?.PortStatus == CdpPortStatus.ClosureUnconfirmed ? "ThemeRestorePending" : null;
    private bool _busy;
    private bool _closingForEnable;
    private CancellationTokenSource? _operation;
    private int _transparency = WallpaperTransparency.Default;
    private bool _followsDefault = true;
    private bool _isTransparencyLoading;
    private int _transparencyLoad;
    private readonly SemaphoreSlim _transparencyOperations = new(1, 1);
    private readonly object _transparencyStateLock = new();
    private readonly Dictionary<string, int> _transparencyVersions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pendingTransparencies = new(StringComparer.Ordinal);
    private string? _appliedThemeId;
    private string? _pausedThemeId;
    private int _resumeTransparency = WallpaperTransparency.Default;

    public IReadOnlyList<ThemeManifest> Themes
    {
        get => _themes;
        private set => SetProperty(ref _themes, value);
    }

    public ThemeManifest? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;

            var load = Interlocked.Increment(ref _transparencyLoad);
            IsTransparencyLoading = value?.Wallpaper is not null;
            SetProperty(ref _selected, value);
            OnPropertyChanged(nameof(CanAdjustTransparency));
            _ = LoadTransparencyAsync(value?.Wallpaper is null ? null : value.Id, load);
        }
    }

    /// <summary>Changes the local preview. Only Enable and Apply commit a new palette.</summary>
    public ThemePalette? SelectedPalette
    {
        get => _selectedPalette;
        set
        {
            _paletteInitialized = true;
            SetProperty(ref _selectedPalette, value);
        }
    }

    public bool HasSelection => Selected is not null || SelectedPalette is not null;
    public bool HasDraft => DraftStatusKey is not null;

    public string? DraftStatusKey
    {
        get
        {
            if (PortStatus != CdpPortStatus.Open)
                return null;
            var paused = SessionState == ThemeApplicationState.Paused;
            var hasTheme = paused || SessionState == ThemeApplicationState.Applied;
            if (!HasSelection)
                return hasTheme ? "PaletteRestoreHint" : null;
            if (hasTheme && SelectedPalette == _sessionPalette && Selected?.Id == (paused ? _pausedThemeId : _appliedThemeId))
                return null;
            return paused ? "PaletteDraftPaused" : "PaletteDraft.Text";
        }
    }

    /// <summary>The share of the wallpaper that stays visible, from 0 to 100.</summary>
    public int Transparency
    {
        get => _transparency;
        set => SetTransparency(value, Selected?.Id, trackChange: true);
    }

    /// <summary>True while the selected theme has no stored transparency of its own.</summary>
    public bool FollowsDefault
    {
        get => _followsDefault;
        private set => SetProperty(ref _followsDefault, value);
    }

    public bool CanAdjustTransparency => Selected?.Wallpaper is not null;

    public bool IsTransparencyLoading
    {
        get => _isTransparencyLoading;
        private set => SetProperty(ref _isTransparencyLoading, value);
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
    public bool CanCancel => !_closingForEnable && _operation is { IsCancellationRequested: false };
    public bool CanForceCloseForEnable => !IsBusy && closeForEnable is not null && PortStatus == CdpPortStatus.Closed
        && SessionStatusKey is "ThemeAppMustExit" or "ThemeCloseDenied" or "ThemeClosePending"
            or "ThemeCloseUnverified" or "ThemeCloseFailed";

    public void CancelOperation()
    {
        if (_closingForEnable || _operation is not { IsCancellationRequested: false } operation)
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
        ClearTrackedThemes();
        OnPropertyChanged(nameof(PortStatus));
        OnPropertyChanged(nameof(SessionState));
        _ = diagnostics.RecordAsync("appearance", "connection-lost");
    }

    internal void ReportBlockedExit()
    {
        if (PortStatus != CdpPortStatus.ClosureUnconfirmed)
            return;

        ClearTrackedThemes();
        SessionStatusKey = session?.RecordCleanupFailed == true ? "ThemeRestoreRecordBlocked" : "ThemeRestorePending";
        OnPropertyChanged(nameof(PortStatus));
        OnPropertyChanged(nameof(SessionState));
    }

    public void ReportChatGptInstalled()
    {
        if (SessionStatusKey == "ThemeOfficialAppUnavailable")
            SessionStatusKey = null;
    }

    public Task StartSessionAsync(bool consent, bool useWallpaperProfile = false) =>
        StartCoreAsync(consent, useWallpaperProfile, closeFirst: false);

    public Task ForceCloseAndStartAsync(bool confirmed) =>
        confirmed && CanForceCloseForEnable
            ? StartCoreAsync(consent: true, useWallpaperProfile: false, closeFirst: true)
            : Task.CompletedTask;

    private async Task StartCoreAsync(bool consent, bool useWallpaperProfile, bool closeFirst)
    {
        if (IsBusy)
            return;
        try
        {
            ThemeManifest? selected = null;
            ThemePalette? palette = null;
            var connected = false;
            _closingForEnable = closeFirst;
            await RunSessionAsync("start", async (active, token) =>
            {
                // Block exit, retry and selection changes while a pending slider value is saved.
                await SettleTransparencyAsync();
                token.ThrowIfCancellationRequested();
                selected = Selected;
                palette = SelectedPalette;
                if (closeFirst)
                {
                    SessionStatusKey = "ThemeClosingForEnable";
                    var result = await active.CloseForEnableAsync(closeForEnable!);
                    if (active.PortStatus != CdpPortStatus.Closed)
                        return StartStatus(CdpCapability.AppMustExit, false);
                    if (result != ChatGptCloseResult.Exited)
                        return result switch
                        {
                            ChatGptCloseResult.AccessDenied => ("ThemeCloseDenied", "close-denied"),
                            ChatGptCloseResult.Unverified => ("ThemeCloseUnverified", "close-unverified"),
                            ChatGptCloseResult.StillRunning => ("ThemeClosePending", "close-pending"),
                            ChatGptCloseResult.DreamSkinActive => StartStatus(CdpCapability.DreamSkinActive, false),
                            ChatGptCloseResult.DreamSkinStateUnverified => StartStatus(CdpCapability.DreamSkinStateUnverified, false),
                            _ => ("ThemeCloseFailed", "close-failed")
                        };
                    _closingForEnable = false;
                    OnPropertyChanged(nameof(CanCancel));
                }

                SessionStatusKey = "ThemeStarting";
                var capability = await active.StartAsync(consent, token, useWallpaperProfile);
                connected = capability == CdpCapability.Started;
                return StartStatus(capability, useWallpaperProfile);
            }, applySelection: () => connected && HasSelection && Selected == selected && SelectedPalette == palette);
        }
        finally
        {
            _closingForEnable = false;
        }
    }

    private (string StatusKey, string Outcome) StartStatus(CdpCapability capability, bool useWallpaperProfile) =>
        capability switch
        {
            CdpCapability.Started when useWallpaperProfile => ("ThemeWallpaperProfileStarted", "completed"),
            CdpCapability.Started => ("ThemeStarted", "completed"),
            CdpCapability.AppMustExit when PortStatus != CdpPortStatus.Closed => ("ThemeRestorePending", "restore-pending"),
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
        };

    public async Task ApplyAsync()
    {
        await SettleTransparencyAsync();
        await RunSessionAsync("apply", ApplySelectedAsync);
    }

    private async Task<(string StatusKey, string Outcome)> ApplySelectedAsync(ThemeApplicationService active,
        CancellationToken token)
    {
        var selected = Selected;
        var palette = SelectedPalette;
        if (selected is null && palette is null)
            return ("ThemeChangeFailed", "failed");

        var transparency = Transparency;
        ValidatedTheme theme;
        try
        {
            theme = selected is null
                ? ValidatedTheme.FromPalette(palette!)
                : (await library.LoadAsync(selected.Id, token)).WithPalette(palette);
        }
        catch (Exception error) when (IsFileError(error))
        {
            token.ThrowIfCancellationRequested();
            return ("ThemeReadFailed", "theme-unreadable");
        }

        bool Disconnected() => active.PortStatus == CdpPortStatus.ClosureUnconfirmed &&
            active.State == ThemeApplicationState.Failed;

        var result = await active.ApplyAsync(theme, transparency, token);
        var status = ApplyStatus(result);
        if (result == ThemeChangeResult.Completed && !Disconnected())
        {
            TrackApplied(selected?.Id, transparency);
            _sessionPalette = palette;
            _paletteInitialized = true;
            if (paletteStore is not null && (!_savedPaletteKnown || _savedPalette != palette))
            {
                // A verified apply has already committed. Saving the preference cannot cancel that change.
                _operation = null;
                OnPropertyChanged(nameof(CanCancel));
                try
                {
                    await paletteStore.WritePaletteAsync(palette, CancellationToken.None);
                    _savedPalette = palette;
                    _savedPaletteKnown = true;
                }
                catch (Exception error) when (IsFileError(error))
                {
                    status = ("ThemePaletteSaveFailed", "preference-save-failed");
                }
            }
        }
        // A disconnect can arrive while the preference write is in progress.
        return Disconnected() ? ("ThemeConnectionLost", "failed") : status;
    }

    public async Task PauseAsync()
    {
        await SettleTransparencyAsync();
        await RunSessionAsync("pause", async (active, token) =>
        {
            var result = await active.PauseAsync(token);
            if (result == ThemeChangeResult.Completed)
            {
                _pausedThemeId = _appliedThemeId;
                _appliedThemeId = null;
            }
            return result == ThemeChangeResult.Completed
                ? ("ThemePaused", "completed") : ("ThemeChangeFailed", "failed");
        });
    }

    public async Task ResumeAsync()
    {
        await SettleTransparencyAsync();
        await RunSessionAsync("resume", async (active, token) =>
        {
            var themeId = _pausedThemeId;
            var transparency = themeId is null ? Transparency : _resumeTransparency;
            var result = await active.ResumeAsync(transparency, token);
            if (result == ThemeChangeResult.Completed)
                TrackApplied(themeId, transparency);
            return ApplyStatus(result);
        });
    }

    /// <summary>Records a value the person chose, before it is stored.</summary>
    public void ChooseTransparency(int value)
    {
        var selected = Selected;
        var themeId = selected?.Id;
        var transparency = Math.Clamp(value, WallpaperTransparency.Minimum, WallpaperTransparency.Maximum);
        if (selected is { Wallpaper: not null })
            DeferTransparency(selected.Id, transparency);
        else if (themeId is not null)
            AdvanceTransparencyVersion(themeId);
        SetTransparency(transparency, themeId, trackChange: false);
        FollowsDefault = false;
    }

    /// <summary>Stores the transparency for the selected theme and applies it when that theme is live.</summary>
    public Task CommitTransparencyAsync()
    {
        if (Selected is not { Wallpaper: not null } selected)
            return Task.CompletedTask;

        RemovePendingTransparency(selected.Id);
        return StoreTransparencyAsync(selected.Id, Transparency, Transparency);
    }

    /// <summary>Stores the latest deferred choice for every theme pending when the commit starts.</summary>
    public async Task CommitPendingTransparencyAsync()
    {
        await _transparencyOperations.WaitAsync();
        try
        {
            foreach (var themeId in GetPendingTransparencyThemeIds())
            {
                if (!TryTakePendingTransparency(themeId, out var transparency))
                    continue;

                var version = AdvanceTransparencyVersion(themeId);
                await StoreTransparencyCoreAsync(themeId, transparency, transparency, version);
            }
        }
        finally
        {
            _transparencyOperations.Release();
        }
    }

    /// <summary>Waits for loads and commits, including every choice made while they ran.</summary>
    private async Task SettleTransparencyAsync()
    {
        do
        {
            await CommitPendingTransparencyAsync();
        } while (HasPendingTransparency());
    }

    /// <summary>Removes the stored value so the selected theme follows the default again.</summary>
    public Task ResetTransparencyAsync()
    {
        var selected = Selected;
        if (selected is { Wallpaper: not null })
            RemovePendingTransparency(selected.Id);
        SetTransparency(WallpaperTransparency.Default, selected?.Id, trackChange: false);
        return selected is { Wallpaper: not null }
            ? StoreTransparencyAsync(selected.Id, Transparency, null)
            : Task.CompletedTask;
    }

    private async Task StoreTransparencyAsync(string themeId, int value, int? stored)
    {
        var version = AdvanceTransparencyVersion(themeId);
        await _transparencyOperations.WaitAsync();
        try
        {
            await StoreTransparencyCoreAsync(themeId, value, stored, version);
        }
        finally
        {
            _transparencyOperations.Release();
        }
    }

    private void DeferTransparency(string themeId, int transparency)
    {
        lock (_transparencyStateLock)
        {
            NextTransparencyVersion(themeId);
            _pendingTransparencies[themeId] = transparency;
        }
    }

    private string[] GetPendingTransparencyThemeIds()
    {
        lock (_transparencyStateLock)
            return _pendingTransparencies.Keys.ToArray();
    }

    private bool TryTakePendingTransparency(string themeId, out int transparency)
    {
        lock (_transparencyStateLock)
            return _pendingTransparencies.Remove(themeId, out transparency);
    }

    private void RemovePendingTransparency(string themeId)
    {
        lock (_transparencyStateLock)
            _pendingTransparencies.Remove(themeId);
    }

    private bool HasPendingTransparency(string? themeId = null)
    {
        lock (_transparencyStateLock)
            return themeId is null
                ? _pendingTransparencies.Count != 0
                : _pendingTransparencies.ContainsKey(themeId);
    }

    private async Task StoreTransparencyCoreAsync(string themeId, int value, int? stored, int version)
    {
        var saved = transparencyStore is null;
        if (transparencyStore is not null)
        {
            try
            {
                await transparencyStore.WriteAsync(themeId, stored, CancellationToken.None);
                saved = true;
            }
            catch (Exception error) when (IsFileError(error) || error is ArgumentException)
            {
                await diagnostics.RecordAsync("appearance", "transparency-save-failed");
                if (Selected?.Id == themeId && IsCurrentTransparency(themeId, version))
                    LibraryStatusKey = "ThemeTransparencySaveFailed";
            }
        }

        if (!IsCurrentTransparency(themeId, version))
            return;

        if (Selected?.Id == themeId)
        {
            SetTransparency(value, themeId, trackChange: false);
            if (saved)
                FollowsDefault = stored is null;
        }

        if (_appliedThemeId != themeId || IsBusy || PortStatus != CdpPortStatus.Open
            || SessionState != ThemeApplicationState.Applied)
            return;

        await RunSessionAsync("transparency", async (active, token) =>
        {
            var result = await active.SetTransparencyAsync(value, token);
            var persisted = transparencyStore is not null && saved;
            if (_appliedThemeId == themeId && (result == ThemeChangeResult.Completed || persisted))
                _resumeTransparency = value;
            if (result != ThemeChangeResult.Completed && active.PortStatus == CdpPortStatus.Open && persisted)
                return ("ThemeTransparencySavedNotApplied", "failed");
            return ApplyStatus(result);
        }, canCancel: false);
    }

    private async Task LoadTransparencyAsync(string? themeId, int load)
    {
        if (themeId is not null && GetPendingTransparency(themeId) is { } pending)
        {
            SetTransparency(pending, themeId, trackChange: false);
            FollowsDefault = false;
            IsTransparencyLoading = false;
            return;
        }
        if (themeId is null || transparencyStore is null)
        {
            SetTransparency(WallpaperTransparency.Default, themeId, trackChange: false);
            FollowsDefault = true;
            IsTransparencyLoading = false;
            return;
        }

        var version = GetTransparencyVersion(themeId);
        await _transparencyOperations.WaitAsync();
        try
        {
            if (load != Volatile.Read(ref _transparencyLoad))
                return;

            try
            {
                var stored = await transparencyStore.ReadAsync(themeId, CancellationToken.None);
                if (!IsCurrentTransparency(themeId, version) || load != Volatile.Read(ref _transparencyLoad)
                    || HasPendingTransparency(themeId))
                    return;

                SetTransparency(stored ?? WallpaperTransparency.Default, themeId, trackChange: false);
                FollowsDefault = stored is null;
            }
            catch (Exception error) when (IsFileError(error) || error is ArgumentException)
            {
                if (!IsCurrentTransparency(themeId, version) || load != Volatile.Read(ref _transparencyLoad)
                    || HasPendingTransparency(themeId))
                    return;

                SetTransparency(WallpaperTransparency.Default, themeId, trackChange: false);
                FollowsDefault = true;
                await diagnostics.RecordAsync("appearance", "transparency-read-failed");
            }
        }
        finally
        {
            if (load == Volatile.Read(ref _transparencyLoad))
                IsTransparencyLoading = false;
            _transparencyOperations.Release();
        }
    }

    private void SetTransparency(int value, string? themeId, bool trackChange)
    {
        var transparency = Math.Clamp(value, WallpaperTransparency.Minimum, WallpaperTransparency.Maximum);
        var changed = _transparency != transparency;
        if (changed && trackChange && themeId is not null)
            AdvanceTransparencyVersion(themeId);
        if (themeId is not null && themeId == _pausedThemeId)
            _resumeTransparency = transparency;
        if (changed)
            SetProperty(ref _transparency, transparency, nameof(Transparency));
    }

    private int AdvanceTransparencyVersion(string themeId)
    {
        lock (_transparencyStateLock)
            return NextTransparencyVersion(themeId);
    }

    private int NextTransparencyVersion(string themeId)
    {
        var version = _transparencyVersions.TryGetValue(themeId, out var current) ? current + 1 : 1;
        _transparencyVersions[themeId] = version;
        return version;
    }

    private int GetTransparencyVersion(string themeId)
    {
        lock (_transparencyStateLock)
            return _transparencyVersions.TryGetValue(themeId, out var version) ? version : 0;
    }

    private int? GetPendingTransparency(string themeId)
    {
        lock (_transparencyStateLock)
            return _pendingTransparencies.TryGetValue(themeId, out var value) ? value : null;
    }

    private bool IsCurrentTransparency(string themeId, int version) => GetTransparencyVersion(themeId) == version;

    private void TrackApplied(string? themeId, int transparency)
    {
        _appliedThemeId = themeId;
        _resumeTransparency = transparency;
        _pausedThemeId = null;
    }

    private void ClearTrackedThemes()
    {
        _sessionPalette = null;
        _appliedThemeId = null;
        _pausedThemeId = null;
        _resumeTransparency = WallpaperTransparency.Default;
    }

    private static (string StatusKey, string Outcome) ApplyStatus(ThemeChangeResult result) => result switch
    {
        ThemeChangeResult.Completed => ("ThemeApplied", "completed"),
        ThemeChangeResult.WallpaperSurfaceUnavailable => ("ThemeWallpaperSurfaceUnavailable", "surface-unavailable"),
        ThemeChangeResult.WallpaperNotRendered => ("ThemeWallpaperNotRendered", "wallpaper-not-rendered"),
        _ => ("ThemeChangeFailed", "failed")
    };

    public async Task RestoreAsync()
    {
        await SettleTransparencyAsync();
        await RunSessionAsync("restore", async (active, token) =>
        {
            var result = await active.RestoreOfficialAsync(token);
            ClearTrackedThemes();
            if (result.RecordCleanupFailed)
                return ("ThemeRestoreRecordBlocked", "record-blocked");
            if (!result.AppearanceRestored && result.PortStatus == CdpPortStatus.Open)
                return ("ThemeRestoreRetry", "failed");
            if (result.AppearanceRestored && result.PortStatus == CdpPortStatus.Open)
                return ("ThemeRestoredConnected", "pending");
            if (result.PortStatus != CdpPortStatus.Closed)
                return ("ThemeRestorePending", "pending");
            return ("ThemeRestored", "completed");
        });
    }

    private async Task RunSessionAsync(string operation,
        Func<ThemeApplicationService, CancellationToken, Task<(string StatusKey, string Outcome)>> action,
        bool canCancel = true, Func<bool>? applySelection = null)
    {
        if (IsBusy || session is null)
            return;

        async Task StepAsync(string name, Func<Task<(string StatusKey, string Outcome)>> run)
        {
            var elapsed = Stopwatch.StartNew();
            var outcome = "failed";
            try
            {
                await diagnostics.RecordAsync("appearance", name + "-started");
                var result = await run();
                outcome = result.Outcome;
                SessionStatusKey = result.StatusKey;
            }
            catch (OperationCanceledException)
            {
                outcome = "cancelled";
                throw;
            }
            finally
            {
                await diagnostics.RecordElapsedAsync("appearance", $"{name}-{outcome}", elapsed);
            }
        }

        try
        {
            await RunOperationAsync(async token =>
            {
                await StepAsync(operation, () => action(session, token));
                if (applySelection?.Invoke() == true)
                {
                    // Keep the exit and import guards active across the start-to-apply handoff.
                    OnPropertyChanged(nameof(PortStatus));
                    OnPropertyChanged(nameof(SessionState));
                    if (session.PortStatus != CdpPortStatus.Open)
                    {
                        SessionStatusKey = "ThemeConnectionLost";
                        return;
                    }
                    token.ThrowIfCancellationRequested();
                    SessionStatusKey = "ThemeWorking";
                    await StepAsync("apply", () => ApplySelectedAsync(session, token));
                }
            }, sessionOperation: true, canCancel: canCancel);
        }
        finally
        {
            OnPropertyChanged(nameof(PortStatus));
            OnPropertyChanged(nameof(SessionState));
        }
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default, bool sessionOperation = false, bool canCancel = true)
    {
        if (IsBusy)
            return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _operation = canCancel ? operation : null;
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

    private async Task RunLibraryOperationAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (IsBusy)
            return;
        if (PortStatus == CdpPortStatus.Open)
        {
            // A live tint commit needs its own session operation before the library becomes busy.
            await SettleTransparencyAsync();
            await RunOperationAsync(action, cancellationToken);
            return;
        }

        // Reserve the selection before saving so Enable cannot overtake an import or refresh.
        await RunOperationAsync(async token =>
        {
            await SettleTransparencyAsync();
            token.ThrowIfCancellationRequested();
            await action(token);
        }, cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken) =>
        RunLibraryOperationAsync(async token =>
        {
            var elapsed = Stopwatch.StartNew();
            var paletteReadFailed = false;
            if (!_paletteInitialized && paletteStore is not null)
            {
                try
                {
                    _savedPalette = await paletteStore.ReadPaletteAsync(token);
                    token.ThrowIfCancellationRequested();
                    _savedPaletteKnown = true;
                    if (!_paletteInitialized)
                        SelectedPalette = _savedPalette;
                }
                catch (Exception error) when (IsFileError(error))
                {
                    paletteReadFailed = true;
                    await diagnostics.RecordAsync("appearance", "palette-read-failed");
                }
            }
            try
            {
                await LoadThemesAsync(Selected?.Id, token);
                LibraryStatusKey = paletteReadFailed ? "ThemePaletteReadFailed" : Themes.Count == 0 ? "ThemeEmpty" : null;
                await diagnostics.RecordAsync("appearance", "library-read",
                    new(DiagnosticUnit.Count, Themes.Count));
            }
            catch (Exception error) when (IsFileError(error))
            {
                LibraryStatusKey = "ThemeReadFailed";
                await diagnostics.RecordElapsedAsync("appearance", "library-read-failed", elapsed);
            }
        }, cancellationToken);

    public Task ImportAsync(Stream content, string name, bool wallpaper, CancellationToken cancellationToken) =>
        RunLibraryOperationAsync(async token =>
        {
            var activity = wallpaper ? "wallpaper-import" : "theme-import";
            var elapsed = Stopwatch.StartNew();
            var saved = false;
            await diagnostics.RecordAsync("appearance", activity + "-started");
            try
            {
                var theme = wallpaper
                    ? await library.ImportWallpaperAsync(content, name, token)
                    : await library.ImportArchiveAsync(content, token);
                saved = true;
                _operation = null;
                OnPropertyChanged(nameof(CanCancel));
                await LoadThemesAsync(theme.Id, CancellationToken.None);
                LibraryStatusKey = "ThemeImported";
                await diagnostics.RecordElapsedAsync("appearance", activity + "-completed", elapsed);
            }
            catch (Exception error) when (IsFileError(error))
            {
                var (key, outcome) = error switch
                {
                    _ when saved => ("ThemeSavedRefreshFailed", "refresh-failed"),
                    ThemeAlreadyExistsException => ("ThemeAlreadyExists", "conflict"),
                    UnauthorizedAccessException => ("ThemeImportDenied", "access-denied"),
                    InvalidDataException => (wallpaper ? "ThemeWallpaperInvalid" : "ThemeArchiveInvalid", "invalid"),
                    _ => ("ThemeInvalid", "failed")
                };
                LibraryStatusKey = key;
                await diagnostics.RecordElapsedAsync("appearance", activity + "-" + outcome, elapsed);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                await diagnostics.RecordElapsedAsync("appearance", activity + "-cancelled", elapsed);
                throw;
            }
        }, cancellationToken);

    internal async Task ImportCommunityThemeAsync(Func<CancellationToken, Task<ValidatedTheme>> import,
        CancellationToken cancellationToken)
    {
        await SettleTransparencyAsync();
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
