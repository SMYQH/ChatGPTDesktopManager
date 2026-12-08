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

public sealed class WindowsChatGptRendererSession : IChatGptRendererSession, IDisposable
{
    private readonly string _pending;
    private readonly string _wallpaperProfile;
    private readonly string _dreamSkinState;
    private readonly Func<CancellationToken, Task<ChatGptProcessState>> _readProcesses;
    private readonly Action _restart;
    private readonly IDiagnosticLog? _diagnostics;
    private volatile bool _restartRequired;
    private LoopbackCdpConnection? _connection;
    public event EventHandler? ConnectionLost;

    public WindowsChatGptRendererSession(string stateDirectory, IDiagnosticLog? diagnostics = null)
        : this(stateDirectory, DreamSkinSession.DefaultStateFile, diagnostics: diagnostics) { }

    internal WindowsChatGptRendererSession(string stateDirectory, string dreamSkinState,
        Func<CancellationToken, Task<ChatGptProcessState>>? readProcesses = null, Action? restart = null,
        IDiagnosticLog? diagnostics = null)
    {
        _pending = Path.Combine(Path.GetFullPath(stateDirectory), "renderer-restart.pending");
        _wallpaperProfile = Path.Combine(Path.GetFullPath(stateDirectory), "WallpaperProfile");
        _dreamSkinState = dreamSkinState;
        _readProcesses = readProcesses ?? ChatGptProcesses.ReadAsync;
        _restart = restart ?? (() => ChatGptDebugLauncher.Activate(null));
        _diagnostics = diagnostics;
        _restartRequired = File.Exists(_pending);
    }

    public CdpPortStatus PortStatus => _connection is { IsOpen: true }
        ? CdpPortStatus.Open
        : _restartRequired || File.Exists(_pending) ? CdpPortStatus.ClosureUnconfirmed : CdpPortStatus.Closed;

