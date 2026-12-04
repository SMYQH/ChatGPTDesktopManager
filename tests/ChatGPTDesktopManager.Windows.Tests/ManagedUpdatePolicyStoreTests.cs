using System.Text;
using ChatGPTDesktopManager.Application.Policy;
using ChatGPTDesktopManager.Windows.Policy;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class ManagedUpdatePolicyStoreTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restores_the_exact_original_policy(bool existed)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "requirements.toml");
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            byte[] original = [.. utf8.GetPreamble(), .. utf8.GetBytes("# policy\r\n[features]\r\nunrelated = 1\r\n")];
            if (existed)
                await File.WriteAllBytesAsync(path, original, token);

            var store = new ManagedUpdatePolicyStore(new RequirementsTomlEditor(), new AtomicPolicyFileWriter(path));
            var snapshot = await store.SetInAppUpdatesAsync(false, token);
            Assert.Equal(existed, snapshot.FileExisted);
            Assert.Contains("in_app_updates = false", await File.ReadAllTextAsync(path, token));

            await store.RestoreAsync(snapshot, token);
            Assert.Equal(existed, File.Exists(path));
            if (existed)
                Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Refuses_to_restore_over_newer_policy()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "requirements.toml");
            var store = new ManagedUpdatePolicyStore(new RequirementsTomlEditor(), new AtomicPolicyFileWriter(path));
            var snapshot = await store.SetInAppUpdatesAsync(false, token);
            var replacement = "[features]\nother = true\n";
            await File.WriteAllTextAsync(path, replacement, token);

            await Assert.ThrowsAsync<PolicyConflictException>(() => store.RestoreAsync(snapshot, token));
            Assert.Equal(replacement, await File.ReadAllTextAsync(path, token));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReadsCurrentDisabledRevisionEvenWhenLastWriteTimeIsPreserved()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "requirements.toml");
            Assert.Null(await WindowsManagedPolicyCommand.GetLocalDisableRevisionAsync(path, token));

            await File.WriteAllTextAsync(path, "[features]\nin_app_updates = false\n", token);
            var initial = Assert.IsType<ManagedPolicyRevision>(
                await WindowsManagedPolicyCommand.GetLocalDisableRevisionAsync(path, token));

            await File.WriteAllTextAsync(path, "[features]\nin_app_updates = false\nother = true\n", token);
            File.SetLastWriteTimeUtc(path, initial.LastWrite.UtcDateTime);
            var current = Assert.IsType<ManagedPolicyRevision>(
                await WindowsManagedPolicyCommand.GetLocalDisableRevisionAsync(path, token));
            Assert.Equal(initial.LastWrite, current.LastWrite);
            Assert.NotEqual(initial.Sha256, current.Sha256);

            await File.WriteAllTextAsync(path, "[features]\nin_app_updates = true\n", token);
            Assert.Null(await WindowsManagedPolicyCommand.GetLocalDisableRevisionAsync(path, token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
