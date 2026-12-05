using System.Security.Cryptography;
using ChatGPTDesktopManager.Application.Policy;

namespace ChatGPTDesktopManager.Windows.Policy;

internal sealed class AtomicPolicyFileWriter
    : IPrivilegedFileWriter
{
    internal const int MaximumBytes = 1024 * 1024;
    private readonly string _path;
    private readonly SemaphoreSlim _writer = new(1, 1);

    internal AtomicPolicyFileWriter(string path) => _path = Path.GetFullPath(path);

    public async Task<byte[]?> ReadAsync(CancellationToken cancellationToken)
    {
        var (contents, _) = await ReadVersionAsync(cancellationToken).ConfigureAwait(false);
        return contents;
    }

    internal Task<(byte[]? Contents, DateTimeOffset LastWrite)> ReadVersionAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadCoreAsync(cancellationToken), cancellationToken);

    public Task ReplaceAsync(string? expectedHash, byte[]? replacement, CancellationToken cancellationToken)
    {
        if (replacement?.Length > MaximumBytes)
            throw new InvalidDataException("The policy file exceeds its size limit.");

        return Task.Run(async () =>
        {
            await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ReplaceCoreAsync(expectedHash, replacement, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writer.Release();
            }
        }, cancellationToken);
    }

    internal static string? Hash(byte[]? contents) =>
        contents is null ? null : Hash(contents.AsSpan());

    internal static string Hash(ReadOnlySpan<byte> contents) =>
        Convert.ToHexString(SHA256.HashData(contents));

    private async Task ReplaceCoreAsync(string? expectedHash, byte[]? replacement, CancellationToken cancellationToken)
    {
        var (current, _) = await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
        if (Hash(current) != expectedHash)
            throw new PolicyConflictException();
        if ((replacement is null) == (current is null)
            && (replacement is null || replacement.AsSpan().SequenceEqual(current)))
            return;

        if (replacement is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(_path);
            return;
        }

        var parent = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, $".manager-policy-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.WriteThrough
            }))
            {
                await file.WriteAsync(replacement, cancellationToken).ConfigureAwait(false);
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            var (latest, _) = await ReadCoreAsync(cancellationToken).ConfigureAwait(false);
            if (Hash(latest) != expectedHash)
                throw new PolicyConflictException();

            cancellationToken.ThrowIfCancellationRequested();
            if (current is null)
                File.Move(temporary, _path);
            else
                File.Replace(temporary, _path, null);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private async Task<(byte[]? Contents, DateTimeOffset LastWrite)> ReadCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            for (var dir = new DirectoryInfo(Path.GetDirectoryName(_path)!); dir is not null; dir = dir.Parent)
            {
                if ((File.GetAttributes(dir.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A policy directory is a reparse point.");
            }
            if ((File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The policy file is a reparse point.");

            await using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length > MaximumBytes)
                throw new InvalidDataException("The policy file exceeds its size limit.");
            var data = new byte[(int)file.Length];
            await file.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            return (data, File.GetLastWriteTimeUtc(file.SafeFileHandle));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, default);
        }
    }
}
