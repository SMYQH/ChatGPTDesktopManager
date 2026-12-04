using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Windows.Policy;
using Windows.ApplicationModel;

namespace ChatGPTDesktopManager.App.Services;

internal sealed class ElevatedManagedPolicyCommands : IManagedPolicyCommands
{
    public Task<bool?> GetLocalSettingAsync(CancellationToken cancellationToken) =>
        WindowsManagedPolicyCommand.ReadAsync(cancellationToken);

    public Task<DateTimeOffset?> GetLastWriteAsync(CancellationToken cancellationToken) =>
        WindowsManagedPolicyCommand.GetLastWriteAsync(cancellationToken);

    public Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var package = Package.Current;
                if (package.IsDevelopmentMode || package.SignatureKind == PackageSignatureKind.None
                    || package.Id.Name != "ChatGPTDesktopManager")
                    return ManagedPolicyOutcome.AccessDenied;

                var folder = package.InstalledLocation.Path;
                var executable = Path.Combine(folder, "ChatGPTDesktopManager.App.exe");
                if (!string.Equals(Environment.ProcessPath, executable, StringComparison.OrdinalIgnoreCase))
                    return ManagedPolicyOutcome.AccessDenied;

                var info = new ProcessStartInfo(executable)
                {
                    UseShellExecute = true,
                    WorkingDirectory = folder,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                info.ArgumentList.Add("--manage-update-policy");
                info.ArgumentList.Add(operation == ManagedPolicyOperation.Disable ? "disable" : "restore");

                using var process = Process.Start(info);
                if (process is null)
                    return ManagedPolicyOutcome.Failed;
                await process.WaitForExitAsync().ConfigureAwait(false);
                return Enum.IsDefined(typeof(ManagedPolicyOutcome), process.ExitCode)
                    ? (ManagedPolicyOutcome)process.ExitCode : ManagedPolicyOutcome.Failed;
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 1223)
            {
                return ManagedPolicyOutcome.Cancelled;
            }
            catch (Exception error) when (error is Win32Exception or COMException or InvalidOperationException)
            {
                return ManagedPolicyOutcome.AccessDenied;
            }
        }, cancellationToken);
}
