using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ChatGPTDesktopManager.Core.Packages;
using Microsoft.Win32.SafeHandles;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed record ChatGptProcessState(IReadOnlyList<DateTimeOffset> StartTimes, bool HasUnknownProcess)
{
    public bool AccessDenied { get; init; }
    public bool HasExited => !HasUnknownProcess && !AccessDenied && StartTimes.Count == 0;
}

public static class ChatGptProcesses
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Terminate = 0x0001;
    private const uint Synchronize = 0x00100000;
    private const uint WaitTimeout = 0x00000102;

    public static Task<ChatGptProcessState> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    private static ChatGptProcessState Read(CancellationToken cancellationToken)
    {
        var times = new List<DateTimeOffset>();
        var unknown = false;
        var denied = false;
        var processes = Process.GetProcessesByName("ChatGPT");
        try
        {
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
                    if (handle.IsInvalid)
                    {
                        denied |= Marshal.GetLastWin32Error() == 5;
                        unknown |= !process.HasExited;
                        continue;
                    }

                    var length = 256u;
                    var family = new StringBuilder((int)length);
                    var result = GetPackageFamilyName(handle, ref length, family);
                    if (result == 15700) // APPMODEL_ERROR_NO_PACKAGE
                        continue;
                    if (result != 0)
                    {
                        denied |= result == 5;
                        unknown |= !process.HasExited;
                        continue;
                    }
                    if (family.ToString() == PackageRelease.OfficialFamily)
                        times.Add(process.StartTime);
                }
                catch (Win32Exception error)
                {
                    unknown = true;
                    denied |= error.NativeErrorCode == 5;
                }
                catch (InvalidOperationException)
                {
                    // The process already exited.
                }
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
        return new ChatGptProcessState(times, unknown) { AccessDenied = denied };
    }

    internal static void ForceCloseOfficial(string expectedPath)
    {
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        var denied = false;
        var processes = Process.GetProcessesByName("ChatGPT");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId != session)
                        continue;

                    var started = process.StartTime.ToUniversalTime();
                    using var handle = OpenProcess(QueryLimitedInformation | Synchronize | Terminate, false, process.Id);
                    // Never reopen by PID between verifying identity and terminating the process.
                    if (handle.IsInvalid)
                        denied |= Marshal.GetLastWin32Error() == 5;
                    else if (IsSameOfficialProcess(handle, started, expectedPath) && !TerminateProcess(handle, 1))
                        denied |= Marshal.GetLastWin32Error() == 5;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
                {
                    // A process may have exited. A fresh process inventory decides whether exit is safe.
                    denied |= error is Win32Exception { NativeErrorCode: 5 };
                }
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
        if (denied)
            throw new UnauthorizedAccessException("Windows denied access to a process.");
    }

    internal static bool IsSameOfficialProcess(int processId, DateTime started, string expectedPath)
    {
        using var handle = OpenProcess(QueryLimitedInformation | Synchronize, false, processId);
        return IsSameOfficialProcess(handle, started, expectedPath);
    }

    private static bool IsSameOfficialProcess(SafeProcessHandle handle, DateTime started, string expectedPath)
    {
        try
        {
            // Keep the creation time, package, image path, and liveness checks on the same process handle.
            if (handle.IsInvalid || !GetProcessTimes(handle, out var creationTime, out _, out _, out _)
                || DateTime.FromFileTimeUtc(creationTime) != started)
                return false;
            var capacity = (uint)PackageRelease.OfficialFamily.Length + 1;
            var family = new StringBuilder((int)capacity);
            if (GetPackageFamilyName(handle, ref capacity, family) != 0 || family.ToString() != PackageRelease.OfficialFamily)
                return false;

            // A longer image path cannot match. Leave room for the terminating null.
            capacity = (uint)expectedPath.Length + 1;
            var path = new StringBuilder((int)capacity);
            return QueryFullProcessImageNameW(handle, 0, path, ref capacity)
                && string.Equals(path.ToString(), expectedPath, StringComparison.OrdinalIgnoreCase)
                && WaitForSingleObject(handle, 0) == WaitTimeout;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        StringBuilder executablePath, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creationTime, out long exitTime,
        out long kernelTime, out long userTime);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder family);
}
