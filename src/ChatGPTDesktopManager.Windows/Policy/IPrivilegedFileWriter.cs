namespace ChatGPTDesktopManager.Windows.Policy;

public interface IPrivilegedFileWriter
{
    Task<byte[]?> ReadAsync(CancellationToken cancellationToken);
    Task ReplaceAsync(string? expectedHash, byte[]? replacement, CancellationToken cancellationToken);
}
