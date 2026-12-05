using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.App.Services;

internal static class ElevatedChatGptInstall
{
    public const string Command = "--install-chatgpt";

    public static async Task<PackageOperationStatus> RequestAsync(string path, PackageRelease release,
        CancellationToken cancellationToken)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User?.Value is not { } user || InstalledManagerElevation.CreateRequest() is not { } info)
                return PackageOperationStatus.AccessDenied;

            info.ArgumentList.Add(Command);
            info.ArgumentList.Add(user);
            info.ArgumentList.Add(path);
            info.ArgumentList.Add(release.Version.ToString());
            info.ArgumentList.Add(release.Size.ToString(CultureInfo.InvariantCulture));
            info.ArgumentList.Add(release.Sha256 ?? "");
            cancellationToken.ThrowIfCancellationRequested();

            using var process = Process.Start(info);
            if (process is null)
                return PackageOperationStatus.Failed;

            // Wait for the deployment result once Windows accepts the elevation request.
            await process.WaitForExitAsync().ConfigureAwait(false);
            return Enum.IsDefined(typeof(PackageOperationStatus), process.ExitCode)
                ? (PackageOperationStatus)process.ExitCode : PackageOperationStatus.Failed;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return PackageOperationStatus.Cancelled;
        }
        catch (Exception error) when (error is Win32Exception or COMException or InvalidOperationException or SecurityException)
        {
            return PackageOperationStatus.AccessDenied;
        }
    }

    public static async Task<PackageOperationStatus> ExecuteAsync(string user, string path, string version,
        string size, string digest)
    {
        try
        {
            return InstalledManagerElevation.GetSignedExecutablePath() is not null
                ? await WindowsElevatedChatGptInstall.RunAsync(user, path, version, size, digest).ConfigureAwait(false)
                : PackageOperationStatus.AccessDenied;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            return PackageOperationStatus.AccessDenied;
        }
    }
}
