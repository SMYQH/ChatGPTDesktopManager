using Microsoft.Windows.AppLifecycle;

namespace ChatGPTDesktopManager.App.Services;

// The WinUI dispatcher is not available when the primary instance registers its key.
internal sealed class AppActivationQueue
{
    private readonly Queue<AppActivationArguments> _pending = new();
    private Action<AppActivationArguments>? _dispatch;

    public void Enqueue(AppActivationArguments activation)
    {
        lock (_pending)
        {
            if (_dispatch is null)
                _pending.Enqueue(activation);
            else
                _dispatch(activation);
        }
    }

    public void StartDispatching(Action<AppActivationArguments> dispatch)
    {
        lock (_pending)
        {
            while (_pending.TryDequeue(out var activation))
                dispatch(activation);
            _dispatch = dispatch;
        }
    }
}
