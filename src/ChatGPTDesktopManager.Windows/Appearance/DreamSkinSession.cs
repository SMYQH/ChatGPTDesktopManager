using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class DreamSkinSession
{
    private const int MaximumRecordBytes = 64 * 1024;

    public static string DefaultStateFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexDreamSkin", "state.json");

    public static CdpCapability? GetBlockReason(string stateFile)
    {
        try
        {
            if (IsReparsePoint(Path.GetDirectoryName(stateFile)!) || IsReparsePoint(stateFile))
                return CdpCapability.DreamSkinStateUnverified;

            using var record = new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[MaximumRecordBytes + 1];
            var count = record.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count > MaximumRecordBytes)
                return CdpCapability.DreamSkinStateUnverified;

            var offset = bytes.AsSpan(0, count).StartsWith("\uFEFF"u8) ? 3 : 0;
            using var document = JsonDocument.Parse(bytes.AsMemory(offset, count - offset), new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return CdpCapability.DreamSkinStateUnverified;
            if (!root.TryGetProperty("injectorPid", out var pid) || pid.ValueKind == JsonValueKind.Null)
                return null;
            if (pid.ValueKind != JsonValueKind.Number || !pid.TryGetInt32(out var id) || id <= 0
                || !root.TryGetProperty("injectorStartedAt", out var timestamp) || timestamp.ValueKind != JsonValueKind.String
                || !timestamp.TryGetDateTimeOffset(out var startedAt))
                return CdpCapability.DreamSkinStateUnverified;

            return IsRecordedProcessAlive(id, startedAt.UtcDateTime) ? CdpCapability.DreamSkinActive : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or Win32Exception)
        {
            return CdpCapability.DreamSkinStateUnverified;
        }
    }

    private static bool IsRecordedProcessAlive(int id, DateTime startedAt)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited && process.StartTime.ToUniversalTime() == startedAt;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
