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
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(25);
    private const int RangeSize = 4 * 1024 * 1024;
    private const int Parallelism = 4;
    private const int MaxRetries = 3;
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
                var (initial, end) = await OpenTransferAsync(release, etag, offset, cancellationToken).ConfigureAwait(false);
                using var response = initial;
                var append = ValidateResponse(response, release, etag, offset, end);
                if (!append)
                    end = null;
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
                    await CopyBodyAsync(response.Content, file, offset, end + 1 ?? release.Size, resumable,
                        end.HasValue ? null : progress, cancellationToken)
                        .ConfigureAwait(false);
                    if (end.HasValue)
                    {
                        progress.Report(new DownloadProgress(file.Position, release.Size, true));
                        await CopyRangesAsync(release, etag!, file, progress, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception error) when ((IsInterrupted(error) || error is RangeUnavailableException)
                    && resumable && !cancellationToken.IsCancellationRequested
                    && file.Position < release.Size)
                {
                    response.Dispose();
                    if (error is RangeUnavailableException)
                        await _diagnostics.RecordAsync("install", "download-fallback").ConfigureAwait(false);
                    for (var retry = 0; ; retry++)
                    {
                        var resumeOffset = file.Position;
                        await BackoffAsync(retry, resumeOffset, cancellationToken).ConfigureAwait(false);
                        using var continuation = await SendAsync(release, etag, resumeOffset, null, cancellationToken)
                            .ConfigureAwait(false);
                        // Preserve the checkpoint when the server offers a complete response to the range request.
                        if (!ValidateResponse(continuation, release, etag, resumeOffset) && resumeOffset > 0)
                        {
                            if (error is not RangeUnavailableException)
                                throw;
                            // A validated full response can replace the prefix when a proxy stops honoring ranges.
                            file.SetLength(0);
                            file.Position = resumeOffset = 0;
                        }
                        progress.Report(new DownloadProgress(resumeOffset, release.Size, true));
                        try
                        {
                            await CopyBodyAsync(continuation.Content, file, resumeOffset, release.Size, true, progress, cancellationToken)
                                .ConfigureAwait(false);
                            break;
                        }
                        catch (Exception next) when (IsInterrupted(next) && retry + 1 < MaxRetries
                            && file.Position < release.Size && !cancellationToken.IsCancellationRequested)
                        {
                            // Retry only the unwritten suffix of this revision.
                        }
                    }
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

    private sealed class RangeUnavailableException : IOException;

    private static bool RejectsRange(HttpResponseMessage response, PackageRelease release) =>
        response.RequestMessage?.RequestUri == release.DownloadUri
        && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.MethodNotAllowed
            or HttpStatusCode.NotImplemented or HttpStatusCode.RequestedRangeNotSatisfiable;

    private async Task<(HttpResponseMessage Response, long? End)> OpenTransferAsync(
        PackageRelease release, EntityTagHeaderValue? etag, long offset, CancellationToken token)
    {
        long? end = etag is not null && release.Size - offset >= Parallelism * RangeSize ? offset + 1024 * 1024 - 1 : null;
        var response = await SendAsync(release, etag, offset, end, token).ConfigureAwait(false);
        if (end is null || !RejectsRange(response, release))
            return (response, end);

        response.Dispose();
        await _diagnostics.RecordAsync("install", "download-fallback").ConfigureAwait(false);
        return (await SendAsync(release, etag, offset, null, token).ConfigureAwait(false), null);
    }

    private static bool IsInterrupted(Exception error) => error is EndOfStreamException or OperationCanceledException
        or HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded or HttpRequestError.ConnectionError };

    private async Task BackoffAsync(int attempt, long offset, CancellationToken token)
    {
        await _diagnostics.RecordAsync("install", "download-retry", new(DiagnosticUnit.Bytes, offset)).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(500 << attempt), token).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(PackageRelease release, EntityTagHeaderValue? etag,
        long offset, long? end, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = CreateRequest(release, etag, offset, end);
            try
            {
                var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                if (attempt >= MaxRetries || response.RequestMessage?.RequestUri != release.DownloadUri
                    || (int)response.StatusCode is not (408 or 429 or 500 or 502 or 503 or 504))
                    return response;
                response.Dispose();
            }
            catch (Exception error) when (attempt < MaxRetries && !token.IsCancellationRequested
                && error is OperationCanceledException or HttpRequestException
                    { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                        or HttpRequestError.ResponseEnded })
            {
                // A transient connection failure can happen before the first response byte.
            }
            await BackoffAsync(attempt, offset, token).ConfigureAwait(false);
        }
    }

    private async Task CopyRangesAsync(PackageRelease release, EntityTagHeaderValue etag, FileStream file,
        IProgress<DownloadProgress> progress, CancellationToken token)
    {
        await _diagnostics.RecordAsync("install", "download-parallel", new(DiagnosticUnit.Count, Parallelism))
            .ConfigureAwait(false);
        // Commit only contiguous bytes. The normal checkpoint survives cancellation, crashes and cache moves.
        var buffers = new byte[Parallelism][];
        var pending = new Queue<(byte[] Buffer, Task<int> Read)>(Parallelism);
        using var requests = CancellationTokenSource.CreateLinkedTokenSource(token);
        var next = file.Position;
        try
        {
            for (var i = 0; i < buffers.Length && next < release.Size; i++)
            {
                token.ThrowIfCancellationRequested();
                buffers[i] = ArrayPool<byte>.Shared.Rent(RangeSize);
                Enqueue(buffers[i]);
            }
            while (pending.TryDequeue(out var range))
            {
                var length = await range.Read.ConfigureAwait(false);
                await file.WriteAsync(range.Buffer.AsMemory(0, length), token).ConfigureAwait(false);
                progress.Report(new DownloadProgress(file.Position, release.Size, true));
                token.ThrowIfCancellationRequested();
                if (next < release.Size)
                    Enqueue(range.Buffer);
            }
            await file.FlushAsync(token).ConfigureAwait(false);
        }
        catch (Exception error) when (pending.Count > 0)
        {
            // Stop outstanding reads before returning their buffers. Preserve the original failure.
            requests.Cancel();
            Task remaining = Task.WhenAll(pending.Select(range => range.Read));
            await remaining.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (error is not (InvalidDataException or PackageRevisionChangedException))
            {
                // Never retry a prefix after another response invalidated the package or its revision.
                // A pause can race with a validation failure that already invalidated the checkpoint.
                foreach (var range in pending)
                    if (range.Read.Exception?.InnerException is InvalidDataException or PackageRevisionChangedException)
                        await range.Read.ConfigureAwait(false);
            }
            throw;
        }
        finally
        {
            foreach (var buffer in buffers)
                if (buffer is not null)
                    ArrayPool<byte>.Shared.Return(buffer);
        }

        void Enqueue(byte[] buffer)
        {
            pending.Enqueue((buffer, FetchAsync(next, buffer)));
            next += RangeSize;
        }

        async Task<int> FetchAsync(long start, byte[] buffer)
        {
            var length = (int)Math.Min(RangeSize, release.Size - start);
            var end = start + length - 1;
            using var response = await SendAsync(release, etag, start, end, requests.Token).ConfigureAwait(false);
            if (RejectsRange(response, release) || !ValidateResponse(response, release, etag, start, end))
                throw new RangeUnavailableException();
            await using var body = await response.Content.ReadAsStreamAsync(requests.Token).ConfigureAwait(false);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(requests.Token);
            var received = 0;
            while (received < length)
            {
                idle.CancelAfter(ReadTimeout);
                var count = await body.ReadAsync(buffer.AsMemory(received, length - received), idle.Token)
                    .ConfigureAwait(false);
                if (count == 0)
                    throw new EndOfStreamException("The package download ended early.");
                received += count;
            }
            // Check EOF even when a stream supplies more data than its declared length.
            idle.CancelAfter(ReadTimeout);
            if (await body.ReadAsync(buffer.AsMemory(0, 1), idle.Token).ConfigureAwait(false) != 0)
                throw new InvalidDataException("The package response exceeded its declared length.");
            return length;
        }
    }

    private static HttpRequestMessage CreateRequest(PackageRelease release, EntityTagHeaderValue? etag, long offset, long? end)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, release.DownloadUri);
        if (etag is not null)
            request.Headers.IfMatch.Add(etag);
        if (offset > 0 || end.HasValue)
            request.Headers.Range = new RangeHeaderValue(offset, end);
        return request;
    }

    private static bool ValidateResponse(HttpResponseMessage response, PackageRelease release,
        EntityTagHeaderValue? etag, long offset, long? end = null)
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
        var last = end ?? release.Size - 1;
        if (response.StatusCode == HttpStatusCode.PartialContent && (offset > 0 || end.HasValue)
            && response.Content.Headers.ContentLength == last - offset + 1
            && response.Content.Headers.ContentRange is { Unit: "bytes" } range
            && range.From == offset && range.To == last && range.Length == release.Size)
            return true;

        throw new InvalidDataException("Unexpected package length or range.");
    }

    private async Task CopyBodyAsync(HttpContent content, Stream file, long offset, long size,
        bool resumable, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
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
                if (progress is null || offset - lastReport < 1024 * 1024)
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
