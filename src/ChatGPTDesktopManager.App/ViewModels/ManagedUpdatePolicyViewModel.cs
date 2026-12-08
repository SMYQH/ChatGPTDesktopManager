using System.Diagnostics;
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
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(() => service.ReadAsync(CancellationToken.None), "read"));
        DisableCommand = new AsyncRelayCommand(() => RunAsync(() => service.DisableAsync(CancellationToken.None), "disable"),
            () => !IsBusy && IsLocallyDisabled is false);
        RestoreCommand = new AsyncRelayCommand(() => RunAsync(() => service.RestoreAsync(CancellationToken.None), "restore"),
            () => !IsBusy && IsLocallyDisabled is true);
    }

    private async Task RunAsync(Func<Task<UpdatePolicyStatus>> operation, string action)
    {
        if (IsBusy)
            return;
        IsBusy = true;
        var elapsed = Stopwatch.StartNew();
        string outcome = "failed";
        try
        {
            await _diagnostics.RecordAsync("policy", action + "-started");
            var status = await operation();
            IsLocallyDisabled = _service.IsLocallyDisabled;
            var result = action == "read" ? null : _service.LastOutcome;
            StatusKey = result is { } detail && detail is not (ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged)
                ? "PolicyOutcome" + detail : "Policy" + status;
            outcome = result switch
            {
                ManagedPolicyOutcome.Changed or ManagedPolicyOutcome.Unchanged => "completed",
                ManagedPolicyOutcome.Cancelled => "cancelled",
                ManagedPolicyOutcome.AccessDenied => "access-denied",
                ManagedPolicyOutcome.Conflict => "conflict",
                ManagedPolicyOutcome.NoBackup => "no-backup",
                ManagedPolicyOutcome.InvalidBackup => "invalid-backup",
                ManagedPolicyOutcome.InvalidDocument => "invalid-document",
                null when action == "read" => IsLocallyDisabled is true ? "local-disabled" : "no-local-block",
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
        }
        await _diagnostics.RecordElapsedAsync("policy", action + "-" + outcome, elapsed);
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand DisableCommand { get; }
    public IAsyncRelayCommand RestoreCommand { get; }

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
