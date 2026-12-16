using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Packages;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace ChatGPTDesktopManager.Windows.Appearance;

public sealed class WindowsChatGptRendererSession : IChatGptSessionLifetime, IDisposable
{
    private readonly string _pending;
    private readonly string _wallpaperProfile;
    private readonly string _dreamSkinState;
    private readonly Func<CancellationToken, Task<ChatGptProcessState>> _readProcesses;
    private readonly Func<bool, string?> _findOfficialExecutable;
    private readonly Func<string, bool, int?, int> _launch;
    private readonly Action<string> _forceClose;

    private readonly IDiagnosticLog? _diagnostics;
    private readonly object _recoveryState = new();
    private bool _restartRequired;
    private LoopbackCdpConnection? _connection;
    private int? _processId;
    public event EventHandler? ConnectionLost;
    public event EventHandler? RecoveryStateChanged;

    public WindowsChatGptRendererSession(string stateDirectory, IDiagnosticLog? diagnostics = null)
        : this(stateDirectory, DreamSkinSession.DefaultStateFile, diagnostics: diagnostics) { }

    internal WindowsChatGptRendererSession(string stateDirectory, string dreamSkinState,
        Func<CancellationToken, Task<ChatGptProcessState>>? readProcesses = null, IDiagnosticLog? diagnostics = null,
        Func<bool, string?>? findOfficialExecutable = null,
        Func<string, bool, int?, int>? launch = null, Action<string>? forceClose = null)
    {
        _pending = Path.Combine(Path.GetFullPath(stateDirectory), "renderer-restart.pending");
        _wallpaperProfile = Path.Combine(Path.GetFullPath(stateDirectory), "WallpaperProfile");
        _dreamSkinState = dreamSkinState;
        _readProcesses = readProcesses ?? ChatGptProcesses.ReadAsync;
        _findOfficialExecutable = findOfficialExecutable ?? FindOfficialExecutable;
        _launch = launch ?? LaunchOfficial;
        _forceClose = forceClose ?? ChatGptProcesses.ForceCloseOfficial;

        _diagnostics = diagnostics;
        _restartRequired = File.Exists(_pending);
    }

    public CdpPortStatus PortStatus
    {
        get
        {
            if (_connection is { IsOpen: true })
                return CdpPortStatus.Open;

            lock (_recoveryState)
            {
                // A marker discovered after startup carries the same risk as one present at startup.
                // Only verified process exit can clear it, even if the file disappears first.
                if (!_restartRequired && File.Exists(_pending))
                    _restartRequired = true;
                return _restartRequired ? CdpPortStatus.ClosureUnconfirmed : CdpPortStatus.Closed;
            }
        }
    }

    private Task<CdpCapability?> CheckDreamSkinAsync(CancellationToken cancellationToken) =>
        Task.Run(() => DreamSkinSession.GetBlockReason(_dreamSkinState), cancellationToken);

