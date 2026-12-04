namespace ChatGPTDesktopManager.Core.Policy;

public sealed record PolicySnapshot(
    bool FileExisted, ReadOnlyMemory<byte> OriginalBytes, string? OriginalSha256, string? AppliedSha256);
