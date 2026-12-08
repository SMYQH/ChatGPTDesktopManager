using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Diagnostics;
using ChatGPTDesktopManager.Application.Diagnostics;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class ResumablePackageDownloadService : IPackageDownloadService
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);
    private readonly string _root;
    private readonly IPackageVerifier _verifier;
    private readonly HttpClient _http;
    private readonly bool _resumeAfterRestart;
    private readonly WindowsPackageDiskSpace _diskSpace;
    private readonly TimeProvider _timeProvider;
    private readonly IDiagnosticLog? _diagnostics;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);

    public ResumablePackageDownloadService(string cacheDirectory, IPackageVerifier verifier, bool resumeAfterRestart = true,
        IDiagnosticLog? diagnostics = null)
        : this(cacheDirectory, verifier, OfficialPackageHttpClient.Shared, resumeAfterRestart, diagnostics: diagnostics) { }

    internal ResumablePackageDownloadService(string cacheDirectory, IPackageVerifier verifier, HttpClient http,
        bool resumeAfterRestart = true, WindowsPackageDiskSpace? diskSpace = null, TimeProvider? timeProvider = null,
        IDiagnosticLog? diagnostics = null)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheDirectory));
        _verifier = verifier;
        _http = http;
        _resumeAfterRestart = resumeAfterRestart;
        _diskSpace = diskSpace ?? WindowsPackageDiskSpace.Current;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnostics = diagnostics;
    }

    public Task DownloadAsync(PackageRelease release, string destinationPath, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await _downloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DownloadCoreAsync(release, destinationPath, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException error) when (WindowsPackageDiskSpace.IsDiskFull(error.HResult))
        {
            throw new InsufficientPackageSpaceException(error);
        }
        finally
        {
            _downloadGate.Release();
        }
    }, cancellationToken);

    private async Task DownloadCoreAsync(PackageRelease release, string destinationPath, IProgress<DownloadProgress> progress,
        CancellationToken cancellationToken)
    {
        var target = Path.GetFullPath(destinationPath, _root);
        if (!string.Equals(Path.GetDirectoryName(target), _root, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetExtension(target), ".msix", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileNameWithoutExtension(target).EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected an MSIX file directly inside the cache directory.", nameof(destinationPath));

        for (var dir = new DirectoryInfo(_root); dir is not null; dir = dir.Parent)
            RejectReparsePoint(dir.FullName);
        Directory.CreateDirectory(_root);
        RejectReparsePoint(target);
        var partial = target + ".partial.msix";
        var metadata = partial + ".etag";
        RejectReparsePoint(partial);
        RejectReparsePoint(metadata);
        var prefix = $"ChatGPT-{PackageRelease.GetArchitectureLabel(release.Architecture)}-";
        var packageName = $"{prefix}{release.Version}.msix";
        var isManagedName = Path.GetFileName(target).Equals(packageName, StringComparison.Ordinal);
        var elapsed = Stopwatch.StartNew();
        await _diagnostics.RecordAsync("install", "download-size", new(DiagnosticUnit.Bytes, release.Size))
            .ConfigureAwait(false);

        if (File.Exists(target))
        {
            progress.Report(new DownloadProgress(release.Size, release.Size, false, PackageDownloadPhase.Verifying));
            var cached = await _verifier.VerifyAsync(target, release, cancellationToken).ConfigureAwait(false);
            if (!cached.IsValid)
                throw new PackageVerificationException(cached.Failure);

            if (isManagedName)
                PackageCacheRetention.ReuseVerifiedPackage(_root, target, prefix, release.Version);
            progress.Report(new DownloadProgress(release.Size, release.Size, false, PackageDownloadPhase.Verified));
            await _diagnostics.RecordElapsedAsync("install", "download-cache-hit", elapsed).ConfigureAwait(false);
            return;
        }

        var etag = EntityTagHeaderValue.TryParse(release.EntityTag, out var tag)
            && !tag.IsWeak && tag.Tag != "*" ? tag : null;
        var revision = etag is null ? null : FormattableString.Invariant($"{release.Architecture}|{release.Version}|{release.Size}|{etag.Tag}");
        cancellationToken.ThrowIfCancellationRequested();
        var (offset, ownsCheckpoint) = PackageResumeRecord.FindCheckpoint(partial, metadata, revision, release.Size,
            _resumeAfterRestart);
        if (revision is null || (!ownsCheckpoint
            && (File.Exists(partial) || Directory.Exists(partial) || File.Exists(metadata) || Directory.Exists(metadata))))
        {
            // Leave unrecognized checkpoint files in place and use a fresh staging file.
            partial = Path.Combine(_root, $".{Guid.NewGuid():N}.partial.msix");
            revision = null;
        }

        var ownsPartial = ownsCheckpoint;
        var ownsMetadata = ownsCheckpoint;
        var resumable = revision is not null;

        cancellationToken.ThrowIfCancellationRequested();
        if (isManagedName)
            PackageCacheRetention.TrimSupersededPartials(_root, prefix, release.Version);

        if (!_diskSpace.CanPrepare(_root, release.Size, release.Size - offset))
            throw new InsufficientPackageSpaceException();
        if (offset > 0)
            await _diagnostics.RecordAsync("install", "download-resume", new(DiagnosticUnit.Bytes, offset)).ConfigureAwait(false);

        try
        {
            if (offset < release.Size)
            {
                using var request = CreateRequest(release, etag, offset);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                var append = ValidateResponse(response, release, etag, offset);
                offset = append ? offset : 0;

                await using var file = new FileStream(partial, ownsPartial ? FileMode.Open : FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1, useAsync: true);
                ownsPartial = true;
                if (append && file.Length != offset)
                    throw new InvalidDataException("The partial file changed.");
                if (!append)
                    file.SetLength(0);
                file.Position = offset;
                if (revision is not null)
                {
                    await PackageResumeRecord.SaveAsync(metadata, revision, ownsMetadata, cancellationToken).ConfigureAwait(false);
                    ownsMetadata = true;
                }

                progress.Report(new DownloadProgress(offset, release.Size, resumable));
                try
                {
                    await CopyBodyAsync(response.Content, file, offset, release.Size, resumable, progress, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (error is (EndOfStreamException or OperationCanceledException
                    or HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded })
                    && resumable && !cancellationToken.IsCancellationRequested
                    && file.Position > offset && file.Position < release.Size)
                {
                    var resumeOffset = file.Position;
                    await _diagnostics.RecordAsync("install", "download-retry", new(DiagnosticUnit.Bytes, resumeOffset))
                        .ConfigureAwait(false);
                    using var retry = CreateRequest(release, etag, resumeOffset);
                    using var continuation = await _http.SendAsync(retry, HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken).ConfigureAwait(false);
                    // Preserve the checkpoint when the server offers a complete response to the range request.
                    if (!ValidateResponse(continuation, release, etag, resumeOffset))
                        throw;

                    progress.Report(new DownloadProgress(resumeOffset, release.Size, true));
                    await CopyBodyAsync(continuation.Content, file, resumeOffset, release.Size, true, progress, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            progress.Report(new DownloadProgress(release.Size, release.Size, resumable, PackageDownloadPhase.Verifying));
            var result = await _verifier.VerifyAsync(partial, release, cancellationToken).ConfigureAwait(false);
            if (!result.IsValid)
                throw new PackageVerificationException(result.Failure);

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(partial, target);
        }
        catch (Exception error) when (!ownsMetadata
            || error is InvalidDataException or PackageVerificationException or PackageRevisionChangedException)
        {
            if (ownsMetadata)
                TryDeleteCheckpointFile(metadata);
            if (ownsPartial)
                TryDeleteCheckpointFile(partial);
            throw;
        }

        if (ownsMetadata)
            TryDeleteCheckpointFile(metadata);
        if (isManagedName)
            PackageCacheRetention.RememberVerifiedPackage(_root, target, prefix, release.Version);
        progress.Report(new DownloadProgress(release.Size, release.Size, false, PackageDownloadPhase.Verified));
        await _diagnostics.RecordElapsedAsync("install", "download-verified", elapsed).ConfigureAwait(false);
    }

    private static void TryDeleteCheckpointFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A locked checkpoint cannot change the verification outcome.
        }
    }

    private static HttpRequestMessage CreateRequest(PackageRelease release, EntityTagHeaderValue? etag, long offset)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, release.DownloadUri);
        if (etag is not null)
            request.Headers.IfMatch.Add(etag);
        if (offset > 0)
            request.Headers.Range = new RangeHeaderValue(offset, null);
        return request;
    }

    private static bool ValidateResponse(HttpResponseMessage response, PackageRelease release,
        EntityTagHeaderValue? etag, long offset)
    {
        if (response.RequestMessage?.RequestUri != release.DownloadUri
            || response.Content.Headers.ContentEncoding.Count > 0)
            throw new InvalidDataException("Unexpected package response.");
        if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.RequestedRangeNotSatisfiable)
            throw new PackageRevisionChangedException();
        response.EnsureSuccessStatusCode();

        if (etag is not null && !etag.Equals(response.Headers.ETag))
            throw new PackageRevisionChangedException();
        if (response.StatusCode == HttpStatusCode.OK
            && response.Content.Headers.ContentLength == release.Size
            && response.Content.Headers.ContentRange is null)
            return false;
        if (response.StatusCode == HttpStatusCode.PartialContent && offset > 0
            && response.Content.Headers.ContentLength == release.Size - offset
            && response.Content.Headers.ContentRange is { Unit: "bytes" } range
            && range.From == offset && range.To == release.Size - 1 && range.Length == release.Size)
            return true;

        throw new InvalidDataException("Unexpected package length or range.");
    }

    private async Task CopyBodyAsync(HttpContent content, Stream file, long offset, long size,
        bool resumable, IProgress<DownloadProgress> progress, CancellationToken cancellationToken)
    {
        await using var body = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        var lastReport = offset;
        long? lastReportTime = null;
        try
        {
            while (true)
            {
                idle.CancelAfter(ReadTimeout);
                var count = await body.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0)
                    break;
                if (count > size - offset)
                    throw new InvalidDataException("The package response exceeded its declared length.");

                await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                offset += count;
                if (offset - lastReport < 1024 * 1024)
                    continue;

                var reportTime = _timeProvider.GetTimestamp();
                if (lastReportTime is { } previous && _timeProvider.GetElapsedTime(previous, reportTime) < ProgressInterval)
                    continue;

                progress.Report(new DownloadProgress(offset, size, resumable));
                lastReport = offset;
                lastReportTime = reportTime;
            }

            if (offset != size)
                throw new EndOfStreamException("The package download ended early.");
            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void RejectReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The cache path contains a reparse point.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // A new file or directory is allowed.
        }
    }
}
