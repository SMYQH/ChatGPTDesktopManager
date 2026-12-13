using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ChatGPTDesktopManager.Application.Updates;
using Microsoft.Win32.SafeHandles;

namespace ChatGPTDesktopManager.Windows.Packages;

public sealed class ManagerInstaller
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(30) };

    private readonly string _root;
    private readonly HttpClient _http;
    private readonly Func<string, Version, bool> _matchesVersion;

    public ManagerInstaller(string dataDirectory) : this(dataDirectory, Http, (path, version) =>
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return MatchesProduct(info.ProductName, new Version(info.FileMajorPart, info.FileMinorPart,
            info.FileBuildPart, info.FilePrivatePart), version);
    }) { }

    // Inno Setup pads the product name with spaces in its version resource.
    internal static bool MatchesProduct(string? name, Version actual, Version expected) =>
        name?.TrimEnd(' ') == "ChatGPT Desktop Manager" && actual == expected;

    internal ManagerInstaller(string dataDirectory, HttpClient http, Func<string, Version, bool> matchesVersion)
    {
        _root = Path.Combine(dataDirectory, "ManagerUpdates");
        _http = http;
        _matchesVersion = matchesVersion;
    }

    public static bool CanDownload(ManagerRelease release, Version installed) => DownloadUri(release, installed) is not null;

    private static Uri? DownloadUri(ManagerRelease release, Version installed)
    {
        if (release.Version <= installed || release.PackageFileName != "Setup.exe"
            || release.PackageSize is <= 0 or > 512 * 1024 * 1024
            || release.PackageSha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
            return null;

        var tag = "v" + release.Version;
        var root = GitHubManagerReleaseCatalog.Releases;
        if (release.Version.Revision == 0 && release.ReleasePage.OriginalString == root + "tag/v" + release.Version.ToString(3))
            tag = "v" + release.Version.ToString(3);
        return release.ReleasePage.OriginalString == root + "tag/" + tag
            ? new Uri(root + "download/" + tag + "/Setup.exe") : null;
    }

    public async Task<VerifiedManagerInstaller> DownloadAsync(ManagerRelease release, Version installed,
        IProgress<int> progress, CancellationToken token)
    {
        var uri = DownloadUri(release, installed) ?? throw new InvalidDataException();
        using var response = await OpenAsync(uri, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentEncoding.Count != 0
            || response.Content.Headers.ContentLength is long size && size != release.PackageSize)
            throw new InvalidDataException();

        var directory = Directory.CreateDirectory(_root);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Invalid update directory.");
        var folder = directory.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder.FullName, "Setup.exe");
        FileStream? locked = null;
        var created = false;
        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                created = true;
                await CopyAsync(response.Content, output, release.PackageSize, progress, token).ConfigureAwait(false);
            }

            // Hash the file that will be executed and deny changes through the Setup handoff.
            locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, true);
            var digest = await SHA256.HashDataAsync(locked, token).ConfigureAwait(false);
            if (locked.Length != release.PackageSize || !CryptographicOperations.FixedTimeEquals(
                    digest, Convert.FromHexString(release.PackageSha256!)) || !_matchesVersion(path, release.Version))
                throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            return new VerifiedManagerInstaller(locked);
        }
        catch
        {
            locked?.Dispose();
            if (created)
                Cleanup(folder);
            throw;
        }
    }

    private async Task<HttpResponseMessage> OpenAsync(Uri uri, CancellationToken token)
    {
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("ChatGPTDesktopManager");
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
                return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                {
                    response.EnsureSuccessStatusCode();
                    throw new InvalidDataException();
                }
                if (hop >= 2 || response.Headers.Location is not { IsAbsoluteUri: true } next
                    || next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo.Length != 0
                    || next.IdnHost != "release-assets.githubusercontent.com")
                    throw new InvalidDataException();
                uri = next;
            }
        }
    }

    private static async Task CopyAsync(HttpContent content, FileStream output, long size, IProgress<int> progress,
        CancellationToken token)
    {
        await using var body = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            var last = -1;
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                var count = await body.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0)
                    break;
                if (output.Position + count > size)
                    throw new InvalidDataException();
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                var percent = (int)(output.Position * 100 / size);
                if (percent != last)
                    progress.Report(last = percent);
            }
            if (output.Position != size)
                throw new InvalidDataException();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void CleanupPreviousDownloads()
    {
        try
        {
            var root = new DirectoryInfo(_root);
            if (root.Exists && !root.Attributes.HasFlag(FileAttributes.ReparsePoint))
                foreach (var folder in root.EnumerateDirectories())
                    if (Guid.TryParseExact(folder.Name, "N", out _))
                        Cleanup(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void Cleanup(DirectoryInfo folder)
    {
        try
        {
            folder.Refresh();
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;
            File.Delete(Path.Combine(folder.FullName, "Setup.exe"));
            folder.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Setup may still hold the installer open when the updated manager starts.
        }
    }
}

public sealed class VerifiedManagerInstaller : IDisposable
{
    private readonly FileStream _locked;
    private bool _started;
    internal VerifiedManagerInstaller(FileStream locked) => _locked = locked;
    internal string Path => _locked.Name;

    internal static ProcessStartInfo StartInfo(string path, string? token)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory };
        if (token is not null)
        {
            info.ArgumentList.Add("/SILENT");
            info.ArgumentList.Add("/NORESTART");
            info.ArgumentList.Add("/NOCLOSEAPPLICATIONS");
            info.ArgumentList.Add("/ManagerUpdate=" + token);
        }
        return info;
    }

    public async Task<bool> LaunchAsync(bool installed)
    {
        ObjectDisposedException.ThrowIf(_locked.SafeFileHandle.IsClosed, this);
        if (_started)
            throw new InvalidOperationException();
        var token = installed ? Guid.NewGuid().ToString("N") : null;
        // Let Setup request elevation so it can restart the manager as the original user.
        using var process = Process.Start(StartInfo(Path, token)) ?? throw new InvalidOperationException();
        if (token is not null)
        {
            var timer = Stopwatch.StartNew();
            while (true)
            {
                using var ready = OpenMutex(0x00100000, false, "ChatGPTDesktopManager.Update." + token);
                if (!ready.IsInvalid)
                    break;
                if (process.HasExited || timer.Elapsed > TimeSpan.FromMinutes(3))
                    return false;
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        _started = true;
        return true;
    }

    // SYNCHRONIZE alone suffices to observe the elevated installer's per-launch mutex.
    [DllImport("kernel32.dll", EntryPoint = "OpenMutexW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeWaitHandle OpenMutex(uint access, bool inheritHandle, string name);

    public void Dispose()
    {
        _locked.Dispose();
        if (!_started)
            ManagerInstaller.Cleanup(new DirectoryInfo(System.IO.Path.GetDirectoryName(Path)!));
    }
}
