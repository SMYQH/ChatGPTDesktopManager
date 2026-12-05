using System.Globalization;
using System.Text;

namespace ChatGPTDesktopManager.Windows.Packages;

internal static class PackageCacheRetention
{
    private const string ReceiptSuffix = ".desktop-manager-cache";
    private const string PartialSuffix = ".partial.msix";

    public static void TrimSupersededPartials(string directory, string packageName, string prefix)
    {
        try
        {
            foreach (var partial in Directory.EnumerateFiles(directory, prefix + "*.msix" + PartialSuffix))
            {
                var metadata = partial + ".etag";
                if (Path.GetFileName(partial).Equals(packageName + PartialSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    if (PackageResumeRecord.IsOwnedPartial(partial, metadata, resumeAfterRestart: true))
                    {
                        File.Delete(partial);
                        File.Delete(metadata);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Leave locked files for the next cache operation.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Retention must not prevent download or verification.
        }
    }

    public static void RememberVerifiedPackage(string directory, string target, string prefix)
    {
        try
        {
            var receiptPath = target + ReceiptSuffix;
            var receipt = DescribePackage(target);
            if (receipt is null)
                return;

            // Only the download that created the package may create its receipt.
            using (var file = new FileStream(receiptPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(Encoding.UTF8.GetBytes(receipt));

            TrimPriorVerifiedPackages(directory, receiptPath, prefix);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A retention failure leaves the verified download usable.
        }
    }

    public static void ReuseVerifiedPackage(string directory, string target, string prefix)
    {
        try
        {
            var receiptPath = target + ReceiptSuffix;
            if (MatchesReceipt(receiptPath, target))
                TrimPriorVerifiedPackages(directory, receiptPath, prefix);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The current package remains usable while the cache is locked.
        }
    }

    private static void TrimPriorVerifiedPackages(string directory, string receiptPath, string prefix)
    {
        foreach (var priorReceipt in Directory.EnumerateFiles(directory, prefix + "*.msix" + ReceiptSuffix))
        {
            if (!priorReceipt.Equals(receiptPath, StringComparison.OrdinalIgnoreCase)
                && priorReceipt.EndsWith(ReceiptSuffix, StringComparison.Ordinal))
                TryRemovePriorPackage(priorReceipt, prefix);
        }
    }

    private static void TryRemovePriorPackage(string receiptPath, string prefix)
    {
        try
        {
            var package = receiptPath[..^ReceiptSuffix.Length];
            var name = Path.GetFileNameWithoutExtension(package);
            if (!name.StartsWith(prefix, StringComparison.Ordinal)
                || !Version.TryParse(name.AsSpan(prefix.Length), out var version) || version.Revision < 0
                || name != prefix + version || !MatchesReceipt(receiptPath, package))
                return;

            File.Delete(package);
            File.Delete(receiptPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Retry later if a lock or access error prevents removal.
        }
    }

    private static bool MatchesReceipt(string receiptPath, string package)
    {
        var receipt = new FileInfo(receiptPath);
        if (!receipt.Exists || (receipt.Attributes & FileAttributes.ReparsePoint) != 0)
            return false;

        var description = DescribePackage(package);
        if (description is null)
            return false;

        using var input = new FileStream(receiptPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> bytes = stackalloc byte[128];
        var length = input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length < bytes.Length && Encoding.UTF8.GetString(bytes[..length]) == description;
    }

    private static string? DescribePackage(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            return null;

        return string.Create(CultureInfo.InvariantCulture,
            $"ChatGPTDesktopManager v1|{file.Length}|{file.CreationTimeUtc.Ticks}|{file.LastWriteTimeUtc.Ticks}");
    }
}
