namespace ChatGPTDesktopManager.Core.Packages;

public enum PackageDownloadPhase { Transferring, Verifying, Verified }

public sealed record DownloadProgress(long ReceivedBytes, long? TotalBytes, bool CanResume,
    PackageDownloadPhase Phase = PackageDownloadPhase.Transferring);
