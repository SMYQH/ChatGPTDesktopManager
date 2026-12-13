using System.Net;
using ChatGPTDesktopManager.App.ViewModels;
using ChatGPTDesktopManager.Application.Updates;
using ChatGPTDesktopManager.Windows.Diagnostics;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.App.Tests;

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    private SettingsViewModel Create(Func<CancellationToken, Task<ManagerRelease?>>? check = null) => new(
        new ManagerUpdateCoordinator(new Catalog(check ?? (_ => throw new InvalidOperationException())), new Version(1, 0, 0, 0)),
        new ManagerInstaller(_root.FullName), new LocalDiagnosticLog(_root.FullName), new LocalDownloadSettings(_root.FullName));

    [Fact]
    public async Task Revert_restores_only_saved_download_settings_and_never_writes_a_draft()
    {
        var model = Create();
        await model.LoadAsync();
        var original = model.CacheDirectory;
        Assert.False(model.HasChanges);
        model.Resume = false;
        model.KeepPackage = false;
        model.CacheDirectory = "relative";
        Assert.True(model.HasChanges);
        await model.SaveAsync();
        Assert.Equal("SettingsCacheInvalid", model.CacheStatusKey);
        Assert.Contains("cache-save-invalid", await ReadLogAsync());
        Assert.True(model.HasChanges);
        model.Revert();
        Assert.True(model.Resume);
        Assert.True(model.KeepPackage);
        Assert.Equal(original, model.CacheDirectory);
        Assert.False(model.HasChanges);
        Assert.Null(model.CacheStatusKey);
        Assert.False(File.Exists(Path.Combine(_root.FullName, "updates.json")));

        model.KeepPackage = false;
        await model.SaveAsync();
        Assert.False(model.HasChanges);
        Assert.Equal("SettingsSaved", model.CacheStatusKey);
        model.KeepPackage = true;
        Assert.Null(model.CacheStatusKey);
        model.Revert();
        Assert.False(model.KeepPackage);
        Assert.False(model.HasChanges);
        var restored = Create();
        await restored.LoadAsync();
        Assert.False(restored.KeepPackage);
    }

    [Fact]
    public async Task Failed_save_keeps_the_draft_and_reports_an_active_download()
    {
        var model = Create();
        await model.LoadAsync();
        model.Resume = false;
        using (new LocalDownloadSettings(_root.FullName).AcquirePackageOperation())
            await model.SaveAsync();
        Assert.Equal("SettingsCacheBusy", model.CacheStatusKey);
        Assert.Contains("cache-save-busy", await ReadLogAsync());
        Assert.True(model.HasChanges);
        Assert.False(model.Resume);
        await model.SaveAsync();
        Assert.False(model.HasChanges);
        Assert.Equal("SettingsSaved", model.CacheStatusKey);
    }

    [Fact]
    public async Task Retry_reads_saved_preferences_after_a_locked_file_is_released()
    {
        var model = Create();
        await model.LoadAsync();
        model.Resume = false;
        await model.SaveAsync();
        var reopened = Create();
        using (File.Open(Path.Combine(_root.FullName, "updates.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            await reopened.LoadAsync();
        Assert.Equal("SettingsCacheLoadFailed", reopened.CacheStatusKey);
        Assert.False(reopened.HasLoadedDownloads);
        Assert.False(reopened.HasChanges);
        await reopened.LoadAsync();
        Assert.True(reopened.HasLoadedDownloads);
        Assert.False(reopened.Resume);
        Assert.False(reopened.HasChanges);
        Assert.Null(reopened.CacheStatusKey);
        Assert.Contains("cache-load-failed", await ReadLogAsync());
    }

    [Fact]
    public async Task Saving_and_reverting_use_the_normalized_cache_path_written_to_disk()
    {
        var model = Create();
        await model.LoadAsync();
        var normalized = Path.Combine(_root.FullName, "packages");
        model.CacheDirectory = normalized + Path.DirectorySeparatorChar;
        await model.SaveAsync();
        Assert.Equal(normalized, model.CacheDirectory);
        Assert.False(model.HasChanges);
        model.CacheDirectory = "different";
        model.Revert();
        var restored = Create();
        await restored.LoadAsync();
        Assert.Equal(restored.CacheDirectory, model.CacheDirectory);
    }

    [Theory]
    [InlineData(true, "SettingsManagerTimeout", "manager-check-timeout")]
    [InlineData(false, "SettingsManagerInvalidResponse", "manager-check-invalid-metadata")]
    public async Task Manager_catalog_errors_distinguish_timeouts_from_unreadable_releases(bool timeout,
        string expectedKey, string expectedEvent)
    {
        var model = Create(_ => timeout ? throw new OperationCanceledException("private")
            : throw new System.Text.Json.JsonException("private"));
        await model.CheckManagerAsync();
        Assert.Equal(expectedKey, model.ManagerStatusKey);
        Assert.False(model.IsChecking);
        var export = await ReadLogAsync();
        Assert.Contains(expectedEvent, export);
        Assert.DoesNotContain("private", export);
    }

    private Task<string> ReadLogAsync() =>
        new LocalDiagnosticLog(_root.FullName).ExportSanitizedAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Failed_manager_check_reports_only_the_safe_cause_and_clears_it_on_retry()
    {
        var fail = true;
        var model = Create(_ => fail
            ? throw new HttpRequestException("https://test.invalid/private", null, HttpStatusCode.Forbidden)
            : Task.FromResult<ManagerRelease?>(null));
        await model.CheckManagerAsync();
        Assert.Equal(403, model.NetworkError?.HttpStatus);
        Assert.Equal("SettingsManagerFailed", model.ManagerStatusKey);
        var export = await new LocalDiagnosticLog(_root.FullName).ExportSanitizedAsync(TestContext.Current.CancellationToken);
        Assert.Contains("manager-check-failed", export);
        Assert.Contains("http-status=403", export);
        Assert.DoesNotContain("private", export);
        fail = false;
        await model.CheckManagerAsync();
        Assert.Null(model.NetworkError);
        Assert.Equal("SettingsManagerUnavailable", model.ManagerStatusKey);
    }

    [Fact]
    public async Task Manager_check_can_be_cancelled_even_if_the_catalog_returns_a_late_result()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = Create(async token =>
        {
            started.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return null;
        });
        var checking = model.CheckManagerAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(model.IsChecking);
        model.CancelCheck();
        await checking;
        Assert.Equal("SettingsManagerCheckCancelled", model.ManagerStatusKey);
        Assert.False(model.IsChecking);
        Assert.False(model.IsBusy);
        Assert.Null(model.Release);
        var export = await new LocalDiagnosticLog(_root.FullName).ExportSanitizedAsync(TestContext.Current.CancellationToken);
        Assert.Contains("manager-check-cancelled", export);
        Assert.DoesNotContain("manager-check-failed", export);
    }

    private sealed class Catalog(Func<CancellationToken, Task<ManagerRelease?>> check) : IManagerReleaseCatalog
    {
        public Task<ManagerRelease?> CheckAsync(CancellationToken cancellationToken) => check(cancellationToken);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
