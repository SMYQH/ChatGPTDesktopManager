namespace ChatGPTDesktopManager.Core.Packages;

public sealed record DownloadProgress(long ReceivedBytes, long? TotalBytes, bool CanResume);
