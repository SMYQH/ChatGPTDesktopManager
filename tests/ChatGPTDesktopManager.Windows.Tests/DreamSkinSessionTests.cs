using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ChatGPTDesktopManager.Core.Appearance;
using ChatGPTDesktopManager.Windows.Appearance;
using ChatGPTDesktopManager.Windows.Packages;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class DreamSkinSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "desktop-manager-theme-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_conflict_after_the_initial_enable_attempt_prevents_force_close(bool live)
    {
        using var injector = Process.GetCurrentProcess();
        var state = Path.Combine(_root, "state.json");
        var managerState = Path.Combine(_root, "Manager");
        var closed = false;
        using var session = new WindowsChatGptRendererSession(managerState, state,
            _ => Task.FromResult(new ChatGptProcessState(closed ? [] : [DateTimeOffset.UnixEpoch], false)),
            findOfficialExecutable: _ => @"C:\Fixture\ChatGPT.exe", forceClose: _ => closed = true);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(CdpCapability.AppMustExit, (await session.StartAsync(token)).Capability);
        await WriteRecordAsync(injector.Id, injector.StartTime.ToUniversalTime());
        if (!live)
            await File.WriteAllTextAsync(state, "{", token);
        var original = await File.ReadAllBytesAsync(state, token);

        var result = await session.CloseForEnableAsync();

        Assert.False(closed);
        Assert.Equal(live ? ChatGptCloseResult.DreamSkinActive : ChatGptCloseResult.DreamSkinStateUnverified, result);
        Assert.Equal(CdpPortStatus.Closed, session.PortStatus);
        Assert.False(Directory.Exists(managerState));
        Assert.Equal(original, await File.ReadAllBytesAsync(state, token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Conflict_during_retry_package_lookup_blocks_activation_without_creating_a_marker(bool live)
    {
        using var injector = Process.GetCurrentProcess();
        var record = live ? JsonSerializer.Serialize(new
        {
            injectorPid = injector.Id, injectorStartedAt = injector.StartTime.ToUniversalTime()
        }) : "{";
        Directory.CreateDirectory(_root);
        var state = Path.Combine(_root, "state.json");
        var managerState = Path.Combine(_root, "Manager");
        var closed = false;
        var launches = 0;
        using var session = new WindowsChatGptRendererSession(managerState, state,
            _ => Task.FromResult(new ChatGptProcessState(closed ? [] : [DateTimeOffset.UnixEpoch], false)),
            findOfficialExecutable: _ =>
            {
                if (closed)
                    File.WriteAllText(state, record);
                return @"C:\Fixture\ChatGPT.exe";
            },
            launch: (_, _, _) =>
            {
                launches++;
                throw new UnauthorizedAccessException();
            },
            forceClose: _ => closed = true);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(CdpCapability.AppMustExit, (await session.StartAsync(token)).Capability);
        Assert.Equal(ChatGptCloseResult.Exited, await session.CloseForEnableAsync());

        var result = await session.StartAsync(token);

        Assert.Equal(0, launches);
        Assert.Equal(live ? CdpCapability.DreamSkinActive : CdpCapability.DreamSkinStateUnverified, result.Capability);
        Assert.Equal(CdpPortStatus.Closed, result.PortStatus);
        Assert.False(Directory.Exists(managerState));
        Assert.Equal(record, File.ReadAllText(state));
    }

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