    public async Task<RendererConnectionResult> StartAsync(CancellationToken cancellationToken, bool useWallpaperProfile = false)
    {
        RendererConnectionResult BlockedStart(CdpCapability reason)
        {
            var current = PortStatus;
            return new(current == CdpPortStatus.Closed ? reason : CdpCapability.AppMustExit, current);
        }

        var elapsed = Stopwatch.StartNew();
        await _diagnostics.RecordAsync("appearance", useWallpaperProfile ? "launch-wallpaper-profile" : "launch-current-profile")
            .ConfigureAwait(false);
        if (PortStatus != CdpPortStatus.Closed)
            return new(CdpCapability.AppMustExit, PortStatus);

        var failure = CdpCapability.Unknown;
        try
        {
            if (await CheckDreamSkinAsync(cancellationToken).ConfigureAwait(false) is { } reason)
                return BlockedStart(reason);

            var app = await _readProcesses(cancellationToken).ConfigureAwait(false);
            var status = PortStatus;
            if (!app.HasExited || status != CdpPortStatus.Closed)
                return new(CdpCapability.AppMustExit, status);

            var executable = await Task.Run(() => _findOfficialExecutable(useWallpaperProfile), cancellationToken)
                .ConfigureAwait(false);
            if (executable is null)
                return BlockedStart(CdpCapability.OfficialAppUnavailable);

            failure = CdpCapability.AppActivationFailed;
            int? port = useWallpaperProfile ? null : ChatGptDebugLauncher.SelectLoopbackPort();
            if (useWallpaperProfile)
                await Task.Run(() => PrepareWallpaperProfile(_wallpaperProfile), cancellationToken).ConfigureAwait(false);

            // Package lookup and profile preparation can take time. Confirm exit again immediately before launch.
            if (await CheckDreamSkinAsync(cancellationToken).ConfigureAwait(false) is { } conflict)
                return BlockedStart(conflict);
            var launchState = await _readProcesses(cancellationToken).ConfigureAwait(false);
            status = PortStatus;
            if (!launchState.HasExited || status != CdpPortStatus.Closed)
                return new(CdpCapability.AppMustExit, status);

            var activation = await ActivateWithRecoveryAsync(
                () => _launch(executable, useWallpaperProfile, port), cancellationToken).ConfigureAwait(false);
            if (activation is not { } launched)
                return new(CdpCapability.DebugLaunchDenied, PortStatus);

            failure = CdpCapability.ProcessUnverified;
            using var process = Process.GetProcessById(launched.ProcessId);
            var started = process.StartTime.ToUniversalTime();
            if (started < launched.Before || !ChatGptProcesses.IsSameOfficialProcess(launched.ProcessId, started, executable))
                return new(failure, PortStatus);
            await _diagnostics.RecordElapsedAsync("appearance", "launch-process-verified", elapsed).ConfigureAwait(false);
            _processId = launched.ProcessId;

            bool OwnerMatches(int candidate) => ChatGptProcesses.IsSameOfficialProcess(launched.ProcessId, started, executable)
                && VerifiedDebugListener.IsOwnedLoopbackListener(candidate, launched.ProcessId);

            failure = CdpCapability.NoVerifiedListener;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(useWallpaperProfile ? 30 : 20));
            // In wallpaper profile mode, a fresh port file proves Chromium opened the selected profile.
            var verifiedPort = await WaitForVerifiedListenerAsync(
                () => (port ?? WallpaperDebugPort.Read(_wallpaperProfile, launched.Before)) is { } candidate
                    && OwnerMatches(candidate) ? candidate : null,
                () => process.HasExited, timeout.Token).ConfigureAwait(false);
            if (verifiedPort is not { } listenerPort)
                return new(CdpCapability.ProcessUnverified, PortStatus);

            failure = CdpCapability.RendererUnverified;
            await _diagnostics.RecordElapsedAsync("appearance", "launch-listener-verified", elapsed).ConfigureAwait(false);
            var connection = await LoopbackCdpConnection.ConnectAsync(listenerPort, () => OwnerMatches(listenerPort), timeout.Token)
                .ConfigureAwait(false);
            return AttachConnection(connection) ? new(CdpCapability.Started, CdpPortStatus.Open) : new(failure, PortStatus);
        }
        catch (Exception error) when (ChatGptDebugLauncher.IsAccessDenied(error))
        {
            return new(CdpCapability.AccessDenied, PortStatus);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
            && failure is CdpCapability.NoVerifiedListener or CdpCapability.RendererUnverified)
        {
            return new(failure, PortStatus);
        }
        catch (Exception error) when (IsRendererError(error))
        {
            return new(failure, PortStatus);
        }
    }

    internal static async Task<int?> WaitForVerifiedListenerAsync(Func<int?> probe, Func<bool> processHasExited,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            // Port file reads and native listener checks can outlast the startup deadline.
            var verifiedPort = await Task.Run(probe, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (verifiedPort is not null || processHasExited())
                return verifiedPort;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }

    internal bool AttachConnection(LoopbackCdpConnection connection)
    {
        _connection = connection;
        connection.ConnectionLost += OnConnectionLost;
        if (connection.IsOpen)
            return true;

        OnConnectionLost(connection, EventArgs.Empty);
        return false;
    }

    internal async Task<(int ProcessId, DateTime Before)?> ActivateWithRecoveryAsync(Func<int> launch,
        CancellationToken cancellationToken)
    {
        var activation = await Task.Run<(int ProcessId, DateTime Before)?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteRestartMarker();
            RecoveryStateChanged?.Invoke(this, EventArgs.Empty);
            if (cancellationToken.IsCancellationRequested)
                return null;

            var before = DateTime.UtcNow;
            try
            {
                return (launch(), before);
            }
            catch (Exception error) when (ChatGptDebugLauncher.IsAccessDenied(error))
            {
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);

        if (activation is null)
        {
            try
            {
                if ((await _readProcesses(CancellationToken.None).ConfigureAwait(false)).HasExited)
                    await Task.Run(ClearRestartMarker).ConfigureAwait(false);
            }
            catch (Exception error) when (IsRendererError(error))
            {
                // Keep the recovery warning if Windows cannot confirm closure or remove the record.
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return activation;
    }

    private void WriteRestartMarker()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_pending)!);
        using var journal = new FileStream(_pending, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        lock (_recoveryState)
            _restartRequired = true;
        journal.WriteByte(1);
        journal.Flush(flushToDisk: true);
    }

    private static void PrepareWallpaperProfile(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("The wallpaper profile path contains a reparse point.");
        }
        Directory.CreateDirectory(path);
    }

    private int LaunchOfficial(string executable, bool useWallpaperProfile, int? port) =>
        useWallpaperProfile
            ? ChatGptDebugLauncher.LaunchWallpaper(executable, _wallpaperProfile,
                () => _ = _diagnostics.RecordAsync("appearance", "launch-package-fallback"),
                () => _readProcesses(CancellationToken.None).GetAwaiter().GetResult().HasExited)
            : ChatGptDebugLauncher.Activate(port);

    internal static TimeSpan GetThemeTimeout(int wallpaperBytes, bool hasPalette = false) =>
        // Surface readiness can consume 15 seconds; keep the previous 17-second transfer and probe budget.
        wallpaperBytes > 0 ? LoopbackCdpConnection.WallpaperSurfaceTimeout + TimeSpan.FromSeconds(17)
            : (hasPalette ? LoopbackCdpConnection.WallpaperSurfaceTimeout : TimeSpan.Zero) + TimeSpan.FromSeconds(5);

    public async Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, int transparency,
        CancellationToken cancellationToken)
    {
        if (_connection is not { } connection)
            return ThemeChangeResult.Failed;

        WallpaperTransparency.EnsureValid(transparency);
        var elapsed = Stopwatch.StartNew();
        var wallpaperBytes = theme?.Manifest.Wallpaper is null ? 0 : theme.WallpaperBytes.Length;
        var palette = theme?.Palette;
        if (wallpaperBytes > 0)
        {
            await RestoreWallpaperWindowAsync(cancellationToken).ConfigureAwait(false);
            await _diagnostics.RecordAsync("appearance", "stylesheet-wallpaper",
                new(DiagnosticUnit.Bytes, wallpaperBytes)).ConfigureAwait(false);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(GetThemeTimeout(wallpaperBytes, palette is not null));
        var stylesheetWritten = false;
        try
        {
            Action<Utf8JsonWriter>? writeStyle = theme is not null && (wallpaperBytes > 0 || palette is not null || theme.Manifest.Css.Length > 0)
                ? writer => WallpaperStyle.WriteCss(theme, writer, timeout.Token) : null;
            try
            {
                stylesheetWritten = await Task.Run(() => connection.SetStyleAsync(writeStyle, wallpaperBytes, timeout.Token,
                        requireSurface: palette is not null),
                    timeout.Token).ConfigureAwait(false);
            }
            catch (InvalidDataException) when (theme is null && connection.IsOpen && !timeout.IsCancellationRequested)
            {
                // A rejected clear can leave the other sheet active even though the connection is usable.
                await connection.SetTintAsync(writeTint: null, timeout.Token).ConfigureAwait(false);
                throw;
            }
            await _diagnostics.RecordElapsedAsync("appearance", stylesheetWritten ? "stylesheet-acknowledged" : "stylesheet-surface-missing",
                elapsed).ConfigureAwait(false);
            if (!stylesheetWritten)
                return ThemeChangeResult.WallpaperSurfaceUnavailable;
            // The tint keeps its own stylesheet, so a later transparency change never repeats the transfer.
            await connection.SetTintAsync(
                wallpaperBytes > 0 ? writer => WallpaperStyle.WriteTint(transparency, writer) : null, timeout.Token)
                .ConfigureAwait(false);
            if (wallpaperBytes == 0 && palette is null)
                return ThemeChangeResult.Completed;

            return await VerifyWallpaperPaintAsync(connection, wallpaperBytes > 0 ? transparency : null,
                palette, elapsed, timeout.Token).ConfigureAwait(false)
                ? ThemeChangeResult.Completed : ThemeChangeResult.WallpaperNotRendered;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Dispose();
            await _diagnostics.RecordElapsedAsync("appearance", stylesheetWritten ? "wallpaper-probe-timeout" : "stylesheet-timeout",
                elapsed).ConfigureAwait(false);
            return ThemeChangeResult.Failed;
        }
        catch (Exception error) when (IsRendererError(error))
        {
            await _diagnostics.RecordElapsedAsync("appearance", stylesheetWritten ? "wallpaper-probe-failed" : "stylesheet-rejected",
                elapsed).ConfigureAwait(false);
            return ThemeChangeResult.Failed;
        }
    }

    public async Task<bool> VerifyAppliedWallpaperAsync(int transparency, CancellationToken cancellationToken,
        ThemePalette? palette = null)
    {
        if (_connection is not { } connection)
            return false;

        WallpaperTransparency.EnsureValid(transparency);
        var elapsed = Stopwatch.StartNew();
        await RestoreWallpaperWindowAsync(cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            // A connection request verifies the process and TCP listener synchronously before sending.
            return await Task.Run(() => VerifyWallpaperPaintAsync(connection, transparency, palette, elapsed, timeout.Token),
                timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await _diagnostics.RecordElapsedAsync("appearance", "wallpaper-probe-timeout", elapsed).ConfigureAwait(false);
            return false;
        }
        catch (Exception error) when (IsRendererError(error))
        {
            await _diagnostics.RecordElapsedAsync("appearance", "wallpaper-probe-failed", elapsed).ConfigureAwait(false);
            return false;
        }
    }

    private Task RestoreWallpaperWindowAsync(CancellationToken cancellationToken) => _processId is { } processId
        ? ChatGptWindow.RestoreForegroundAsync(processId, cancellationToken) : Task.CompletedTask;

    private async Task<bool> VerifyWallpaperPaintAsync(LoopbackCdpConnection connection, int? transparency,
        ThemePalette? palette, Stopwatch elapsed, CancellationToken cancellationToken)
    {
        var verification = await connection.VerifyWallpaperAsync(transparency, cancellationToken, palette).ConfigureAwait(false);
        var activity = verification switch
        {
            WallpaperRenderStatus.Verified => transparency is null ? "palette-verified" : "wallpaper-verified",
            WallpaperRenderStatus.SurfaceMissing => "wallpaper-surface-lost",
            WallpaperRenderStatus.BackgroundMissing => "wallpaper-background-missing",
            WallpaperRenderStatus.BackgroundCovered => "wallpaper-background-covered",
            WallpaperRenderStatus.ImageUnavailable => "wallpaper-image-unavailable",
            _ => throw new InvalidOperationException("Unknown wallpaper verification result.")
        };
        await _diagnostics.RecordElapsedAsync("appearance", activity, elapsed).ConfigureAwait(false);
        return verification == WallpaperRenderStatus.Verified;
    }

    public async Task<ThemeChangeResult> SetTransparencyAsync(int transparency, CancellationToken cancellationToken)
    {
        if (_connection is not { } connection)
            return ThemeChangeResult.Failed;

        WallpaperTransparency.EnsureValid(transparency);
        var elapsed = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var verification = await Task.Run(async () =>
            {
                await connection.SetTintAsync(writer => WallpaperStyle.WriteTint(transparency, writer), timeout.Token)
                    .ConfigureAwait(false);
                await _diagnostics.RecordElapsedAsync("appearance", "transparency-acknowledged", elapsed).ConfigureAwait(false);
                return await connection.VerifyTintAsync(transparency, timeout.Token).ConfigureAwait(false);
            }, timeout.Token).ConfigureAwait(false);
            var activity = verification switch
            {
                WallpaperRenderStatus.Verified => "transparency-verified",
                WallpaperRenderStatus.SurfaceMissing => "transparency-surface-lost",
                WallpaperRenderStatus.BackgroundMissing => "transparency-background-missing",
                WallpaperRenderStatus.BackgroundCovered => "transparency-background-covered",
                WallpaperRenderStatus.ImageUnavailable => "transparency-image-unavailable",
                _ => throw new InvalidOperationException("Unknown wallpaper verification result.")
            };
            await _diagnostics.RecordElapsedAsync("appearance", activity, elapsed).ConfigureAwait(false);
            return verification == WallpaperRenderStatus.Verified
                ? ThemeChangeResult.Completed
                : ThemeChangeResult.WallpaperNotRendered;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Dispose();
            await _diagnostics.RecordElapsedAsync("appearance", "transparency-timeout", elapsed).ConfigureAwait(false);
            return ThemeChangeResult.Failed;
        }
        catch (Exception error) when (IsRendererError(error))
        {
            await _diagnostics.RecordElapsedAsync("appearance", "transparency-rejected", elapsed).ConfigureAwait(false);
            return ThemeChangeResult.Failed;
        }
    }

    // This action only handles the blocked start. It must never clear a running session's recovery record.
    public async Task<ChatGptCloseResult> CloseForEnableAsync()
    {
        if (PortStatus != CdpPortStatus.Closed)
            return ChatGptCloseResult.Unverified;
        try
        {
            var snapshot = await _readProcesses(CancellationToken.None).ConfigureAwait(false);
            return await CloseVerifiedProcessesAsync(snapshot, beforeEnable: true).ConfigureAwait(false);
        }
        catch (Exception error) when (ChatGptDebugLauncher.IsAccessDenied(error))
        {
            return ChatGptCloseResult.AccessDenied;
        }
        catch (Exception error) when (IsRendererError(error))
        {
            return ChatGptCloseResult.Failed;
        }
    }

    private async Task<ChatGptCloseResult> CloseVerifiedProcessesAsync(ChatGptProcessState snapshot, bool beforeEnable)
    {
        if (snapshot.HasExited)
            return ChatGptCloseResult.Exited;
        if (snapshot.StartTimes.Count == 0)
            return snapshot.AccessDenied ? ChatGptCloseResult.AccessDenied : ChatGptCloseResult.Unverified;

        var executable = await Task.Run(() => _findOfficialExecutable(true)).ConfigureAwait(false);
        if (executable is null)
            return ChatGptCloseResult.Unverified;
        if (beforeEnable)
        {
            // A conflicting session can appear while the save-work confirmation is open.
            var conflict = await CheckDreamSkinAsync(CancellationToken.None).ConfigureAwait(false);
            if (conflict is not null)
                return conflict == CdpCapability.DreamSkinActive
                    ? ChatGptCloseResult.DreamSkinActive : ChatGptCloseResult.DreamSkinStateUnverified;
            if (PortStatus != CdpPortStatus.Closed)
                return ChatGptCloseResult.Unverified;
        }

        var denied = false;
        try
        {
            await Task.Run(() => _forceClose(executable)).ConfigureAwait(false);
        }
        catch (Exception error) when (ChatGptDebugLauncher.IsAccessDenied(error))
        {
            denied = true;
        }

        // A successful termination request does not imply that the background processes have stopped.
        var wait = Stopwatch.StartNew();
        while (true)
        {
            var remaining = await _readProcesses(CancellationToken.None).ConfigureAwait(false);
            if (remaining.HasExited)
                return ChatGptCloseResult.Exited;
            if (remaining.HasUnknownProcess || remaining.AccessDenied)
                return denied || remaining.AccessDenied ? ChatGptCloseResult.AccessDenied : ChatGptCloseResult.Unverified;
            // A denial for one process must not cut short the wait for other verified processes to exit.
            if (wait.Elapsed >= TimeSpan.FromSeconds(5))
                return denied ? ChatGptCloseResult.AccessDenied : ChatGptCloseResult.StillRunning;
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    private enum SessionAction { Restore, Exit, ForceExit }

    public Task<RendererRestoreResult> RestoreAsync(CancellationToken cancellationToken) =>
        RestoreCoreAsync(SessionAction.Restore, cancellationToken);

    public Task<RendererRestoreResult> PrepareForExitAsync(bool forceClose) =>
        RestoreCoreAsync(forceClose ? SessionAction.ForceExit : SessionAction.Exit, CancellationToken.None);

    private async Task<RendererRestoreResult> RestoreCoreAsync(SessionAction action, CancellationToken cancellationToken)
    {
        if (PortStatus == CdpPortStatus.Closed)
            return new(true, CdpPortStatus.Closed);

        try
        {
            var process = await _readProcesses(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var exited = action == SessionAction.ForceExit
                ? await CloseVerifiedProcessesAsync(process, beforeEnable: false).ConfigureAwait(false) == ChatGptCloseResult.Exited
                : process.HasExited;
            if (!exited)
            {
                // A blocked exit must leave the live wallpaper and its recovery record intact.
                if (action != SessionAction.Restore)
                    return new(false, PortStatus);

                // Once restoration starts, finish both clears within SetThemeAsync's deadline.
                // Cancelling a command after sending it would invalidate the connection with the result unknown.
                var cleared = _connection is not null
                    && await SetThemeAsync(null, 0, CancellationToken.None).ConfigureAwait(false) == ThemeChangeResult.Completed;
                var status = PortStatus == CdpPortStatus.Open ? CdpPortStatus.Open : CdpPortStatus.ClosureUnconfirmed;
                return new(cleared, status);
            }

            // Closure is complete once every ChatGPT process has exited. Never relaunch it from here.
            Dispose();
            try
            {
                await Task.Run(ClearRestartMarker).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return new(true, CdpPortStatus.ClosureUnconfirmed) { RecordCleanupFailed = true };
            }

            // Another session may already have written a new record during cleanup.
            return new(true, PortStatus);
        }
        catch (Exception error) when (IsRendererError(error))
        {
            return new(false, CdpPortStatus.ClosureUnconfirmed);
        }
    }

    private void ClearRestartMarker()
    {
        try
        {
            File.Delete(_pending);
        }
        catch (DirectoryNotFoundException)
        {
            // The marker's directory was already removed.
        }
        lock (_recoveryState)
            _restartRequired = false;
        RecoveryStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string? FindOfficialExecutable(bool requireStoreSignature)
    {
        var package = WindowsChatGptPackageInstaller.FindInstalled(new PackageManager());
        if (requireStoreSignature && (package?.SignatureKind != PackageSignatureKind.Store || package.IsDevelopmentMode))
            return null;
        return package is null ? null : Path.Combine(package.InstalledLocation.Path, "app", "ChatGPT.exe");
    }

    private static bool IsRendererError(Exception error) =>
        error is IOException or HttpRequestException or WebSocketException or JsonException or InvalidDataException
            or COMException or Win32Exception or KeyNotFoundException or InvalidOperationException
            or UnauthorizedAccessException or ArgumentException;

    private void OnConnectionLost(object? sender, EventArgs args)
    {
        if (sender is not LoopbackCdpConnection connection ||
            !ReferenceEquals(Interlocked.CompareExchange(ref _connection, null, connection), connection))
            return;

        connection.ConnectionLost -= OnConnectionLost;
        connection.Dispose();
        if (connection.FailureActivity is { } activity)
            _ = _diagnostics.RecordAsync("appearance", activity);
        ConnectionLost?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _connection, null) is not { } connection)
            return;

        connection.ConnectionLost -= OnConnectionLost;
        connection.Dispose();
    }
}
