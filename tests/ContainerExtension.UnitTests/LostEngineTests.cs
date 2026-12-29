using Avalonia.Media;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What a run reports when the container engine stops answering or ends meanwhile, checked against a stand-in daemon on
/// 127.0.0.1, and that only the user, the Execution Timeout and the end of the host count as a cancellation. The runs
/// record their failures, so the class keeps telemetry in a folder of its own and shares the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class LostEngineTests : IDisposable
{
    private const string NoAnswer = "The container engine did not answer in time.";
    private const string Stopped = "The container engine stopped while the tool ran";
    private const string NoExitCode = "The answer of the container engine ended before it said how the tool ended.";

    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_LostEngine", Guid.NewGuid().ToString("N"));
    private readonly RecordingRunFeedback _feedback = new();
    private readonly DockerDaemonDouble _daemon;
    private readonly E2ETestServiceProvider _provider = new();
    // Holds an answer back until the test ends, which is far longer than a client waits here.
    private readonly ManualResetEventSlim _testEnded = new();

    public LostEngineTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        var port = DockerDaemonDouble.FreePort();
        _daemon = DockerDaemonDouble.Start(port, "1.47");
        _daemon.RunsContainers = true;
        _daemon.OnImageInspect = () => { };
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/yosys:latest");
    }

    public void Dispose()
    {
        _testEnded.Set();
        _daemon.Dispose();
        _provider.Dispose();
        _testEnded.Dispose();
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

    [Fact]
    public async Task ImageInspectionWithoutAnswer_IsNoCancellation()
    {
        _daemon.OnImageInspect = HoldBack;
        using var strategy = await ConnectedStrategyAsync();

        var (success, output) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        AssertFailedWith(NoAnswer, success, output);
    }

    [Fact]
    public async Task ContainerCreationWithoutAnswer_IsNoCancellation()
    {
        _daemon.OnContainerCreate = _ => HoldBack();
        using var strategy = await ConnectedStrategyAsync();

        var (success, output) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        AssertFailedWith(NoAnswer, success, output);
    }

    [Fact]
    public async Task WaitAnswerThatEndsEmpty_SaysThatTheEngineStopped()
    {
        _daemon.OnContainerWait = _daemon.RefuseConnections;
        _daemon.WaitAnswer = "";
        using var strategy = await ConnectedStrategyAsync();

        var (success, output) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        AssertFailedWith(Stopped, success, output);
    }

    // An engine that was started again meanwhile, or a connection through a tunnel that broke.
    [Fact]
    public async Task WaitAnswerThatEndsEmptyWhileTheEngineAnswers_DoesNotAskToStartTheEngine()
    {
        _daemon.WaitAnswer = "";
        using var strategy = await ConnectedStrategyAsync();

        var (success, output) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        AssertFailedWith(NoExitCode, success, output);
        Assert.DoesNotContain(Stopped, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectionThatBreaksWithTheEngine_SaysThatTheEngineStopped()
    {
        _daemon.OnContainerWait = _daemon.Stop;
        using var strategy = await ConnectedStrategyAsync();

        var (success, output) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        AssertFailedWith(Stopped, success, output);
    }

    [Fact]
    public async Task ConnectionThatBreaksWhileTheEngineAnswers_DoesNotSayThatItStopped()
    {
        _daemon.OnContainerWait = () => throw new IOException("The connection breaks.");
        using var strategy = await ConnectedStrategyAsync();

        var (success, _) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        Assert.False(success);
        var error = Assert.Single(_feedback.Errors);
        Assert.DoesNotContain(Stopped, error, StringComparison.Ordinal);
        Assert.DoesNotContain(_feedback.Notices, notice => notice.Line.EndsWith("cancelled!", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancellationByTheUser_StaysACancellationWithoutAnErrorLine()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _daemon.OnImageInspect = () =>
        {
            asked.SetResult();
            HoldBack();
        };
        using var strategy = await ConnectedStrategyAsync();

        var run = strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);
        await asked.Task;
        (await _feedback.FirstStatus).CancelFromStatusBar();
        var (success, output) = await run;

        Assert.False(success);
        Assert.Equal("Cancelled", output);
        Assert.Empty(_feedback.Errors);
        AssertReportedAsCancelled();
    }

    [Fact]
    public async Task ExecutionTimeout_StaysATimeout()
    {
        // In minutes, so a second; the request itself is given up only after three.
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.TimeoutSetting, 1.0 / 60);
        _daemon.OnContainerCreate = _ => HoldBack();
        using var strategy = await ConnectedStrategyAsync();

        var (success, output) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.Equal("Cancelled", output);
        Assert.StartsWith("[Docker SDK] Execution timed out after ", Assert.Single(_feedback.Errors), StringComparison.Ordinal);
        AssertReportedAsCancelled();
    }

    [Fact]
    public async Task EndOfTheHost_StaysACancellationWithoutAnErrorLine()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _daemon.OnContainerCreate = _ =>
        {
            asked.SetResult();
            HoldBack();
        };
        var strategy = await ConnectedStrategyAsync();

        var run = strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);
        await asked.Task;
        strategy.Dispose();
        var (success, output) = await run;

        Assert.False(success);
        Assert.Equal("Cancelled", output);
        Assert.Empty(_feedback.Errors);
        AssertReportedAsCancelled();
    }

    [Fact]
    public async Task RunThatEndsWell_AsksForTheEngineOnlyBeforeItStarts()
    {
        using var strategy = await ConnectedStrategyAsync();

        var (success, _) = await strategy.ExecuteAsync(YosysCommand(), TestContext.Current.CancellationToken);

        Assert.True(success);
        Assert.Empty(_feedback.Errors);
        Assert.Single(_daemon.Paths, path => path.EndsWith("/_ping", StringComparison.Ordinal));
    }

    private void HoldBack() => _testEnded.Wait(TestContext.Current.CancellationToken);

    private async Task<DockerExecutionStrategy> ConnectedStrategyAsync()
    {
        var strategy = new DockerExecutionStrategy(_provider) { HostFeedback = _feedback };
        await strategy.EnsureConnectedAsync(TestContext.Current.CancellationToken);
        // The client gives up on a request after 100 s; the tests do not wait that long.
        strategy.Client.DefaultTimeout = TimeSpan.FromSeconds(3);
        return strategy;
    }

    private void AssertFailedWith(string expected, bool success, string output)
    {
        Assert.False(success);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Contains(expected, Assert.Single(_feedback.Errors), StringComparison.Ordinal);
        Assert.DoesNotContain(_feedback.Notices, notice => notice.Line.EndsWith("cancelled!", StringComparison.Ordinal));
    }

    private void AssertReportedAsCancelled() =>
        Assert.Single(_feedback.Notices, notice => notice.Line.EndsWith("yosys cancelled!", StringComparison.Ordinal) && notice.Color == Colors.DarkOrange);

    private static ToolCommand YosysCommand() => new()
    {
        Executable = "yosys",
        ToolName = "yosys",
        WorkingDirectory = Path.GetTempPath(),
        CommandArguments = [new TestCommandArgument("-V")]
    };
}
