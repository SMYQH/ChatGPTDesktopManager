using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ChatGPTDesktopManager.Application.Packages;
using ChatGPTDesktopManager.Core.Packages;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class ResumablePackageDownloadServiceTests
{
    [Fact]
    public async Task Next_range_starts_as_soon_as_the_prefix_is_written_without_waiting_for_slower_ranges()
    {
        const int mib = 1024 * 1024;
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var payload = new byte[21 * mib + 73];
            new Random(42).NextBytes(payload);
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            var fifth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var progress = new RecordedProgress();
            using var http = new HttpClient(new AsyncResponseHandler(async (request, cancellation) =>
            {
                var range = Assert.Single(request.Headers.Range!.Ranges);
                var start = (int)range.From!.Value;
                var end = (int)range.To!.Value;
                if (start == 5 * mib)
                    await fifth.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
                if (start == 17 * mib)
                {
                    Assert.Equal(5 * mib, progress.Values.Last());
                    fifth.SetResult();
                }
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request, Content = new ByteArrayContent(payload, start, end - start + 1)
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, payload.Length);
                return response;
            }));
            var target = Path.Combine(directory.FullName, "ordered.msix");
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            await service.DownloadAsync(release, target, progress, token);

            Assert.True(fifth.Task.IsCompletedSuccessfully);
            Assert.Equal(progress.Values.Order(), progress.Values);
            Assert.True(payload.AsSpan().SequenceEqual(File.ReadAllBytes(target)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Pausing_after_a_later_range_rejected_the_revision_discards_the_checkpoint()
    {
        const int mib = 1024 * 1024;
        const int size = 17 * mib;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), size, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            using var pause = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                var range = Assert.Single(request.Headers.Range!.Ranges);
                var start = (int)range.From!.Value;
                if (start == 5 * mib)
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed) { RequestMessage = request };

                var end = (int)range.To!.Value;
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request, Content = new ByteArrayContent(new byte[end - start + 1])
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, size);
                return response;
            }));
            var target = Path.Combine(directory.FullName, "paused.msix");
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            await Assert.ThrowsAsync<PackageRevisionChangedException>(() => service.DownloadAsync(release, target,
                new PauseAfterCheckpoint(pause, 5 * mib), pause.Token));
            Assert.True(pause.IsCancellationRequested);
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(target + ".partial.msix"));
            Assert.False(File.Exists(target + ".partial.msix.etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Invalid_range_cancels_and_drains_pending_reads_before_discarding_the_checkpoint()
    {
        const int mib = 1024 * 1024;
        const int size = 18 * mib;
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), size, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            var cancelled = 0;
            using var http = new HttpClient(new AsyncResponseHandler(async (request, cancellation) =>
            {
                var range = Assert.Single(request.Headers.Range!.Ranges);
                var start = (int)range.From!.Value;
                if (start > mib)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), cancellation);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Increment(ref cancelled);
                        throw;
                    }
                }
                var end = (int)range.To!.Value;
                var length = end - start + 1;
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request, Content = new ByteArrayContent(new byte[start == mib ? length + 1 : length])
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, size);
                response.Content.Headers.ContentLength = length;
                return response;
            }));
            var target = Path.Combine(directory.FullName, "invalid.msix");
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAsync(release, target,
                new RecordedProgress(), token));

            Assert.Equal(3, cancelled);
            Assert.False(File.Exists(target));
            Assert.False(File.Exists(target + ".partial.msix"));
            Assert.False(File.Exists(target + ".partial.msix.etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rejected_range_resumes_from_the_committed_prefix_only_if_the_revision_still_matches(bool changed)
    {
        const int mib = 1024 * 1024;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var payload = new byte[17 * mib + 19];
            new Random(71).NextBytes(payload);
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            long? resumed = null;
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                var range = Assert.Single(request.Headers.Range!.Ranges);
                Assert.Equal("\"revision\"", Assert.Single(request.Headers.IfMatch).Tag);
                var start = (int)range.From!.Value;
                if (range.To is null)
                    resumed = start;
                else if (start == 5 * mib)
                    return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed) { RequestMessage = request };

                var end = (int)(range.To ?? payload.Length - 1);
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request, Content = new ByteArrayContent(payload, start, end - start + 1)
                };
                response.Headers.ETag = new EntityTagHeaderValue(changed && start == 9 * mib ? "\"new\"" : "\"revision\"");
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, payload.Length);
                return response;
            }));
            var target = Path.Combine(directory.FullName, "fallback.msix");
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            var download = service.DownloadAsync(release, target, new RecordedProgress(), token);
            if (changed)
            {
                await Assert.ThrowsAsync<PackageRevisionChangedException>(() => download);
                Assert.Null(resumed);
                Assert.False(File.Exists(target));
            }
            else
            {
                await download;
                Assert.Equal(5 * mib, resumed);
                Assert.True(payload.AsSpan().SequenceEqual(File.ReadAllBytes(target)));
            }
            Assert.False(File.Exists(target + ".partial.msix"));
            Assert.False(File.Exists(target + ".partial.msix.etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Four_overlapping_ranges_resume_only_after_the_last_committed_byte()
    {
        const int mib = 1024 * 1024;
        const int checkpoint = 5 * mib;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var target = Path.Combine(directory.FullName, "parallel.msix");
            var payload = new byte[18 * mib];
            new Random(19).NextBytes(payload);
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            var batch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var count = 0;
            using var http = new HttpClient(new AsyncResponseHandler(async (request, cancellation) =>
            {
                var range = Assert.Single(request.Headers.Range!.Ranges);
                var start = (int)range.From!.Value;
                if (range.To is null)
                    Assert.Equal(checkpoint, start);
                else if (start > 0)
                {
                    if (Interlocked.Increment(ref count) == 4)
                        batch.SetResult();
                    await batch.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
                }
                var end = (int)(range.To ?? payload.Length - 1);
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request, Content = new ByteArrayContent(payload, start, end - start + 1)
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, payload.Length);
                return response;
            }));
            using var pause = CancellationTokenSource.CreateLinkedTokenSource(token);
            var first = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.DownloadAsync(release, target,
                new PauseAfterCheckpoint(pause, checkpoint), pause.Token));
            Assert.Equal(4, count);
            Assert.Equal(checkpoint, new FileInfo(target + ".partial.msix").Length);
            var next = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            await next.DownloadAsync(release, target, new RecordedProgress(), token);
            Assert.True(payload.AsSpan().SequenceEqual(File.ReadAllBytes(target)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Proxy_rejecting_bounded_ranges_can_still_supply_the_full_package(bool rejectFirst)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var target = Path.Combine(directory.FullName, "proxy.msix");
            var payload = new byte[16 * 1024 * 1024];
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            var requests = 0;
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                Interlocked.Increment(ref requests);
                var range = request.Headers.Range?.Ranges.Single();
                if (range?.To is not null && (rejectFirst || range.From > 0))
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { RequestMessage = request };
                var probe = range?.To is not null;
                var response = new HttpResponseMessage(probe ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(payload, 0, probe ? (int)range!.To!.Value + 1 : payload.Length)
                };
                if (probe)
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, range!.To!.Value, payload.Length);
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                return response;
            }));
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            await service.DownloadAsync(release, target, new RecordedProgress(), token);
            Assert.InRange(requests, 2, 6);
            Assert.Equal(payload.Length, new FileInfo(target).Length);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Large_download_checks_every_range_and_falls_back_when_ignored(bool ignored, bool changed)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var token = TestContext.Current.CancellationToken;
            var target = Path.Combine(directory.FullName, "test.msix");
            var payload = new byte[16 * 1024 * 1024 + 71];
            new Random(49).NextBytes(payload);
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            var requests = 0;
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                Interlocked.Increment(ref requests);
                Assert.Equal("\"revision\"", request.Headers.IfMatch.Single().Tag);
                var range = Assert.Single(request.Headers.Range!.Ranges);
                var from = ignored ? 0 : (int)range.From!.Value;
                var to = ignored ? payload.Length - 1 : (int)range.To!.Value;
                var response = new HttpResponseMessage(ignored ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                {
                    RequestMessage = request, Content = new ByteArrayContent(payload, from, to - from + 1)
                };
                response.Headers.ETag = new EntityTagHeaderValue(changed && from > 0 ? "\"new\"" : "\"revision\"");
                if (!ignored)
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, payload.Length);
                return response;
            }));
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            var task = service.DownloadAsync(release, target, new RecordedProgress(), token);
            if (changed)
            {
                await Assert.ThrowsAsync<PackageRevisionChangedException>(() => task);
                Assert.False(File.Exists(target));
                Assert.False(File.Exists(target + ".partial.msix"));
                return;
            }
            await task;
            Assert.True(ignored ? requests == 1 : requests >= 4);
            Assert.True(payload.AsSpan().SequenceEqual(File.ReadAllBytes(target)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Transient_http_failure_before_first_byte_is_retried()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), 3, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity);
            var requests = 0;
            using var http = new HttpClient(new ResponseHandler(request =>
                new HttpResponseMessage(++requests < 3 ? HttpStatusCode.BadGateway : HttpStatusCode.OK)
                {
                    RequestMessage = request, Content = new StringContent("abc")
                }));
            var service = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            var target = Path.Combine(directory.FullName, "test.msix");
            await service.DownloadAsync(release, target, new RecordedProgress(), TestContext.Current.CancellationToken);
            Assert.Equal(3, requests);
            Assert.Equal("abc", File.ReadAllText(target));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task Download_preserves_unrecognized_checkpoint_files(bool hasPartial, bool hasMetadata, bool validResponse)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
        var target = Path.Combine(directory.FullName, $"ChatGPT-x64-{release.Version}.msix");
        var partial = target + ".partial.msix";
        var metadata = partial + ".etag";

        try
        {
            if (hasPartial)
                await File.WriteAllTextAsync(partial, "Unrelated file", token);
            if (hasMetadata)
                await File.WriteAllTextAsync(metadata, "Unrelated metadata", token);

            using var http = new HttpClient(new ResponseHandler(request =>
            {
                Assert.Null(request.Headers.Range);
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent("12345678")
                };
                response.Headers.ETag = new EntityTagHeaderValue(validResponse ? "\"revision\"" : "\"changed\"");
                return response;
            }));
            var downloader = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);

            if (validResponse)
            {
                await downloader.DownloadAsync(release, target, new RecordedProgress(), token);
                Assert.Equal("12345678", await File.ReadAllTextAsync(target, token));
            }
            else
            {
                await Assert.ThrowsAsync<PackageRevisionChangedException>(() =>
                    downloader.DownloadAsync(release, target, new RecordedProgress(), token));
                Assert.False(File.Exists(target));
            }

            Assert.Equal(hasPartial, File.Exists(partial));
            Assert.Equal(hasMetadata, File.Exists(metadata));
            if (hasPartial)
                Assert.Equal("Unrelated file", await File.ReadAllTextAsync(partial, token));
            if (hasMetadata)
                Assert.Equal("Unrelated metadata", await File.ReadAllTextAsync(metadata, token));
            Assert.Empty(Directory.EnumerateFiles(directory.FullName, ".*.partial.msix"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Checkpoint_path_claimed_during_request_is_preserved_on_retry(bool metadataPath)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
        var target = Path.Combine(directory.FullName, $"ChatGPT-x64-{release.Version}.msix");
        var partial = target + ".partial.msix";
        var conflict = metadataPath ? partial + ".etag" : partial;
        var requested = false;

        try
        {
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                if (!requested)
                {
                    requested = true;
                    File.WriteAllText(conflict, "Unrelated file");
                }
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent("12345678")
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                return response;
            }));
            var downloader = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);

            await Assert.ThrowsAsync<IOException>(() => downloader.DownloadAsync(release, target, new RecordedProgress(), token));
            Assert.False(File.Exists(target));
            if (metadataPath)
                Assert.False(File.Exists(partial));
            Assert.Equal("Unrelated file", await File.ReadAllTextAsync(conflict, token));

            await downloader.DownloadAsync(release, target, new RecordedProgress(), token);
            Assert.Equal("12345678", await File.ReadAllTextAsync(target, token));
            Assert.Equal("Unrelated file", await File.ReadAllTextAsync(conflict, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("replaced")]
    [InlineData("locked")]
    [InlineData("newer")]
    public async Task Successful_refresh_evicts_only_older_manager_cache_entries(string priorState)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var cachedVersion = new Version(26, 12, priorState == "newer" ? 3 : 1, 0);
        var nextVersion = new Version(26, 12, 2, 0);
        var cachedPackage = Path.Combine(directory.FullName, $"ChatGPT-x64-{cachedVersion}.msix");
        var newPackage = Path.Combine(directory.FullName, $"ChatGPT-x64-{nextVersion}.msix");
        var unowned = Path.Combine(directory.FullName, "ChatGPT-x64-26.11.30.0.msix");
        var savedPartial = Path.Combine(directory.FullName, "ChatGPT-x64-26.11.29.0.msix.partial.msix");
        var newerPartial = Path.Combine(directory.FullName, "ChatGPT-x64-26.12.4.0.msix.partial.msix");

        try
        {
            await File.WriteAllTextAsync(unowned, "User copy", token);
            await File.WriteAllTextAsync(savedPartial, "1234", token);
            await File.WriteAllTextAsync(savedPartial + ".etag", "X64|26.11.29.0|8|\"prior|revision\"", Encoding.Unicode, token);
            await File.WriteAllTextAsync(newerPartial, "1234", token);
            await File.WriteAllTextAsync(newerPartial + ".etag", "X64|26.12.4.0|8|\"revision\"", token);
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent("12345678")
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentLength = 8;
                return response;
            }));
            var verifier = new PassingVerifier();
            var downloader = new ResumablePackageDownloadService(directory.FullName, verifier, http);
            var cached = new PackageRelease(cachedVersion, PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");

            await downloader.DownloadAsync(cached, cachedPackage, new RecordedProgress(), token);
            Assert.True(File.Exists(cachedPackage));
            Assert.False(File.Exists(savedPartial));
            Assert.False(File.Exists(savedPartial + ".etag"));

            var next = new PackageRelease(nextVersion, cached.Architecture, cached.DownloadUri, cached.Size, cached.Publisher,
                cached.Identity, entityTag: cached.EntityTag);
            verifier.Failure = PackageVerificationFailure.Signature;
            var failure = await Assert.ThrowsAsync<PackageVerificationException>(() =>
                downloader.DownloadAsync(next, newPackage, new RecordedProgress(), token));
            Assert.Equal(PackageVerificationFailure.Signature, failure.Failure);
            Assert.False(File.Exists(newPackage));
            Assert.False(File.Exists(newPackage + ".partial.msix"));
            Assert.False(File.Exists(newPackage + ".partial.msix.etag"));
            Assert.True(File.Exists(cachedPackage));

            if (priorState == "replaced")
            {
                await File.WriteAllTextAsync(cachedPackage, "87654321", token);
                File.SetLastWriteTimeUtc(cachedPackage, DateTime.UtcNow.AddDays(-1));
            }

            verifier.Failure = PackageVerificationFailure.None;
            using (var held = priorState == "locked" ? File.OpenRead(cachedPackage) : null)
            {
                await downloader.DownloadAsync(next, newPackage, new RecordedProgress(), token);
                if (held is not null)
                    Assert.True(File.Exists(cachedPackage));
            }
            if (priorState is "locked" or "newer")
                await downloader.DownloadAsync(next, newPackage, new RecordedProgress(), token);

            if (priorState == "replaced")
                Assert.Equal("87654321", await File.ReadAllTextAsync(cachedPackage, token));
            else if (priorState == "newer")
                Assert.Equal("12345678", await File.ReadAllTextAsync(cachedPackage, token));
            else
                Assert.False(File.Exists(cachedPackage));
            Assert.Equal("1234", await File.ReadAllTextAsync(newerPartial, token));
            Assert.True(File.Exists(newerPartial + ".etag"));
            Assert.Equal("12345678", await File.ReadAllTextAsync(newPackage, token));
            Assert.Equal("User copy", await File.ReadAllTextAsync(unowned, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(PackageVerificationFailure.None)]
    [InlineData(PackageVerificationFailure.Signature)]
    public async Task Locked_checkpoint_metadata_preserves_the_package_verification_result(PackageVerificationFailure failure)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
        var target = Path.Combine(directory.FullName, $"ChatGPT-x64-{release.Version}.msix");
        var partial = target + ".partial.msix";
        var metadata = partial + ".etag";
        try
        {
            await File.WriteAllTextAsync(partial, "12345678", token);
            await File.WriteAllTextAsync(metadata, $"X64|{release.Version}|8|\"revision\"", token);
            using var held = File.OpenRead(metadata);
            using var http = new HttpClient(new ResponseHandler(_ => throw new InvalidOperationException("Unexpected request.")));
            var verifier = new PassingVerifier { Failure = failure };
            var downloader = new ResumablePackageDownloadService(directory.FullName, verifier, http);
            var progress = new RecordedProgress();

            if (failure == PackageVerificationFailure.None)
            {
                await downloader.DownloadAsync(release, target, progress, token);
                Assert.Equal("12345678", await File.ReadAllTextAsync(target, token));
                Assert.Equal([PackageDownloadPhase.Verifying, PackageDownloadPhase.Verified], progress.Phases);
            }
            else
            {
                var error = await Assert.ThrowsAsync<PackageVerificationException>(() =>
                    downloader.DownloadAsync(release, target, progress, token));
                Assert.Equal(failure, error.Failure);
                Assert.False(File.Exists(target));
                Assert.Equal([PackageDownloadPhase.Verifying], progress.Phases);
            }

            Assert.False(File.Exists(partial));
            Assert.True(File.Exists(metadata));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Invalid_cached_package_reports_failed_check_and_preserves_existing_file()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity);
        var target = Path.Combine(directory.FullName, $"ChatGPT-x64-{release.Version}.msix");
        try
        {
            await File.WriteAllTextAsync(target, "User copy", token);
            using var http = new HttpClient(new ResponseHandler(_ => throw new InvalidOperationException("Unexpected request.")));
            var verifier = new PassingVerifier { Failure = PackageVerificationFailure.Length };
            var downloader = new ResumablePackageDownloadService(directory.FullName, verifier, http);

            var failure = await Assert.ThrowsAsync<PackageVerificationException>(() =>
                downloader.DownloadAsync(release, target, new RecordedProgress(), token));

            Assert.Equal(PackageVerificationFailure.Length, failure.Failure);
            Assert.Equal("User copy", await File.ReadAllTextAsync(target, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Keeps_the_first_pause_checkpoint_and_completion_on_fast_downloads()
    {
        const int checkpoint = 1024 * 1024;
        const int size = 4 * checkpoint;
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), size, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(new byte[size])
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                return response;
            }));
            var downloader = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http,
                timeProvider: new FixedProgressClock());
            var recorded = new RecordedProgress();

            await downloader.DownloadAsync(release, Path.Combine(directory.FullName, "ChatGPT-x64.msix"), recorded, token);

            Assert.Equal(new long[] { 0, checkpoint, size, size }, recorded.Values);
            Assert.Equal([PackageDownloadPhase.Transferring, PackageDownloadPhase.Transferring,
                PackageDownloadPhase.Verifying, PackageDownloadPhase.Verified], recorded.Phases);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancellation_keeps_partial_bytes_for_a_new_download_service(bool resumeAfterRestart)
    {
        const int checkpoint = 1024 * 1024;
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var target = Path.Combine(directory.FullName, "ChatGPT-x64.msix");
        var payload = new byte[checkpoint + 16];
        Array.Fill(payload, (byte)0x3a);
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");

        try
        {
            var requests = 0;
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                var full = requests++ == 0;
                Assert.Equal(full ? null : (long?)checkpoint, request.Headers.Range?.Ranges.Single().From);
                Assert.Equal("\"revision\"", request.Headers.IfMatch.Single().Tag);
                var response = new HttpResponseMessage(full ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                {
                    RequestMessage = request,
                    Content = full ? new ByteArrayContent(payload) : new ByteArrayContent(payload, checkpoint, 16)
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentLength = full ? payload.Length : 16;
                if (!full)
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(checkpoint, payload.Length - 1, payload.Length);
                return response;
            }));
            using var pause = CancellationTokenSource.CreateLinkedTokenSource(token);
            var download = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http, resumeAfterRestart);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.DownloadAsync(release, target,
                new PauseAfterCheckpoint(pause, checkpoint), pause.Token));
            Assert.False(File.Exists(target));
            Assert.Equal(checkpoint, new FileInfo(target + ".partial.msix").Length);

            var volume = Path.GetPathRoot(directory.FullName)!;
            var freeBytes = payload.LongLength * 2 + 15;
            var diskSpace = new WindowsPackageDiskSpace(volume, _ => freeBytes);
            var reopened = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http,
                resumeAfterRestart, diskSpace);
            await Assert.ThrowsAsync<InsufficientPackageSpaceException>(() =>
                reopened.DownloadAsync(release, target, new RecordedProgress(), token));
            Assert.Equal(1, requests);
            Assert.Equal(checkpoint, new FileInfo(target + ".partial.msix").Length);

            freeBytes++;
            await reopened.DownloadAsync(release, target, new RecordedProgress(), token);
            Assert.Equal(payload, await File.ReadAllBytesAsync(target, token));
            Assert.Equal(2, requests);
            Assert.False(File.Exists(target + ".partial.msix.etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, "session:00000000000000000000000000000000|")]
    [InlineData(false, "session:00000000000000000000000000000000|")]
    [InlineData(true, "")]
    [InlineData(false, "")]
    public async Task Restart_preference_controls_previous_checkpoints(bool resumeAfterRestart, string recordPrefix)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var target = Path.Combine(directory.FullName, "ChatGPT-x64.msix");
        var partial = target + ".partial.msix";
        byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8];
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");

        try
        {
            await File.WriteAllBytesAsync(partial, payload[..4], token);
            await File.WriteAllTextAsync(partial + ".etag", recordPrefix + "X64|26.12.5.0|8|\"revision\"", token);
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                Assert.Equal(resumeAfterRestart ? 4L : (long?)null, request.Headers.Range?.Ranges.Single().From);
                var response = new HttpResponseMessage(resumeAfterRestart ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(resumeAfterRestart ? payload[4..] : payload)
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                if (resumeAfterRestart)
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(4, 7, 8);
                return response;
            }));
            var download = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http, resumeAfterRestart);

            await download.DownloadAsync(release, target, new RecordedProgress(), token);

            Assert.Equal(payload, await File.ReadAllBytesAsync(target, token));
            Assert.False(File.Exists(partial + ".etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(nameof(HttpIOException))]
    [InlineData(nameof(OperationCanceledException))]
    public async Task Continues_an_interrupted_body_from_the_bytes_already_written(string? interruption)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var target = Path.Combine(directory.FullName, "ChatGPT-x64.msix");
        byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8];
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), payload.Length, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");

        try
        {
            var requests = 0;
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                var first = ++requests == 1;
                Assert.Equal(first ? null : 4L, request.Headers.Range?.Ranges.Single().From);
                Assert.Equal("\"revision\"", Assert.Single(request.Headers.IfMatch).Tag);
                var response = new HttpResponseMessage(first ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                {
                    RequestMessage = request,
                    Content = first ? new StreamContent(InterruptAfter(payload[..4], interruption))
                        : new ByteArrayContent(payload[4..])
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentLength = first ? payload.Length : 4;
                if (!first)
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(4, 7, 8);
                return response;
            }));
            var download = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            var progress = new RecordedProgress();

            await download.DownloadAsync(release, target, progress, token);

            Assert.Equal(2, requests);
            Assert.Equal(payload, await File.ReadAllBytesAsync(target, token));
            Assert.Contains(4, progress.Values);
            Assert.False(File.Exists(target + ".partial.msix.etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "1234")]
    [InlineData(HttpStatusCode.PartialContent, "1234567")]
    public async Task Keeps_checkpoint_when_bounded_retries_cannot_finish(HttpStatusCode retryStatus, string checkpoint)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var target = Path.Combine(directory.FullName, "ChatGPT-x64.msix");
        var partial = target + ".partial.msix";
        var release = new PackageRelease(new Version(26, 12, 5, 0), PackageArchitecture.X64,
            PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
            PackageRelease.OfficialIdentity, entityTag: "\"revision\"");

        try
        {
            var requests = 0;
            using var http = new HttpClient(new ResponseHandler(request =>
            {
                Assert.InRange(++requests, 1, 4);
                var first = requests == 1;
                var offset = requests + 2;
                Assert.Equal(first ? null : (long?)offset, request.Headers.Range?.Ranges.Single().From);
                var status = first ? HttpStatusCode.OK : retryStatus;
                var response = new HttpResponseMessage(status)
                {
                    RequestMessage = request,
                    Content = new StringContent(first ? "1234" : status == HttpStatusCode.OK ? "12345678" : (offset + 1).ToString())
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"revision\"");
                response.Content.Headers.ContentLength = status == HttpStatusCode.OK ? 8 : 8 - offset;
                if (status == HttpStatusCode.PartialContent)
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, 7, 8);
                return response;
            }));
            var download = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);

            await Assert.ThrowsAsync<EndOfStreamException>(() =>
                download.DownloadAsync(release, target, new RecordedProgress(), token));

            Assert.Equal(retryStatus == HttpStatusCode.OK ? 2 : 4, requests);
            Assert.False(File.Exists(target));
            Assert.Equal(checkpoint, await File.ReadAllTextAsync(partial, token));
            Assert.True(File.Exists(partial + ".etag"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.PartialContent, 4, "revision", null)]
    [InlineData(HttpStatusCode.OK, 0, "revision", null)]
    [InlineData(HttpStatusCode.PartialContent, 3, "revision", typeof(InvalidDataException))]
    [InlineData(HttpStatusCode.PartialContent, 4, "changed", typeof(PackageRevisionChangedException))]
    [InlineData(HttpStatusCode.PreconditionFailed, 0, "revision", typeof(PackageRevisionChangedException))]
    [InlineData(HttpStatusCode.RequestedRangeNotSatisfiable, 0, "revision", typeof(PackageRevisionChangedException))]
    public async Task Only_resumes_compatible_entity_and_range(HttpStatusCode responseStatus,
        int rangeStart, string tag, Type? expectedFailure)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        var destination = Path.Combine(directory.FullName, "ChatGPT-x64.msix");
        try
        {
            using var http = new HttpClient(new Handler(responseStatus, rangeStart, tag));
            var download = new ResumablePackageDownloadService(directory.FullName, new PassingVerifier(), http);
            var release = new PackageRelease(new Version(26, 1123, 13983, 0), PackageArchitecture.X64,
                PackageRelease.GetOfficialUri(PackageArchitecture.X64), 8, PackageRelease.OfficialPublisher,
                PackageRelease.OfficialIdentity, entityTag: "\"revision\"");
            var progress = new RecordedProgress();
            await File.WriteAllTextAsync(destination + ".partial.msix", "1234", cancellationToken);
            var revision = FormattableString.Invariant($"{release.Architecture}|{release.Version}|{release.Size}|{release.EntityTag}");
            await PackageResumeRecord.SaveAsync(destination + ".partial.msix.etag", revision, false, cancellationToken);

            if (expectedFailure is null)
            {
                await download.DownloadAsync(release, destination, progress, cancellationToken);
                Assert.Equal("12345678", await File.ReadAllTextAsync(destination, cancellationToken));
                Assert.Equal(8, progress.Values[^1]);
                Assert.Equal(progress.Values.Order(), progress.Values);
            }
            else
            {
                var failure = await Record.ExceptionAsync(() =>
                    download.DownloadAsync(release, destination, progress, cancellationToken));
                Assert.IsType(expectedFailure, failure);
                Assert.False(File.Exists(destination));
            }
            Assert.False(File.Exists(destination + ".partial.msix"));
            Assert.False(File.Exists(destination + ".partial.msix.etag"));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                download.DownloadAsync(release, "../escape.msix", progress, cancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Stream InterruptAfter(byte[] bytes, string? interruption) => interruption switch
    {
        nameof(HttpIOException) => new InterruptedBody(bytes, new HttpIOException(HttpRequestError.ResponseEnded)),
        nameof(OperationCanceledException) => new InterruptedBody(bytes, new OperationCanceledException()),
        _ => new MemoryStream(bytes)
    };

    private sealed class InterruptedBody(byte[] bytes, Exception interruption) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position == Length ? ValueTask.FromException<int>(interruption) : base.ReadAsync(buffer, cancellationToken);
    }

    private sealed class PassingVerifier : IPackageVerifier
    {
        public PackageVerificationFailure Failure { get; set; } = PackageVerificationFailure.None;

        public Task<PackageVerificationResult> VerifyAsync(string packagePath, PackageRelease expectedRelease,
            CancellationToken cancellationToken) => Task.FromResult(new PackageVerificationResult(Failure));
    }

    private sealed class RecordedProgress : IProgress<DownloadProgress>
    {
        public List<long> Values { get; } = [];
        public List<PackageDownloadPhase> Phases { get; } = [];
        public void Report(DownloadProgress value)
        {
            Values.Add(value.ReceivedBytes);
            Phases.Add(value.Phase);
        }
    }

    private sealed class FixedProgressClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }

    private sealed class PauseAfterCheckpoint(CancellationTokenSource pause, int checkpoint) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value)
        {
            if (value.CanResume && value.ReceivedBytes >= checkpoint)
                pause.Cancel();
        }
    }

    private sealed class AsyncResponseHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }

    private sealed class ResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request));
    }

    private sealed class Handler(HttpStatusCode status, int rangeStart, string tag) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(4L, request.Headers.Range?.Ranges.Single().From);
            Assert.Equal("\"revision\"", request.Headers.IfMatch.Single().Tag);
            var body = status == HttpStatusCode.OK ? "12345678" : "5678";
            var response = new HttpResponseMessage(status)
            {
                RequestMessage = request,
                Content = new StringContent(body)
            };
            response.Headers.ETag = new EntityTagHeaderValue($"\"{tag}\"");
            response.Content.Headers.ContentLength = status == HttpStatusCode.OK ? 8 : 4;
            if (status == HttpStatusCode.PartialContent)
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(rangeStart, 7, 8);
            return Task.FromResult(response);
        }
    }
}
