using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Policy;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class ManagedUpdatePolicyViewModel : ObservableObject
{
    private readonly ManagedUpdatePolicyService _service;
    private readonly IDiagnosticLog? _diagnostics;
    private bool _busy;
    private bool? _isLocallyDisabled;
    private string _statusKey = "PolicyUnknown";

    public ManagedUpdatePolicyViewModel(ManagedUpdatePolicyService service, IDiagnosticLog? diagnostics = null)
    {
        _service = service;
        _diagnostics = diagnostics;
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(() => service.ReadAsync(CancellationToken.None)));
        DisableCommand = new AsyncRelayCommand(() => RunAsync(() => service.DisableAsync(CancellationToken.None), "disable"),
            () => !IsBusy && IsLocallyDisabled is false);
        RestoreCommand = new AsyncRelayCommand(() => RunAsync(() => service.RestoreAsync(CancellationToken.None), "restore"),
            () => !IsBusy && IsLocallyDisabled is true);
        ConfirmManagedCommand = new AsyncRelayCommand<bool?>(managed =>
            RunAsync(() => service.ConfirmAsync(managed is true, CancellationToken.None)),
            _ => service.Status is UpdatePolicyStatus.PendingRestart or UpdatePolicyStatus.Overridden);
    }

    private async Task RunAsync(Func<Task<UpdatePolicyStatus>> operation, string? action = null)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        string outcome = "failed";
        try
        {
            var status = await operation();
            IsLocallyDisabled = _service.IsLocallyDisabled;
            var result = action is null ? null : _service.LastOutcome;
            StatusKey = result is { } detail && detail is not (ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged)
                ? "PolicyOutcome" + detail : "Policy" + status;
            outcome = result switch
            {
                ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged => "completed",
                ManagedPolicyOutcome.Cancelled => "cancelled",
                _ => "failed"
            };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            IsLocallyDisabled = null;
            StatusKey = "PolicyFailed";
        }
        finally
        {
            IsBusy = false;
            DisableCommand.NotifyCanExecuteChanged();
            RestoreCommand.NotifyCanExecuteChanged();
            ConfirmManagedCommand.NotifyCanExecuteChanged();
        }
        if (action is not null)
            await AppActivityLog.RecordAsync(_diagnostics, "policy", action + "-" + outcome);
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand DisableCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }
    public IAsyncRelayCommand<bool?> ConfirmManagedCommand { get; }

    public bool? IsLocallyDisabled
    {
        get => _isLocallyDisabled;
        private set => SetProperty(ref _isLocallyDisabled, value);
    }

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
