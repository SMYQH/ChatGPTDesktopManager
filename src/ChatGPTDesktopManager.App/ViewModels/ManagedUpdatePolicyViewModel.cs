using ChatGPTDesktopManager.Application.Policy;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class ManagedUpdatePolicyViewModel : ObservableObject
{
    private bool _busy;
    private string _statusKey = "PolicyUnknown";

    public ManagedUpdatePolicyViewModel(ManagedUpdatePolicyService service)
    {
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(() => service.ReadAsync(CancellationToken.None)));
        DisableCommand = new AsyncRelayCommand(() => RunAsync(() => service.DisableAsync(CancellationToken.None), true));
        RestoreCommand = new AsyncRelayCommand(() => RunAsync(() => service.RestoreAsync(CancellationToken.None), true));
        ConfirmManagedCommand = new AsyncRelayCommand<bool?>(managed =>
            RunAsync(() => service.ConfirmAsync(managed is true, CancellationToken.None)),
            _ => service.Status is UpdatePolicyStatus.PendingRestart or UpdatePolicyStatus.Overridden);

        async Task RunAsync(Func<Task<UpdatePolicyStatus>> operation, bool includeOutcome = false)
        {
            if (IsBusy)
                return;
            IsBusy = true;
            try
            {
                var status = await operation();
                StatusKey = includeOutcome && service.LastOutcome is { } outcome
                    && outcome is not (ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged)
                    ? "PolicyOutcome" + outcome : "Policy" + status;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                StatusKey = "PolicyFailed";
            }
            finally
            {
                IsBusy = false;
                ConfirmManagedCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand DisableCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IAsyncRelayCommand<bool?> ConfirmManagedCommand { get; }

    public bool IsBusy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }
}
