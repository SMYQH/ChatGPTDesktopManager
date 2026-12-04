using Microsoft.Windows.AppLifecycle;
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
    private readonly AppActivationArguments? _startupActivation;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly Queue<AppActivationArguments> _pending = new();
    private MainWindow? _window;

    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App(Microsoft.Windows.AppLifecycle.AppInstance instance, AppActivationArguments? startupActivation)
    {
        InitializeComponent();
        _instance = instance;
        _startupActivation = startupActivation;
        _instance.Activated += OnActivated;
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        HandleActivation(_startupActivation);
        while (_pending.TryDequeue(out var activation))
            HandleActivation(activation);

        _dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            async () => await Services.AppActivityLog.RecordAsync("app", "started"));
    }

    private void OnActivated(object? sender, AppActivationArguments activation)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_window is null)
                _pending.Enqueue(activation);
            else
                HandleActivation(activation);
        });
    }

    private void HandleActivation(AppActivationArguments? activation)
    {
        if (activation?.Kind == ExtendedActivationKind.Protocol
            && activation.Data is IProtocolActivatedEventArgs protocol
            && ChatGPTDesktopManager.Windows.Community.CommunityUriActivationHandler.ReadVersionId(protocol.Uri.OriginalString) is not null)
        {
            _window?.OpenThemeLink();
        }

        _window?.Activate();
    }
}