    public async Task<RendererConnectionResult> StartAsync(CancellationToken cancellationToken, bool useWallpaperProfile = false)
    {
        var elapsed = Stopwatch.StartNew();
        await _diagnostics.RecordAsync("appearance", useWallpaperProfile ? "launch-wallpaper-profile" : "launch-current-profile")
            .ConfigureAwait(false);
        if (PortStatus != CdpPortStatus.Closed)
            return new(CdpCapability.AppMustExit, PortStatus);

        var failure = CdpCapability.Unknown;
        try
        {
            var conflict = await Task.Run(() => DreamSkinSession.GetBlockReason(_dreamSkinState), cancellationToken)
                .ConfigureAwait(false);
            if (conflict is { } reason)
                return new(reason, CdpPortStatus.Closed);

            var app = await _readProcesses(cancellationToken).ConfigureAwait(false);
            if (!app.HasExited)
                return new(CdpCapability.AppMustExit, CdpPortStatus.Closed);

            var executable = await Task.Run(() => FindOfficialExecutable(useWallpaperProfile), cancellationToken)
                .ConfigureAwait(false);
            if (executable is null)
                return new(CdpCapability.OfficialAppUnavailable, CdpPortStatus.Closed);

            failure = CdpCapability.AppActivationFailed;
            int? port = useWallpaperProfile ? null : ChatGptDebugLauncher.SelectLoopbackPort();
            if (useWallpaperProfile)
                await Task.Run(() => PrepareWallpaperProfile(_wallpaperProfile), cancellationToken).ConfigureAwait(false);
            var activation = await ActivateWithRecoveryAsync(
                () => useWallpaperProfile ? ChatGptDebugLauncher.LaunchWallpaper(executable, _wallpaperProfile,
                    () => _ = _diagnostics.RecordAsync("appearance", "launch-package-fallback"))
                    : ChatGptDebugLauncher.Activate(port), cancellationToken).ConfigureAwait(false);
            if (activation is not { } launched)
                return new(CdpCapability.DebugLaunchDenied, PortStatus);

            failure = CdpCapability.ProcessUnverified;
            using var process = Process.GetProcessById(launched.ProcessId);
            var started = process.StartTime.ToUniversalTime();
            if (started < launched.Before || !ChatGptProcesses.IsSameOfficialProcess(launched.ProcessId, started, executable))
                return new(failure, PortStatus);
            await _diagnostics.RecordElapsedAsync("appearance", "launch-process-verified", elapsed).ConfigureAwait(false);

            bool OwnerMatches(int candidate) => ChatGptProcesses.IsSameOfficialProcess(launched.ProcessId, started, executable)
                && VerifiedDebugListener.IsOwnedLoopbackListener(candidate, launched.ProcessId);

            failure = CdpCapability.NoVerifiedListener;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(useWallpaperProfile ? 30 : 10));
            // In wallpaper profile mode, a fresh port file proves Chromium opened the selected profile.
            int verifiedPort;
            while (true)
            {
                if ((port ?? WallpaperDebugPort.Read(_wallpaperProfile, launched.Before)) is { } candidate
                    && OwnerMatches(candidate))
                {
                    verifiedPort = candidate;
                    break;
                }
                if (process.HasExited)
                    return new(CdpCapability.ProcessUnverified, PortStatus);
                await Task.Delay(250, timeout.Token).ConfigureAwait(false);
            }

            failure = CdpCapability.RendererUnverified;
            await _diagnostics.RecordElapsedAsync("appearance", "launch-listener-verified", elapsed).ConfigureAwait(false);
            var connection = await LoopbackCdpConnection.ConnectAsync(verifiedPort, () => OwnerMatches(verifiedPort), timeout.Token)
                .ConfigureAwait(false);
            _connection = connection;
            connection.ConnectionLost += OnConnectionLost;
            if (!connection.IsOpen)
            {
                OnConnectionLost(connection, EventArgs.Empty);
                return new(failure, PortStatus);
            }
            return new(CdpCapability.Started, CdpPortStatus.Open);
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

    internal async Task<(int ProcessId, DateTime Before)?> ActivateWithRecoveryAsync(Func<int> launch,
        CancellationToken cancellationToken)
    {
        var activation = await Task.Run<(int ProcessId, DateTime Before)?>(() =>
        {
            WriteRestartMarker();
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
        return activation;
    }

    private void WriteRestartMarker()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_pending)!);
        using var journal = new FileStream(_pending, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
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

    public async Task<ThemeChangeResult> SetThemeAsync(ValidatedTheme? theme, CancellationToken cancellationToken)
    {
        if (_connection is not { } connection)
            return ThemeChangeResult.Failed;

        var elapsed = Stopwatch.StartNew();
        var wallpaperBytes = theme?.Manifest.Wallpaper is null ? 0 : theme.WallpaperBytes.Length;
        if (wallpaperBytes > 0)
            await _diagnostics.RecordAsync("appearance", "stylesheet-wallpaper",
                new(DiagnosticUnit.Bytes, wallpaperBytes)).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(wallpaperBytes > 0 ? 25 : 5));
        var stylesheetWritten = false;
        try
        {
            Action<Utf8JsonWriter>? writeStyle = theme is not null && (wallpaperBytes > 0 || theme.Manifest.Css.Length > 0)
                ? writer => WallpaperStyle.WriteCss(theme, writer, timeout.Token) : null;
            stylesheetWritten = await Task.Run(() => connection.SetStyleAsync(writeStyle, wallpaperBytes, timeout.Token),
                timeout.Token).ConfigureAwait(false);
            await _diagnostics.RecordElapsedAsync("appearance", stylesheetWritten ? "stylesheet-acknowledged" : "stylesheet-surface-missing",
                elapsed).ConfigureAwait(false);
            if (!stylesheetWritten)
                return ThemeChangeResult.WallpaperSurfaceUnavailable;
            if (wallpaperBytes == 0)
                return ThemeChangeResult.Completed;

            var verification = await connection.VerifyWallpaperAsync(timeout.Token).ConfigureAwait(false);
            var activity = verification switch
            {
                WallpaperRenderStatus.Verified => "wallpaper-verified",
                WallpaperRenderStatus.SurfaceMissing => "wallpaper-surface-lost",
                WallpaperRenderStatus.BackgroundMissing => "wallpaper-background-missing",
                WallpaperRenderStatus.BackgroundCovered => "wallpaper-background-covered",
                WallpaperRenderStatus.ImageUnavailable => "wallpaper-image-unavailable",
                _ => throw new InvalidOperationException("Unknown wallpaper verification result.")
            };
            await _diagnostics.RecordElapsedAsync("appearance", activity, elapsed).ConfigureAwait(false);
            return verification == WallpaperRenderStatus.Verified ? ThemeChangeResult.Completed : ThemeChangeResult.Failed;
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

    public async Task<RendererRestoreResult> RestoreAsync(CancellationToken cancellationToken)
    {
        if (PortStatus == CdpPortStatus.Closed)
            return new(true, CdpPortStatus.Closed);

        try
        {
            var process = await _readProcesses(cancellationToken).ConfigureAwait(false);
            if (!process.HasExited)
            {
                var cleared = _connection is not null
                    && await SetThemeAsync(null, cancellationToken).ConfigureAwait(false) == ThemeChangeResult.Completed;
                return new(cleared, CdpPortStatus.ClosureUnconfirmed);
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Complete the normal restart once closure has been recorded.
            Dispose();
            try
            {
                await Task.Run(ClearRestartMarker).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return new(true, CdpPortStatus.ClosureUnconfirmed) { RecordCleanupFailed = true };
            }

            try
            {
                await Task.Run(_restart).ConfigureAwait(false);
            }
            catch (Exception error) when (IsRendererError(error))
            {
                return new(true, CdpPortStatus.Closed) { RestartFailed = true };
            }

            return new(true, CdpPortStatus.Closed);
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
        _restartRequired = false;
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
