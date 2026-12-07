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

    internal static ProcessStartInfo CreateWallpaperLaunch(string executable, int port, string profile)
    {
        var launch = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        launch.ArgumentList.Add(LoopbackArgument);
        launch.ArgumentList.Add(DebugPortArgument(port));
        launch.ArgumentList.Add("--user-data-dir=" + profile);
        return launch;
    }

    internal static int Activate(int? port)
    {
        var type = Type.GetTypeFromCLSID(ClassId, throwOnError: true)!;
        var manager = (IApplicationActivationManager)Activator.CreateInstance(type)!;
        try
        {
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(PackageRelease.OfficialFamily + "!App",
                port is { } value ? DebugArguments(value) : null, 0, out var processId));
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
