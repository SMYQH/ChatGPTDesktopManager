using System.Runtime.InteropServices;
using System.Text;

namespace WindowProbe;

// Only these fixtures may start, on a new non-input desktop chosen before STA/COM initialization.
internal static class VisualRunner
{
    internal static int Run(string fixture, string assembly, string output, int idleSeconds)
    {
        if (Environment.ProcessPath is not { } dotnet ||
            !Path.GetFileName(dotnet).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(assembly) || !File.Exists(assembly) || !Path.IsPathFullyQualified(output)
            || assembly.Contains('"') || output.Contains('"'))
            return 1;

        var folder = Path.GetDirectoryName(assembly)!;
        var name = "ManagerVisual-" + Guid.NewGuid().ToString("N");
        var executable = dotnet;
        var command = new StringBuilder();
        if (fixture is "webview" or "installed-webview" && Path.GetFileName(assembly) == "ChatGPTDesktopManager.Windows.Tests.dll")
        {
            command.Append($"\"{dotnet}\" vstest \"{assembly}\" --Tests:Imported_wallpaper_appears_through_the_page_surface_and_can_be_removed ")
                .Append($"\"--ResultsDirectory:{folder}\" \"--Logger:trx;LogFileName={fixture}.trx\"");
            Environment.SetEnvironmentVariable("DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS", output);
            Environment.SetEnvironmentVariable("DESKTOP_MANAGER_INSTALLED_STYLES", fixture == "installed-webview" ? "1" : null);
        }
        else if (fixture is "en-US" or "zh-Hans" or "installed-en-US" or "installed-zh-Hans"
            && Path.GetFileName(assembly) == "ChatGPTDesktopManager.App.dll"
            && File.Exists(Path.Combine(folder, "private-visual-host.marker")))
        {
            // The WinUI apphost carries the unpackaged runtime activation manifest.
            executable = Path.ChangeExtension(assembly, ".exe");
            command.Append($"\"{executable}\" {fixture} \"{output}\" {idleSeconds}");
        }
        else
            return 1;

        Environment.SetEnvironmentVariable("DESKTOP_MANAGER_PRIVATE_VISUAL", name);
        // READOBJECTS, CREATEWINDOW, CREATEMENU, ENUMERATE and WRITEOBJECTS only.
        var desktop = CreateDesktopW(name, 0, 0, 0, 0xc7, 0);
        if (desktop == 0)
            return 2;
        try
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
            // This unnamed job never accepts supplied PIDs. Closing its handle also covers runner cancellation.
            using var job = CreateJobObjectW(0, null);
            var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 } }; // KILL_ON_JOB_CLOSE
            if (job.IsInvalid || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()))
                return 2;
            const uint createNoWindowSuspended = 0x08000004;
            if (!CreateProcessW(executable, command, 0, 0, false, createNoWindowSuspended, 0, folder, ref startup, out var child))
                return 1;
            try
            {
                if (!AssignProcessToJobObject(job, child.Process))
                {
                    // The only possible target is the still-suspended fixture created above.
                    return TerminateProcess(child.Process, 1) ? 2 : 1;
                }
                if (ResumeThread(child.Thread) == uint.MaxValue)
                    return 1;
                if (WaitForSingleObject(child.Process, 150_000 + idleSeconds * 1000) != 0)
                    return 3;
                if (!GetExitCodeProcess(child.Process, out var code))
                    return 1;
                return ClassifyExit(fixture, code);
            }
            finally
            {
                CloseHandle(child.Thread);
                CloseHandle(child.Process);
            }
        }
        finally { CloseDesktop(desktop); }
    }

    internal static int ClassifyExit(string fixture, int code) =>
        code == 0 ? 0 : code == 2 && fixture is not ("webview" or "installed-webview") ? 2 : 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal int Size;
        internal string? Reserved, Desktop, Title;
        internal int X, Y, Width, Height, CharactersX, CharactersY, Fill, Flags;
        internal short Show, ReservedLength;
        internal nint ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Child { internal nint Process, Thread; internal uint ProcessId, ThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        internal long PerProcess, PerJob;
        internal uint Flags;
        internal nuint MinWorking, MaxWorking;
        internal uint Processes;
        internal nuint Affinity;
        internal uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        internal BasicLimits Basic;
        internal ulong Reads, Writes, Other, BytesRead, BytesWritten, OtherBytes;
        internal nuint ProcessMemory, JobMemory, ProcessPeak, JobPeak;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(
        Microsoft.Win32.SafeHandles.SafeFileHandle job, int kind, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(
        Microsoft.Win32.SafeHandles.SafeFileHandle job, nint process);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(nint process, uint code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint devMode, uint flags, uint access, nint security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string executable, StringBuilder arguments, nint processSecurity,
        nint threadSecurity, bool inheritHandles, uint flags, nint environment, string workingDirectory,
        ref StartupInfo startup, out Child process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, int timeout);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint process, out int code);
}
