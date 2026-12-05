using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

internal static class PackageResumeRecord
{
    private const int MaximumBytes = 4096;
    private const string SessionPrefix = "session:";
    private static readonly Guid CurrentSession = Guid.NewGuid();

    public static string ForCurrentSession(string revision) => $"{SessionPrefix}{CurrentSession:N}|{revision}";

    private static ReadOnlySpan<char> GetRevision(ReadOnlySpan<char> record, out bool currentSession)
    {
        currentSession = false;
        if (!record.StartsWith(SessionPrefix, StringComparison.Ordinal))
            return record;

        var separator = record.IndexOf('|');
        if (separator != SessionPrefix.Length + 32
            || !Guid.TryParseExact(record.Slice(SessionPrefix.Length, 32), "N", out var session))
            return default;

        currentSession = session == CurrentSession;
        return record[(separator + 1)..];
    }

    public static (long Offset, bool Owned) FindCheckpoint(string partial, string metadata, string? revision,
        long size, bool resumeAfterRestart)
    {
        if (revision is null)
            return default;
        var file = new FileInfo(partial);
        if (!IsPlainFile(file) || ReadMetadata(metadata) is not { } record)
            return default;

        var savedRevision = GetRevision(record, out var currentSession);
        if (file.Length <= size && savedRevision.SequenceEqual(revision))
            return (resumeAfterRestart || currentSession ? file.Length : 0, true);
        return (0, DescribesPartial(file, savedRevision));
    }

    public static bool IsOwnedPartial(string partial, string metadata, bool resumeAfterRestart)
    {
        var file = new FileInfo(partial);
        if (!IsPlainFile(file) || ReadMetadata(metadata) is not { } record)
            return false;

        var revision = GetRevision(record, out var currentSession);
        return (resumeAfterRestart || currentSession) && DescribesPartial(file, revision);
    }

    private static bool DescribesPartial(FileInfo file, ReadOnlySpan<char> revision)
    {
        Span<Range> fields = stackalloc Range[4];
        return revision.Split(fields, '|') == fields.Length
            && Enum.TryParse<PackageArchitecture>(revision[fields[0]], out var architecture)
            && Enum.IsDefined(architecture) && Version.TryParse(revision[fields[1]], out var version) && version.Revision >= 0
            && long.TryParse(revision[fields[2]], NumberStyles.None, CultureInfo.InvariantCulture, out var total)
            && total is > 0 and <= PackageRelease.MaximumPackageBytes && file.Length > 0 && file.Length <= total
            && EntityTagHeaderValue.TryParse(revision[fields[3]].ToString(), out var tag) && !tag.IsWeak && tag.Tag != "*"
            && file.Name == $"ChatGPT-{PackageRelease.GetArchitectureLabel(architecture)}-{version}.msix.partial.msix";
    }

    private static bool IsPlainFile(FileInfo file) =>
        file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0;

    private static string? ReadMetadata(string path)
    {
        if (!IsPlainFile(new FileInfo(path)))
            return null;

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
            var length = file.Length;
            if (length is <= 0 or > MaximumBytes)
                return null;

            using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
                bufferSize: (int)length, leaveOpen: true);
            return reader.ReadToEnd();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static async Task SaveAsync(string metadata, string revision, bool overwrite, CancellationToken cancellationToken)
    {
        var staged = Path.Combine(Path.GetDirectoryName(metadata)!, $".{Guid.NewGuid():N}.part");
        try
        {
            await using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, useAsync: true))
            {
                var bytes = Encoding.UTF8.GetBytes(ForCurrentSession(revision));
                await file.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, metadata, overwrite);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
