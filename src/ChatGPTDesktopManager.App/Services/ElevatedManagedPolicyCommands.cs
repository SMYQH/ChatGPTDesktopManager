using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Windows.Policy;

namespace ChatGPTDesktopManager.App.Services;

internal sealed class ElevatedManagedPolicyCommands : IManagedPolicyCommands
{
    public Task<ManagedPolicyRevision?> GetLocalDisableRevisionAsync(CancellationToken cancellationToken) =>
        WindowsManagedPolicyCommand.GetLocalDisableRevisionAsync(cancellationToken);

    public Task<ManagedPolicyOutcome> RunAsync(ManagedPolicyOperation operation, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (InstalledManagerElevation.CreateRequest() is not { } info)
                    return ManagedPolicyOutcome.AccessDenied;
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
