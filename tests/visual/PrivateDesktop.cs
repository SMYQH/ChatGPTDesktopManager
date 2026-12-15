using System.Runtime.InteropServices;
using System.Text;

namespace ManagerVisualTests;

// Verify isolation before creating any controls, then verify the HWND before showing it.
internal sealed class PrivateDesktop
{
    private readonly string _name = Environment.GetEnvironmentVariable("DESKTOP_MANAGER_PRIVATE_VISUAL") ?? "";

    internal void Enter() => VerifyThread(GetCurrentThreadId());

    internal void VerifyWindow(nint window)
    {
        var thread = GetWindowThreadProcessId(window, out var owner);
        if (thread == 0 || owner != Environment.ProcessId)
            throw new InvalidOperationException("The fixture does not own this window.");
        VerifyThread(thread);
    }

    private void VerifyThread(uint thread)
    {
        var name = new StringBuilder(256);
        if (!_name.StartsWith("ManagerVisual-", StringComparison.Ordinal)
            || !Guid.TryParseExact(_name[14..], "N", out _)
            || !GetUserObjectInformationW(GetThreadDesktop(thread), 2, name, name.Capacity * 2, out _)
            || name.ToString() != _name)
            throw new InvalidOperationException("Private test desktop was not verified.");
    }

    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int owner);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder value, int length, out int needed);
}
