using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using ChatGPTDesktopManager.Core.Packages;

namespace ChatGPTDesktopManager.Windows.Packages;

internal static class PackageResumeRecord
{
    public const int MaximumBytes = 4096;
    private const string SessionPrefix = "session:";
    private static readonly Guid CurrentSession = Guid.NewGuid();

    public static string ForCurrentSession(string revision) => $"{SessionPrefix}{CurrentSession:N}|{revision}";

    public static string? GetRevision(string record, bool resumeAfterRestart)
    {
        if (!record.StartsWith(SessionPrefix, StringComparison.Ordinal))
            return resumeAfterRestart ? record : null;

        var separator = record.IndexOf('|');
        if (separator != SessionPrefix.Length + 32
            || !Guid.TryParseExact(record.AsSpan(SessionPrefix.Length, 32), "N", out var session))
            return null;

        return resumeAfterRestart || session == CurrentSession ? record[(separator + 1)..] : null;
    }

    public static bool IsOwnedPartial(string partial, string metadata, bool resumeAfterRestart)
    {
        var file = new FileInfo(partial);
        var record = new FileInfo(metadata);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || !record.Exists
            || (record.Attributes & FileAttributes.ReparsePoint) != 0 || record.Length is <= 0 or > MaximumBytes)
            return false;

        var fields = GetRevision(File.ReadAllText(metadata), resumeAfterRestart)?.Split('|', 4);
        return fields is { Length: 4 } && Enum.TryParse<PackageArchitecture>(fields[0], out var architecture)
            && Enum.IsDefined(architecture) && Version.TryParse(fields[1], out var version) && version.Revision >= 0
            && long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var total)
            && total is > 0 and <= PackageRelease.MaximumPackageBytes && file.Length > 0 && file.Length <= total
            && EntityTagHeaderValue.TryParse(fields[3], out var tag) && !tag.IsWeak && tag.Tag != "*"
            && file.Name == $"ChatGPT-{PackageRelease.GetArchitectureLabel(architecture)}-{version}.msix.partial.msix";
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
