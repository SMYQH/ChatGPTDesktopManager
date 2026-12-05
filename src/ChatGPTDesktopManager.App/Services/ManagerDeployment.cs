using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace ChatGPTDesktopManager.App.Services;

internal static class ManagerDeployment
{
    public static string? InstalledExecutable { get; } = ReadInstalledExecutable();

    public static Version Version => typeof(ManagerDeployment).Assembly.GetName().Version!;

    public static string DataDirectory => InstalledExecutable is null
        ? Path.Combine(AppContext.BaseDirectory, "test-data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatGPTDesktopManager");

    public static string InstanceKey => InstalledExecutable is null
        ? "DesktopManager.Test." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).ToUpperInvariant())))
        : "DesktopManager";

    private static string? ReadInstalledExecutable()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "ChatGPT Desktop Manager");
        var executable = Path.Combine(directory, "ChatGPTDesktopManager.App.exe");
        if (!string.Equals(Environment.ProcessPath, executable, StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var installation = machine.OpenSubKey(@"Software\ChatGPTDesktopManager");
            return installation?.GetValue("InstallPath") is string registeredDirectory
                && string.Equals(registeredDirectory, directory, StringComparison.OrdinalIgnoreCase)
                && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0
                && (File.GetAttributes(executable) & FileAttributes.ReparsePoint) == 0
                ? executable : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }
}
