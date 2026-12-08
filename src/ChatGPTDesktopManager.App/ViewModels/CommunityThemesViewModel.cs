using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using ChatGPTDesktopManager.Application.Community;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Core.Community;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ChatGPTDesktopManager.App.ViewModels;

public sealed class CommunityThemesViewModel(CommunityThemeDownloadService source, AppearanceViewModel appearance,
    IDiagnosticLog? diagnostics = null)
    : ObservableObject
{
    private IReadOnlyList<CommunityThemeEntry> _entries = [];
    private CommunityThemeEntry? _selected;
    private CancellationTokenSource? _operation;
    private string? _linkedVersion;
    private string _statusKey = "CommunityLoadPrompt";

    public IReadOnlyList<CommunityThemeEntry> Entries
    {
        get => _entries;
        private set => SetProperty(ref _entries, value);
    }

    public CommunityThemeEntry? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    public bool IsBusy => _operation is not null;

    public async Task LoadAsync(string? versionId = null)
    {
        if (versionId is not null)
            _linkedVersion = versionId;
        if (IsBusy)
            return;

        using var request = Begin("CommunityLoading");
        var elapsed = Stopwatch.StartNew();
        var outcome = "failed";
        Selected = null;
        Entries = [];
        try
        {
            await diagnostics.RecordAsync("community", "catalog-started");
            var entries = await source.ListAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            var linkedVersion = _linkedVersion;
            _linkedVersion = null;
            Entries = entries;
            Selected = entries.FirstOrDefault(entry => entry.VersionId == linkedVersion);
            StatusKey = linkedVersion is not null && Selected is null ? "CommunityVersionMissing"
                : Entries.Count == 0 ? "CommunityEmpty" : "CommunityChoose";
            outcome = "completed";
            await diagnostics.RecordAsync("community", "catalog-entry-count", new(DiagnosticUnit.Count, Entries.Count));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            outcome = "cancelled";
            Entries = [];
            StatusKey = "CommunityCanceled";
        }
        catch (Exception error) when (IsSourceError(error))
        {
            StatusKey = "CommunityCatalogUnavailable";
        }
        finally
        {
            End();
            await diagnostics.RecordElapsedAsync("community", "catalog-" + outcome, elapsed);
        }
    }

    internal async Task ImportAsync(CommunityThemeEntry confirmed)
    {
        if (IsBusy || appearance.IsBusy)
            return;

        using var request = Begin("CommunityDownloading");
        var elapsed = Stopwatch.StartNew();
        var outcome = "failed";
        try
        {
            await diagnostics.RecordAsync("community", "import-started");
            await appearance.ImportCommunityThemeAsync(token => source.DownloadAndValidateAsync(confirmed, true, token),
                request.Token);
            StatusKey = "CommunityImported";
            outcome = "completed";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            outcome = "cancelled";
            StatusKey = "CommunityCanceled";
        }
        catch (Exception error) when (IsSourceError(error))
        {
            StatusKey = "CommunityImportFailed";
        }
        finally
        {
            End();
            await diagnostics.RecordElapsedAsync("community", "import-" + outcome, elapsed);
        }

        if (_linkedVersion is not null)
            await LoadAsync();
    }

    public void Cancel() => _operation?.Cancel();

    private CancellationTokenSource Begin(string status)
    {
        var request = new CancellationTokenSource();
        _operation = request;
        OnPropertyChanged(nameof(IsBusy));
        StatusKey = status;
        return request;
    }

    private void End()
    {
        _operation = null;
        OnPropertyChanged(nameof(IsBusy));
    }

    private static bool IsSourceError(Exception error) => error is HttpRequestException or IOException
        or InvalidDataException or JsonException or UnauthorizedAccessException or OperationCanceledException;
}
