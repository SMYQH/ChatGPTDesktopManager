using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class ChatGptDebugLauncher
{
    private const string LoopbackArgument = "--remote-debugging-address=127.0.0.1";
    private const string AutomaticPortArgument = "--remote-debugging-port=0";
    private static readonly Guid ClassId = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

    internal static int SelectLoopbackPort()
    {
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        return ((IPEndPoint)reservation.LocalEndpoint).Port;
    }

    internal static string DebugArguments(int port) => LoopbackArgument + " " + DebugPortArgument(port);

    private static string DebugPortArgument(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1024);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        return "--remote-debugging-port=" + port.ToString(CultureInfo.InvariantCulture);
    }

    internal static string WallpaperActivationArguments(string profile) =>
        LoopbackArgument + " " + AutomaticPortArgument + " \"--user-data-dir=" + profile + "\"";

    internal static ProcessStartInfo CreateWallpaperLaunch(string executable, string profile)
    {
        var launch = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        launch.ArgumentList.Add(LoopbackArgument);
        launch.ArgumentList.Add(AutomaticPortArgument);
        launch.ArgumentList.Add("--user-data-dir=" + profile);
        return launch;
    }

    internal static int LaunchWallpaper(string executable, string profile, Action? onFallback = null,
        Func<bool>? canActivate = null) =>
        LaunchWallpaper(executable, profile, StartProcess, ActivateWithArguments, onFallback, canActivate);

    internal static int LaunchWallpaper(string executable, string profile, Func<ProcessStartInfo, int> start,
        Func<string, int> activate, Action? onFallback = null, Func<bool>? canActivate = null)
    {
        try
        {
            return start(CreateWallpaperLaunch(executable, profile));
        }
        catch (Exception error) when (IsAccessDenied(error))
        {
            // Windows can launch the registered package even when its process image cannot be opened directly.
            if (canActivate?.Invoke() == false)
                throw new InvalidOperationException("ChatGPT must be fully closed before package activation.");
            onFallback?.Invoke();
            return activate(WallpaperActivationArguments(profile));
        }
    }

    internal static bool IsAccessDenied(Exception error) => error is Win32Exception { NativeErrorCode: 5 }
        || error.HResult == unchecked((int)0x80070005);

    private static int StartProcess(ProcessStartInfo launch)
    {
        using var process = Process.Start(launch);
        return process?.Id ?? throw new InvalidOperationException("ChatGPT did not return a process ID.");
    }

    internal static int Activate(int? port) =>
        ActivateWithArguments(port is { } value ? DebugArguments(value) : null);

    private static int ActivateWithArguments(string? arguments)
    {
        var type = Type.GetTypeFromCLSID(ClassId, throwOnError: true)!;
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type)!;
        try
        {
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(PackageRelease.OfficialFamily + "!App",
                arguments, 0, out var processId));
            return checked((int)processId);
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }

    [ComImport]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint processId);
    }
}
