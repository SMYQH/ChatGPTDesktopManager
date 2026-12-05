using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Windows.Policy;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace ChatGPTDesktopManager.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--manage-update-policy", "disable" or "restore"])
        {
            var operation = args[1] == "disable" ? ManagedPolicyOperation.Disable : ManagedPolicyOperation.Restore;
            return (int)WindowsManagedPolicyCommand.ExecuteElevatedAsync(operation).GetAwaiter().GetResult();
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (args is [ElevatedChatGptInstall.Command, ..])
            return args is [_, var user, var path, var version, var size, var digest]
                ? (int)ElevatedChatGptInstall.ExecuteAsync(user, path, version, size, digest).GetAwaiter().GetResult()
                : (int)PackageOperationStatus.InvalidPackage;

        if (args is ["--scheduled-chatgpt-update"])
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(40));
            return Task.Run(() => Services.ScheduledChatGptUpdate.RunAsync(timeout.Token)).GetAwaiter().GetResult();
        }

        var current = AppInstance.GetCurrent();
        var activations = new AppActivationQueue();
        current.Activated += (_, activation) => activations.Enqueue(activation);
        var instance = AppInstance.FindOrRegisterForKey("DesktopManager");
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
}
