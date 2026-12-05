using System.Text;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Core.Policy;

namespace ChatGPTDesktopManager.Windows.Policy;

public sealed class ManagedUpdatePolicyStore(IRequirementsTomlEditor editor, IPrivilegedFileWriter writer)
    : IManagedUpdatePolicyStore
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    public async Task<bool?> GetInAppUpdatesAsync(CancellationToken cancellationToken)
    {
        var source = await writer.ReadAsync(cancellationToken).ConfigureAwait(false);
        return editor.GetInAppUpdates(Decode(source));
    }

    public async Task<PolicySnapshot> SetInAppUpdatesAsync(bool? value, CancellationToken cancellationToken)
    {
        var source = await writer.ReadAsync(cancellationToken).ConfigureAwait(false);
        return await SetInAppUpdatesAsync(value, source, null, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<PolicySnapshot> SetInAppUpdatesAsync(bool? value, byte[]? source,
        Func<PolicySnapshot, Task>? beforeWrite, CancellationToken cancellationToken)
    {
        var edited = editor.SetInAppUpdates(Decode(source), value);
        byte[]? replacement = source is null && edited.Length == 0
            ? null : Encode(edited, source.AsSpan().StartsWith(Utf8Bom));
        var previousHash = AtomicPolicyFileWriter.Hash(source);
        var newHash = AtomicPolicyFileWriter.Hash(replacement);
        var snapshot = new PolicySnapshot(source is not null, source ?? [], previousHash, newHash);
        if (previousHash != newHash)
        {
            if (beforeWrite is not null)
                await beforeWrite(snapshot).ConfigureAwait(false);
            await writer.ReplaceAsync(previousHash, replacement, cancellationToken).ConfigureAwait(false);
        }
        return snapshot;
    }

    public async Task RestoreAsync(PolicySnapshot snapshot, CancellationToken cancellationToken)
    {
        var original = snapshot.FileExisted ? snapshot.OriginalBytes.ToArray() : null;
        if (AtomicPolicyFileWriter.Hash(original) != snapshot.OriginalSha256)
            throw new InvalidDataException("The policy backup failed verification.");
        if (original is not null)
            editor.GetInAppUpdates(Decode(original));
        await writer.ReplaceAsync(snapshot.AppliedSha256, original, cancellationToken).ConfigureAwait(false);
    }

    internal static string Decode(byte[]? contents)
    {
        var bytes = contents.AsSpan();
        if (bytes.StartsWith(Utf8Bom))
            bytes = bytes[Utf8Bom.Length..];

        try
        {
            return Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("requirements.toml must be UTF-8.", error);
        }
    }

    private static byte[] Encode(string contents, bool bom) =>
        bom ? [.. Utf8Bom, .. Utf8.GetBytes(contents)] : Utf8.GetBytes(contents);
}
