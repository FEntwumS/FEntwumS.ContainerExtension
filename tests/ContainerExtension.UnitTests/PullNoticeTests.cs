using Avalonia.Media;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What a run says about the pull of an image that is not on this machine yet, checked against a stand-in daemon on
/// 127.0.0.1. The runs record their failures, so the class keeps telemetry in a folder of its own and shares the
/// telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class PullNoticeTests : IDisposable
{
    private const string Image = "hdlc/yosys:latest";

    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_PullNotice", Guid.NewGuid().ToString("N"));
    private readonly string _workDir = Directory.CreateTempSubdirectory("pull-notice-").FullName;
    private readonly RecordingRunFeedback _feedback = new();
    private readonly DockerDaemonDouble _daemon;
    private readonly E2ETestServiceProvider _provider = new();
    // Holds an answer back until the test ends.
    private readonly ManualResetEventSlim _testEnded = new();

    public PullNoticeTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        var port = DockerDaemonDouble.FreePort();
        _daemon = DockerDaemonDouble.Start(port, "1.47");
        _daemon.RunsContainers = true;
        AnswerPull(() => { });
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, Image);
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.LogLevelSetting, "Errors Only");
    }

    private string Starts => $"[{Path.GetFileName(_workDir)}]: yosys waits for the pull of '{Image}', which is not on this machine yet";

    private string Ended => $"[{Path.GetFileName(_workDir)}]: yosys starts, the pull of '{Image}' has ended";

    private IEnumerable<string> PullNotices => _feedback.Notices.Select(notice => notice.Line).Where(line => line.Contains(Image, StringComparison.Ordinal));

    public void Dispose()
    {
        _testEnded.Set();
        _daemon.Dispose();
        _provider.Dispose();
        _testEnded.Dispose();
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

    [Theory]
    [InlineData("Off")]
    [InlineData("Errors Only")]
    [InlineData("Info")]
    [InlineData("Verbose")]
    public async Task PullOfAMissingImage_IsAnnouncedAtEveryLogLevel(string logLevel)
    {
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.LogLevelSetting, logLevel);
        string[] duringThePull = [];
        AnswerPull(() => duringThePull = [.. PullNotices]);

        var (success, output) = await RunAsync(YosysCommand());

        Assert.True(success);
        Assert.Equal([Starts], duringThePull);
        Assert.Equal([Starts, Ended], PullNotices);
        Assert.All(_feedback.Notices.Where(notice => notice.Line.Contains(Image, StringComparison.Ordinal)), notice => Assert.Equal(Colors.CornflowerBlue, notice.Color));
        Assert.Equal("done\n", output);
    }

    [Fact]
    public async Task PullOfAMissingImage_AddsNothingToTheOutputOfTheTool()
    {
        var lines = new List<string>();

        await RunAsync(YosysCommand(lines));

        Assert.Equal(["done"], lines);
        Assert.Equal([Starts, Ended], PullNotices);
    }

    [Theory]
    [InlineData("always", 1)]
    [InlineData("if-not-present", 0)]
    public async Task ImageOnThisMachine_IsNotAnnounced(string pullPolicy, int pulls)
    {
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, pullPolicy);
        _daemon.OnImageInspect = () => { };

        var (success, _) = await RunAsync(YosysCommand());

        Assert.True(success);
        Assert.Equal(pulls, _daemon.Paths.Count(path => path.Contains("/images/create", StringComparison.Ordinal)));
        Assert.Empty(PullNotices);
    }

    [Fact]
    public async Task BackgroundRun_StaysSilent()
    {
        using var strategy = new DockerExecutionStrategy(_provider) { HostFeedback = _feedback };

        var run = strategy.StartProcess(YosysCommand([]));
        while (strategy.IsProcessRunning(run))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Contains(_daemon.Paths, path => path.Contains("/images/create", StringComparison.Ordinal));
        Assert.Contains(_daemon.Paths, path => path.Contains("/containers/create", StringComparison.Ordinal));
        Assert.Empty(_feedback.Notices);
    }

    [Fact]
    public async Task PullThatFails_IsNotReportedAsEnded()
    {
        AnswerPull(() => throw new IOException("The pull breaks off."));

        var (success, _) = await RunAsync(YosysCommand());

        Assert.False(success);
        Assert.Equal([Starts], PullNotices);
        Assert.Single(_feedback.Errors);
    }

    // The policy "always" pulls an image that is here as well, without a notice.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecutionTimeoutDuringThePull_NamesThePull(bool imageIsHere)
    {
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "always");
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.TimeoutSetting, 1.0 / 60);
        _daemon.OnImageInspect = imageIsHere ? () => { } : null;
        AnswerPull(HoldBack);

        var (success, _) = await RunAsync(YosysCommand());

        Assert.False(success);
        var error = Assert.Single(_feedback.Errors);
        Assert.StartsWith("[Docker SDK] Execution timed out after ", error, StringComparison.Ordinal);
        Assert.Contains($"during the pull of '{Image}'", error, StringComparison.Ordinal);
        Assert.Equal(imageIsHere ? [] : [Starts], PullNotices);
    }

    [Fact]
    public async Task ExecutionTimeoutAfterThePull_DoesNotNameThePull()
    {
        _provider.SettingsService.SetSettingValue(ContainerExtensionModule.TimeoutSetting, 3.0 / 60);
        _daemon.OnContainerCreate = _ => HoldBack();

        await RunAsync(YosysCommand());

        Assert.DoesNotContain("pull", Assert.Single(_feedback.Errors), StringComparison.Ordinal);
        Assert.Equal([Starts, Ended], PullNotices);
    }

    // Lets every pull succeed after the action, and the image is on this machine from then on.
    private void AnswerPull(Action beforeTheAnswer) => _daemon.OnImagePull = _ =>
    {
        beforeTheAnswer();
        _daemon.OnImageInspect ??= () => { };
        return ("200 OK", "{\"status\":\"Download complete\"}\n");
    };

    private void HoldBack() => _testEnded.Wait(TestContext.Current.CancellationToken);

    private async Task<(bool Success, string Output)> RunAsync(ToolCommand command)
    {
        using var strategy = new DockerExecutionStrategy(_provider) { HostFeedback = _feedback };
        return await strategy.ExecuteAsync(command, TestContext.Current.CancellationToken);
    }

    private ToolCommand YosysCommand(List<string>? lines = null) => new()
    {
        Executable = "yosys",
        ToolName = "yosys",
        WorkingDirectory = _workDir,
        CommandArguments = [new TestCommandArgument("-V")],
        OutputHandler = lines == null ? null : line =>
        {
            lines.Add(line);
            return true;
        }
    };
}
