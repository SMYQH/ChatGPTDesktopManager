using System.Runtime.InteropServices;
using System.Security.Principal;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Windows.Packages;
using ChatGPTDesktopManager.Windows.Policy;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace ChatGPTDesktopManager.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--remove-manager-schedules"])
            return RemoveInstalledSchedules();

        using var installedLifetime = ManagerDeployment.InstalledExecutable is null
            ? null : new Mutex(false, "ChatGPTDesktopManager.IsRunning");

        if (args is ["--manage-update-policy", "disable" or "restore"])
        {
            if (ManagerDeployment.InstalledExecutable is null)
                return (int)ManagedPolicyOutcome.AccessDenied;

            var operation = args[1] == "disable" ? ManagedPolicyOperation.Disable : ManagedPolicyOperation.Restore;
            return (int)WindowsManagedPolicyCommand.ExecuteElevatedAsync(operation).GetAwaiter().GetResult();
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (args is ["--check" or "--version" or "--help" or "--install" or "--silent" or "--force-close", ..])
        {
            if (PackageCommand.Parse(args) is not { } command)
                return 1;
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(40));
            return Task.Run(() => command.RunAsync(deadline.Token)).GetAwaiter().GetResult();
        }

        if (args is [ElevatedChatGptInstall.Command, ..])
            return args is [_, var user, var path, var version, var size, var digest]
                ? (int)ElevatedChatGptInstall.ExecuteAsync(user, path, version, size, digest).GetAwaiter().GetResult()
                : (int)PackageOperationStatus.InvalidPackage;

        var language = new LanguageSettings(ManagerDeployment.DataDirectory).Read();
        if (language.Length > 0)
        {
            try
            {
                Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = language;
            }
            catch (Exception error) when (error is ArgumentException or COMException or InvalidOperationException)
            {
                // Keep the system language if this Windows runtime rejects the override.
            }
        }

        if (args is ["--scheduled-chatgpt-update"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(40));
            return Task.Run(() => Services.ScheduledChatGptUpdate.RunAsync(timeout.Token)).GetAwaiter().GetResult();
        }

        var current = AppInstance.GetCurrent();
        var activations = new AppActivationQueue();
        current.Activated += (_, activation) => activations.Enqueue(activation);
        var instance = AppInstance.FindOrRegisterForKey(ManagerDeployment.InstanceKey);
        if (!instance.IsCurrent)
        {
            var activation = current.GetActivatedEventArgs();
            if (activation is not null)
                Task.Run(async () => await instance.RedirectActivationToAsync(activation)).GetAwaiter().GetResult();
            return 0;
        }

        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            new App(current, activations);
        });
        return 0;
    }

    private static int RemoveInstalledSchedules()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (ManagerDeployment.InstalledExecutable is not { } executable
            || !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return 1;

        try
        {
            DailyChatGptSchedule.RemoveForInstallation(executable);
            return 0;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            return 1;
        }
    }
}
