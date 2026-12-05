using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class DreamSkinSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "desktop-manager-theme-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordedLiveProcessBlocksActivationBeforeCreatingManagerState(bool writeBom)
    {
        using var injector = Process.GetCurrentProcess();
        var state = await WriteRecordAsync(injector.Id, injector.StartTime.ToUniversalTime(), writeBom);
        var original = await File.ReadAllBytesAsync(state, TestContext.Current.CancellationToken);
        var managerState = Path.Combine(_root, "Manager");
        using var session = new WindowsChatGptRendererSession(managerState, state);

        var result = await session.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new RendererConnectionResult(CdpCapability.DreamSkinActive, CdpPortStatus.Closed), result);
        Assert.False(Directory.Exists(managerState));
        Assert.Equal(original, await File.ReadAllBytesAsync(state, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReusedProcessIdDoesNotBlockActivation()
    {
        using var process = Process.GetCurrentProcess();
        var state = await WriteRecordAsync(process.Id, process.StartTime.ToUniversalTime().AddSeconds(-1));

        Assert.Null(DreamSkinSession.GetBlockReason(state));
    }

    [Fact]
    public async Task AbsentRecordedProcessDoesNotBlockActivation()
    {
        var state = await WriteRecordAsync(int.MaxValue, DateTime.UtcNow);

        Assert.Null(DreamSkinSession.GetBlockReason(state));
    }

    [Fact]
    public async Task MissingRecordAndStatesWithoutInjectorDoNotBlockActivation()
    {
        var state = Path.Combine(_root, "state.json");
        Assert.Null(DreamSkinSession.GetBlockReason(state));
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(state, """{"schemaVersion":3,"injectorPid":null}""", TestContext.Current.CancellationToken);

        Assert.Null(DreamSkinSession.GetBlockReason(state));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"injectorPid\":1}")]
    public async Task UnverifiableRecordBlocksActivation(string contents)
    {
        Directory.CreateDirectory(_root);
        var state = Path.Combine(_root, "state.json");
        await File.WriteAllTextAsync(state, contents, TestContext.Current.CancellationToken);
        var managerState = Path.Combine(_root, "Manager");
        using var session = new WindowsChatGptRendererSession(managerState, state);

        var result = await session.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new RendererConnectionResult(CdpCapability.DreamSkinStateUnverified, CdpPortStatus.Closed), result);
        Assert.False(Directory.Exists(managerState));
    }

    [Fact]
    public async Task OversizedRecordIsUnverifiable()
    {
        Directory.CreateDirectory(_root);
        var state = Path.Combine(_root, "state.json");
        var contents = "{}".PadRight(64 * 1024 + 1);
        await File.WriteAllTextAsync(state, contents, TestContext.Current.CancellationToken);

        Assert.Equal(CdpCapability.DreamSkinStateUnverified, DreamSkinSession.GetBlockReason(state));
    }

    private async Task<string> WriteRecordAsync(int id, DateTime startedAt, bool writeBom = false)
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "state.json");
        var json = JsonSerializer.Serialize(new { injectorPid = id, injectorStartedAt = startedAt });
        await File.WriteAllTextAsync(file, json, new UTF8Encoding(writeBom), TestContext.Current.CancellationToken);
        return file;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
