using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The output of a tool can still be on its way when the tool has ended, over a slow link or behind a handler that is
/// slower than the tool. A run used to drop what came later than 5 s after the end, without a word and with success.
/// </summary>
[Collection("TelemetryTests")]
public sealed class LateOutputTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_LateOutput", Guid.NewGuid().ToString("N"));
    private readonly DockerDaemonDouble _daemon;
    private readonly E2ETestServiceProvider _provider = new();
    private readonly List<string> _output = [];
    private readonly List<string> _errors = [];

    public LateOutputTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        var port = DockerDaemonDouble.FreePort();
        _daemon = DockerDaemonDouble.Start(port, "1.47");
        _daemon.RunsContainers = true;
        _daemon.OnImageInspect = () => { };
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/yosys:latest");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.LogLevelSetting, "Errors Only");
    }

    public void Dispose()
    {
        _daemon.Dispose();
        _provider.Dispose();
        ContainerTelemetry.Shutdown();
        try
        {
            Directory.Delete(_telemetryDir, true);
        }
        catch (IOException) { /* best effort */ }
    }

    private async Task<bool> RunAsync()
    {
        using var strategy = new DockerExecutionStrategy(_provider) { HostFeedback = new RecordingRunFeedback() };
        return (await strategy.ExecuteAsync(new ToolCommand
        {
            Executable = "yosys",
            ToolName = "yosys",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = [new TestCommandArgument("-V")],
            OutputHandler = line => { _output.Add(line); return true; },
            ErrorHandler = line => { _errors.Add(line); return true; },
        }, TestContext.Current.CancellationToken)).success;
    }

    // The container has ended before its first line arrives; the last one comes 6 s later.
    [Fact]
    public async Task EveryLineArrives_AlsoLongAfterTheEndOfTheTool()
    {
        _daemon.OutputLines = ["one", "two", "three"];
        _daemon.OutputInterval = TimeSpan.FromSeconds(3);

        Assert.True(await RunAsync());

        Assert.Equal(["one", "two", "three"], _output);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task AnOutputThatDoesNotEnd_IsNamed()
    {
        _daemon.OutputLines = ["one"];
        _daemon.OutputStaysOpen = true;

        Assert.True(await RunAsync());

        Assert.Equal(["one"], _output);
        Assert.Contains("the last lines can be missing", Assert.Single(_errors), StringComparison.Ordinal);
    }

    // Something new arrives in every pause, so only the limit for the whole ends the wait.
    [Fact]
    public async Task AnOutputWithoutEnd_IsNotReadForever()
    {
        var never = new TaskCompletionSource();
        long received = 0;

        Assert.False(await ContainerRunner.OutputEndedAsync(never.Task, () => received++, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(100)));
        Assert.InRange(received, 2, 20);
    }
}
