using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What a run reports when the engine says that a process of it was killed for lack of memory, checked against a
/// stand-in daemon on 127.0.0.1. The runs are recorded, so the class keeps telemetry in a folder of its own and shares
/// the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class OutOfMemoryTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_OutOfMemory", Guid.NewGuid().ToString("N"));
    private readonly string _workDir = Directory.CreateTempSubdirectory("out-of-memory-").FullName;
    private readonly RecordingRunFeedback _feedback = new();
    private readonly DockerDaemonDouble _daemon;
    private readonly E2ETestServiceProvider _provider = new();
    private bool _recordedAsOomKilled;

    public OutOfMemoryTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        ContainerTelemetry.LogLevelChecker = () => "Errors Only";
        ContainerTelemetry.TelemetryOptedOutChecker = () => false;
        var port = DockerDaemonDouble.FreePort();
        _daemon = DockerDaemonDouble.Start(port, "1.47");
        _daemon.RunsContainers = true;
        _daemon.OnImageInspect = () => { };
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/nextpnr:latest");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.LogLevelSetting, "Errors Only");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.MemoryLimitSetting, 512.0);
    }

    public void Dispose()
    {
        _daemon.Dispose();
        _provider.Dispose();
        Directory.Delete(_workDir, true);
        try
        {
            ContainerTelemetry.Shutdown();
            if (Directory.Exists(_telemetryDir))
            {
                Directory.Delete(_telemetryDir, true);
            }
        }
        catch { /* best effort */ }
    }

    // 137 when the tool itself was killed; another code when it was a program that the tool had started.
    [Theory]
    [InlineData(137)]
    [InlineData(1)]
    public async Task ToolKilledForItsMemory_NamesTheMemoryLimitInForce(int exitCode)
    {
        _daemon.WaitAnswer = $"{{\"StatusCode\":{exitCode}}}";
        _daemon.OomKilled = true;

        Assert.False(await RunAsync());

        Assert.Equal([$"{Exited(exitCode)}. A process of the run was killed for lack of memory; the Memory Limit in force is 512 MB"], _feedback.Errors);
        Assert.True(_recordedAsOomKilled);
    }

    [Fact]
    public async Task ToolKilledForItsMemory_WithoutALimit_NamesTheMemoryOfTheEngine()
    {
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.MemoryLimitSetting, 0.0);
        _daemon.WaitAnswer = "{\"StatusCode\":137}";
        _daemon.OomKilled = true;

        Assert.False(await RunAsync());

        Assert.Equal([$"{Exited(137)}. A process of the run was killed for lack of memory; no Memory Limit is set, so the container engine's own memory ran out"], _feedback.Errors);
    }

    // 137 is any kill, so without the word of the engine the line does not claim that memory was the cause.
    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task ToolKilledWithoutTheWordOfTheEngine_NamesNoCause(bool? oomKilled)
    {
        _daemon.WaitAnswer = "{\"StatusCode\":137}";
        _daemon.OomKilled = oomKilled;

        Assert.False(await RunAsync());

        Assert.Equal([Exited(137)], _feedback.Errors);
        // The history goes by the exit code alone when the inspection fails.
        Assert.Equal(oomKilled is null, _recordedAsOomKilled);
    }

    [Fact]
    public async Task ToolThatSucceedsAllTheSame_StaysSilent()
    {
        _daemon.OomKilled = true;

        Assert.True(await RunAsync());

        Assert.Empty(_feedback.Errors);
    }

    private string Exited(int exitCode) => $"[{Path.GetFileName(_workDir)}]: nextpnr-ecp5 exited with code {exitCode}";

    private async Task<bool> RunAsync()
    {
        using var strategy = new DockerExecutionStrategy(_provider) { HostFeedback = _feedback };
        var (success, _) = await strategy.ExecuteAsync(new ToolCommand
        {
            Executable = "nextpnr-ecp5",
            ToolName = "nextpnr-ecp5",
            WorkingDirectory = _workDir,
            CommandArguments = []
        }, TestContext.Current.CancellationToken);
        // Read before the strategy ends, which closes the history.
        _recordedAsOomKilled = ContainerTelemetry.GetRecentEntries().Any(entry => entry.OomKilled);
        return success;
    }
}
