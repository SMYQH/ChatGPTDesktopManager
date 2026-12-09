using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ChatGPTDesktopManager.Windows.Appearance;

/// <summary>
/// Brings the ChatGPT window back to the foreground. A minimized or fully hidden window throttles its
/// renderer, so the conversation surface a wallpaper needs can take far longer to appear.
/// </summary>
internal static class ChatGptWindow
{
    private const int Restore = 9;
    private const int Show = 5;
    private static readonly TimeSpan ForegroundWait = TimeSpan.FromSeconds(1);

    internal static Task<bool> RestoreForegroundAsync(int processId, CancellationToken cancellationToken) =>
        TryRestoreAsync(token => RestoreForeground(processId, token), ForegroundWait, cancellationToken);

    internal static async Task<bool> TryRestoreAsync(Func<CancellationToken, bool> restoreWindow, TimeSpan wait,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(wait);
        var token = deadline.Token;
        try
        {
            // Cancellation bounds the wait even if a native call has already started.
            var restored = await Task.Run(() => restoreWindow(token), token).WaitAsync(token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return restored;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>
    /// Restores and focuses the window that belongs to the launched process. The call is best effort:
    /// the renderer probe decides whether the wallpaper applies.
    /// </summary>
    internal static bool RestoreForeground(int processId, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var process = Process.GetProcessById(processId);
            var window = process.MainWindowHandle;
            if (window == IntPtr.Zero)
            {
                // A window hidden to the tray is excluded from Process.MainWindowHandle.
                window = FindHiddenWindow(processId);
                if (window == IntPtr.Zero)
                    return false;
                cancellationToken.ThrowIfCancellationRequested();
                ShowWindowAsync(window, Show);
            }
            else if (IsIconic(window))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ShowWindowAsync(window, Restore);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return SetForegroundWindow(window);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static IntPtr FindHiddenWindow(int processId)
    {
        var match = IntPtr.Zero;
        var title = new StringBuilder(32);
        var unique = EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner != (uint)processId || IsWindowVisible(window) || GetWindowTextLength(window) == 0
                || GetClassName(window, title, title.Capacity) == 0 || title.ToString() != "Chrome_WidgetWin_1")
                return true;

            if (match != IntPtr.Zero)
                return false;
            match = window;
            return true;
        }, IntPtr.Zero);
        return unique ? match : IntPtr.Zero;
    }

    private delegate bool EnumWindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
