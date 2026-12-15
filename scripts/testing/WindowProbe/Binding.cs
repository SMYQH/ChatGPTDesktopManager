using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ChatGPTDesktopManager.Core.Packages;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace WindowProbe;

// Only a private local binding contains paths or process identifiers. Reports use the redacted observations.
internal sealed record Target(int Pid, long Hwnd, string? Path = null, DateTimeOffset? Started = null,
    string? ImageHash = null, string? Version = null);
internal sealed record Binding(Target Manager, Target ChatGpt, string DataDirectory, Guid Desktop = default,
    string? Source = null, bool Dedicated = false);
internal sealed record Request(Binding Windows, bool Reuse, string Source, string Commit, string Version, string Platform,
    bool Modified, string[] ControlIds, bool ManagerScroll, bool SyntheticChatScroll, int SampleSeconds);

internal sealed class Unavailable(string reason) : Exception(reason);

internal static class Guard
{
    internal static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new Unavailable(reason);
    }

    internal static void Validate(Request request)
    {
        var pair = request.Windows;
        if (pair is not { Dedicated: true, Manager: not null, ChatGpt: not null } ||
            string.IsNullOrWhiteSpace(pair.DataDirectory) || !Path.IsPathFullyQualified(pair.DataDirectory))
            throw new Unavailable("Designate dedicated test windows and their data directory.");
        Require(pair.Manager.Pid > 0 && pair.Manager.Hwnd > 0 && pair.ChatGpt.Pid > 0 && pair.ChatGpt.Hwnd > 0
            && pair.Manager.Pid != pair.ChatGpt.Pid && pair.Manager.Hwnd != pair.ChatGpt.Hwnd,
            "Provide two distinct positive PID and HWND pairs.");
        Require(request.SampleSeconds is >= 1 and <= 30, "Invalid observation interval.");
        if (!request.Reuse)
            return;
        Require(pair.Desktop != Guid.Empty && new[] { pair.Manager, pair.ChatGpt }.All(t =>
            t.Started.HasValue && !string.IsNullOrEmpty(t.Path) && Path.IsPathFullyQualified(t.Path) &&
            t.ImageHash is { Length: 64 } && t.ImageHash.All(char.IsAsciiHexDigit) && !string.IsNullOrWhiteSpace(t.Version)),
            "Incomplete saved binding. Rebind the dedicated windows.");
        Require(pair.Source == request.Source, "Source changed. Rebuild and restart only the dedicated manager, then rebind.");
    }

    internal static void VerifyIdentity(Target expected, Target actual)
    {
        Require(expected.Pid == actual.Pid && expected.Hwnd == actual.Hwnd
            && (string.IsNullOrEmpty(expected.Path) || string.Equals(expected.Path, actual.Path, StringComparison.OrdinalIgnoreCase))
            && (expected.Started is null || expected.Started == actual.Started)
            && (expected.ImageHash is null || expected.ImageHash == actual.ImageHash)
            && (expected.Version is null || expected.Version == actual.Version),
            "Window identity changed. Check the PID, HWND, path, creation time and binary, then rebind.");
    }

    internal static void CheckVersion(Request request, string product)
    {
        var testStamp = $"{request.Version}+test.{request.Source}.{request.Commit}";
        var clean = $"{request.Version}+{request.Commit}";
        Require(product == testStamp || (!request.Modified && request.Commit.Length is 40 or 64 && product == clean),
            "Manager build does not match this checkout. Prepare the current test build, restart the dedicated manager and rebind.");
    }

    internal static void CheckPlatform(Request request, Machine machine)
    {
        Require(machine == Machine.Amd64 && string.Equals(request.Platform, "x64", StringComparison.OrdinalIgnoreCase) ||
            machine == Machine.Arm64 && string.Equals(request.Platform, "ARM64", StringComparison.OrdinalIgnoreCase),
            "Manager architecture does not match the requested platform. Check -Platform and the dedicated build.");
    }

    internal static void CheckDesktop(Guid observed, bool current, Guid expected)
    {
        Require(!current && observed != Guid.Empty && (expected == Guid.Empty || observed == expected),
            "Both designated windows must remain on the same verified background virtual desktop.");
    }

    internal static string DataDirectory(string directory, string installed, Func<string?> readRegistration)
    {
        if (!directory.Equals(installed, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(directory, "test-data");
        Require(string.Equals(readRegistration(), installed, StringComparison.OrdinalIgnoreCase),
            "Manager registration does not match the installed executable. Use a verified dedicated build.");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatGPTDesktopManager");
    }
}

internal sealed class BoundWindow : IDisposable
{
    private readonly Process _process;
    private readonly IVirtualDesktopManager _desktops;
    internal Target Identity { get; }
    internal Guid Desktop { get; }
    internal nint Hwnd => (nint)Identity.Hwnd;

    internal BoundWindow(Target target, Request request, bool manager, IVirtualDesktopManager desktops)
    {
        Identity = target;
        _desktops = desktops;
        _process = Process.GetProcessById(target.Pid);
        try
        {
            using var self = Process.GetCurrentProcess();
            Guard.Require(_process.SessionId == self.SessionId, "Test windows must belong to this Windows session.");
            Desktop = Check(request.Windows.Desktop);

            var path = _process.MainModule?.FileName ?? throw new Unavailable("Cannot verify the test executable.");
            var start = _process.StartTime.ToUniversalTime();
            var version = manager ? CheckManager(path, start, request) : CheckChatGpt(path, _process.SafeHandle);
            using var stream = File.OpenRead(path);
            if (manager)
            {
                Guard.CheckPlatform(request, new PEHeaders(stream).CoffHeader.Machine);
                stream.Position = 0;
            }
            Identity = new(target.Pid, target.Hwnd, path, start, Convert.ToHexString(SHA256.HashData(stream)), version);
            Guard.VerifyIdentity(target, Identity);
            Revalidate();
        }
        catch
        {
            _process.Dispose();
            throw;
        }
    }

    private static string CheckManager(string path, DateTime start, Request request)
    {
        const string name = "ChatGPTDesktopManager.App";
        Guard.Require(Path.GetFileName(path).Equals(name + ".exe", StringComparison.OrdinalIgnoreCase),
            "The manager executable is not the expected desktop application.");
        var dir = Path.GetDirectoryName(path)!;
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "ChatGPT Desktop Manager");
        Guard.Require(!File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint),
            "Cannot bind a redirected manager directory.");
        var data = Guard.DataDirectory(dir, installed, () =>
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var registration = machine.OpenSubKey(@"Software\ChatGPTDesktopManager");
            return registration?.GetValue("InstallPath") as string;
        });
        Guard.Require(Directory.Exists(data) && Path.TrimEndingDirectorySeparator(request.Windows.DataDirectory)
            .Equals(data, StringComparison.OrdinalIgnoreCase) && !File.GetAttributes(data).HasFlag(FileAttributes.ReparsePoint),
            "The designated data directory does not match this manager instance.");
        var version = FileVersionInfo.GetVersionInfo(path).ProductVersion ?? "";
        Guard.CheckVersion(request, version);
        foreach (var part in new[] { "App.exe", "App.dll", "App.pri", "Application.dll", "Core.dll", "Windows.dll" })
        {
            var file = Path.Combine(dir, "ChatGPTDesktopManager." + part);
            Guard.Require(File.Exists(file) && File.GetLastWriteTimeUtc(file) <= start &&
                !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint),
                "Manager files changed after launch or are incomplete. Restart the dedicated test build and rebind.");
            if (part.EndsWith(".pri", StringComparison.Ordinal))
                continue;
            var info = FileVersionInfo.GetVersionInfo(file).ProductVersion ?? "";
            Guard.Require(info.Contains('+') && info[(info.IndexOf('+') + 1)..] == version[(version.IndexOf('+') + 1)..],
                "Manager assemblies have different revisions. Prepare a consistent build and rebind.");
        }
        return version;
    }

    private static string CheckChatGpt(string path, SafeProcessHandle process)
    {
        var fullName = new StringBuilder(256);
        uint size = (uint)fullName.Capacity;
        Guard.Require(Native.GetPackageFullName(process, ref size, fullName) == 0,
            "ChatGPT has no verifiable package identity.");
        var package = new PackageManager().FindPackageForUser(string.Empty, fullName.ToString());
        Guard.Require(package is { SignatureKind: PackageSignatureKind.Store, IsDevelopmentMode: false,
                IsResourcePackage: false, IsFramework: false }
            && package.Id.FamilyName == PackageRelease.OfficialFamily
            && package.Id.Name == PackageRelease.OfficialIdentity
            && string.Equals(package.Id.Publisher, PackageRelease.OfficialPublisher, StringComparison.OrdinalIgnoreCase)
            && path.Equals(Path.Combine(package.InstalledLocation.Path, "app", "ChatGPT.exe"), StringComparison.OrdinalIgnoreCase),
            "The designated process is not the verified Store ChatGPT app.");
        var version = package!.Id.Version;
        return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
    }

    private Guid Check(Guid expected)
    {
        Guard.Require(!_process.HasExited && Native.IsWindow(Hwnd) && Native.GetAncestor(Hwnd, 2) == Hwnd
            && Native.GetWindowThreadProcessId(Hwnd, out var owner) != 0 && owner == _process.Id,
            "The supplied top-level HWND is gone or has a different process owner.");
        Guard.Require(_desktops.GetWindowDesktopId(Hwnd, out var id) == 0, "Virtual desktop ID unavailable.");
        Guard.Require(_desktops.IsWindowOnCurrentVirtualDesktop(Hwnd, out var current) == 0,
            "Cannot verify the current desktop.");
        Guard.CheckDesktop(id, current, expected);
        return id;
    }

    internal void Revalidate() => Check(Desktop);

    internal void EnsureRenderable()
    {
        Revalidate();
        Guard.Require(Native.IsWindowVisible(Hwnd) && !Native.IsIconic(Hwnd),
            "Window is hidden or minimized. No restore was attempted.");
    }

    internal (TimeSpan Cpu, long Working, long Private, int Handles) Sample()
    {
        Revalidate();
        _process.Refresh();
        return (_process.TotalProcessorTime, _process.WorkingSet64, _process.PrivateMemorySize64, _process.HandleCount);
    }

    public void Dispose() => _process.Dispose();
}

[ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
internal class VirtualDesktopManager;

[ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopManager
{
    [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint window, [MarshalAs(UnmanagedType.Bool)] out bool current);
    [PreserveSig] int GetWindowDesktopId(nint window, out Guid desktop);
}

internal static class Native
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int GetPackageFullName(SafeProcessHandle process, ref uint length, StringBuilder fullName);
    [DllImport("user32.dll")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out int process);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool PrintWindow(nint hwnd, nint hdc, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint hwnd, out Bounds rect);
}
