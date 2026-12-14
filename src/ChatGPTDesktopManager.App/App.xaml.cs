using System.Runtime.InteropServices;
using ChatGPTDesktopManager.App.Services;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace ChatGPTDesktopManager.App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private readonly Microsoft.Windows.AppLifecycle.AppInstance _instance;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly AppActivationQueue _activations;
    private MainWindow? _window;

    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    internal App(Microsoft.Windows.AppLifecycle.AppInstance instance, AppActivationQueue activations)
    {
        InitializeComponent();
        _instance = instance;
        _activations = activations;
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        RegisterForNotifications(_window);
        HandleActivation(_instance.GetActivatedEventArgs());
        _activations.StartDispatching(activation => _dispatcher.TryEnqueue(() => HandleActivation(activation)));

        _dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            await AppActivityLog.RecordAsync("app", "started");
            await AppActivityLog.RecordAsync("app", ManagerDeployment.InstalledExecutable is null ? "launch-portable" : "launch-installed");
            await Task.Run(new Windows.Packages.ManagerInstaller(ManagerDeployment.DataDirectory).CleanupPreviousDownloads);
        });
    }

    private async void HandleActivation(AppActivationArguments? activation)
    {
        if (activation?.Kind == ExtendedActivationKind.AppNotification)
        {
            _window?.OpenUpdates();
            await AppActivityLog.RecordAsync("app", "activation-notification");
            return;
        }

        _window?.ShowWindow();
        if (_window is { } window && activation?.Kind == ExtendedActivationKind.Protocol)
        {
            var versionId = activation.Data is IProtocolActivatedEventArgs protocol
                ? ChatGPTDesktopManager.Windows.Community.CommunityUriActivationHandler.ReadVersionId(protocol.Uri.OriginalString)
                : null;
            await AppActivityLog.RecordAsync("app", versionId is null ? "activation-link-rejected" : "activation-theme-link");
            if (versionId is not null)
                await window.OpenThemeLinkAsync(versionId);
        }
    }

    private void RegisterForNotifications(MainWindow window)
    {
        if (!Services.UpdateSettings.CanSchedule())
            return;

        var notifications = AppNotificationManager.Default;
        notifications.NotificationInvoked += OnNotificationInvoked;
        try
        {
            notifications.Register();
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            notifications.NotificationInvoked -= OnNotificationInvoked;
            _ = Services.AppActivityLog.RecordAsync("updates", "notification-registration-failed");
            return;
        }

        window.Closed += (_, _) =>
        {
            notifications.NotificationInvoked -= OnNotificationInvoked;
            notifications.Unregister();
        };
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) =>
        _dispatcher.TryEnqueue(() => _window?.OpenUpdates());
}
