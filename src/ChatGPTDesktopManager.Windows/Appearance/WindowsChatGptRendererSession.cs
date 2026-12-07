using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Appearance;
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
    private volatile bool _restartRequired;
    private LoopbackCdpConnection? _connection;
    public event EventHandler? ConnectionLost;

    public WindowsChatGptRendererSession(string stateDirectory) : this(stateDirectory, DreamSkinSession.DefaultStateFile) { }

    internal WindowsChatGptRendererSession(string stateDirectory, string dreamSkinState,
        Func<CancellationToken, Task<ChatGptProcessState>>? readProcesses = null, Action? restart = null)
    {
        _pending = Path.Combine(Path.GetFullPath(stateDirectory), "renderer-restart.pending");
        _wallpaperProfile = Path.Combine(Path.GetFullPath(stateDirectory), "WallpaperProfile");
        _dreamSkinState = dreamSkinState;
        _readProcesses = readProcesses ?? ChatGptProcesses.ReadAsync;
        _restart = restart ?? (() => ChatGptDebugLauncher.Activate(null));
        _restartRequired = File.Exists(_pending);
    }

    public CdpPortStatus PortStatus => _connection is { IsOpen: true }
        ? CdpPortStatus.Open
        : _restartRequired || File.Exists(_pending) ? CdpPortStatus.ClosureUnconfirmed : CdpPortStatus.Closed;

    public async Task<RendererConnectionResult> StartAsync(CancellationToken cancellationToken, bool useWallpaperProfile = false)
    {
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
            var port = ChatGptDebugLauncher.SelectLoopbackPort();
            var activation = await Task.Run(() => ActivateDebugSession(port, useWallpaperProfile ? executable : null),
                cancellationToken).ConfigureAwait(false);

            failure = CdpCapability.ProcessUnverified;
            using var process = Process.GetProcessById(activation.ProcessId);
            var started = process.StartTime.ToUniversalTime();
            if (started < activation.Before || !ChatGptProcesses.IsSameOfficialProcess(activation.ProcessId, started, executable))
                return new(failure, PortStatus);

            bool OwnerMatches() => ChatGptProcesses.IsSameOfficialProcess(activation.ProcessId, started, executable)
                && VerifiedDebugListener.IsOwnedLoopbackListener(port, activation.ProcessId);

            failure = CdpCapability.NoVerifiedListener;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(useWallpaperProfile ? 30 : 10));
            while (!OwnerMatches())
            {
                if (process.HasExited)
                    return new(CdpCapability.ProcessUnverified, PortStatus);
                await Task.Delay(250, timeout.Token).ConfigureAwait(false);
            }

            failure = CdpCapability.RendererUnverified;
            var connection = await LoopbackCdpConnection.ConnectAsync(port, OwnerMatches, timeout.Token)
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
        catch (Exception error) when (error is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 }
            || error.HResult == unchecked((int)0x80070005))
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

    private (int ProcessId, DateTime Before) ActivateDebugSession(int port, string? executable)
    {
        if (executable is not null)
            PrepareWallpaperProfile(_wallpaperProfile);
        Directory.CreateDirectory(Path.GetDirectoryName(_pending)!);
        using (var journal = new FileStream(_pending, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            _restartRequired = true;
            journal.WriteByte(1);
            journal.Flush(flushToDisk: true);
        }
        var before = DateTime.UtcNow;
        if (executable is null)
            return (ChatGptDebugLauncher.Activate(port), before);

        // Owl activation can interpret Chromium arguments as a URL. Start the verified Store executable directly.
        using var process = Process.Start(ChatGptDebugLauncher.CreateWallpaperLaunch(executable, port, _wallpaperProfile));
        return (process?.Id ?? throw new InvalidOperationException("ChatGPT did not return a process ID."), before);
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

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var wallpaperBytes = theme?.Manifest.Wallpaper is null ? 0 : theme.WallpaperBytes.Length;
        timeout.CancelAfter(TimeSpan.FromSeconds(wallpaperBytes > 0 ? 12 : 5));
        try
        {
            Action<Utf8JsonWriter>? writeStyle = theme is not null && (wallpaperBytes > 0 || theme.Manifest.Css.Length > 0)
                ? writer => WriteCss(theme, writer, timeout.Token) : null;
            var applied = await Task.Run(() => connection.SetStyleAsync(writeStyle, wallpaperBytes, timeout.Token),
                timeout.Token).ConfigureAwait(false);
            return applied ? ThemeChangeResult.Completed : ThemeChangeResult.WallpaperSurfaceUnavailable;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Dispose();
            return ThemeChangeResult.Failed;
        }
        catch (Exception error) when (IsRendererError(error))
        {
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

    internal static void WriteCss(ValidatedTheme theme, Utf8JsonWriter writer, CancellationToken cancellationToken)
    {
        theme.Manifest.Validate();
        var wallpaper = theme.Manifest.Wallpaper;
        if (wallpaper is null || theme.WallpaperBytes.IsEmpty)
        {
            writer.WriteStringValue(theme.Manifest.Css);
            return;
        }

        var mime = wallpaper.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg";
        var prefix = $$"""
            {{theme.Manifest.Css}}
            {{LoopbackCdpConnection.MainSurfaceSelector}} {
                --desktop-manager-wallpaper-tint: color-mix(in srgb, var(--color-token-main-surface-primary, Canvas) 78%, transparent);
                background-image: linear-gradient(var(--desktop-manager-wallpaper-tint), var(--desktop-manager-wallpaper-tint)),
                    url("data:{{mime}};base64,
            """;
        const string suffix = $$"""
            ") !important;
                background-position: center;
                background-repeat: no-repeat;
                background-size: cover;
            }
            {{LoopbackCdpConnection.MainSurfaceSelector}}
                :is([data-app-shell-page-surface], .thread-scroll-container):not([data-app-shell-active-page=false], [data-app-shell-active-page=false] *) {
                background-color: transparent !important;
            }
            """;

        writer.WriteStringValueSegment(prefix.AsSpan(), isFinalSegment: false);
        const int charactersPerBlock = 4 * 1024;
        const int bytesPerBlock = charactersPerBlock / 4 * 3;
        Span<char> encoded = stackalloc char[charactersPerBlock];
        var remaining = theme.WallpaperBytes.Span;
        while (!remaining.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(remaining.Length, bytesPerBlock);
            if (!Convert.TryToBase64Chars(remaining[..length], encoded, out var written))
                throw new InvalidOperationException("Unable to encode the wallpaper.");
            writer.WriteStringValueSegment(encoded[..written], isFinalSegment: false);
            remaining = remaining[length..];
        }
        writer.WriteStringValueSegment(suffix.AsSpan(), isFinalSegment: true);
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
