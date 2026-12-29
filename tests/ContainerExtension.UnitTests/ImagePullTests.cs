using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Which image the extension asks the daemon to pull, checked against a stand-in daemon on 127.0.0.1. The runs
/// record their failures, so the class keeps telemetry in a folder of its own and shares the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class ImagePullTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_ImagePull", Guid.NewGuid().ToString("N"));

    public ImagePullTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
    }

    public void Dispose()
    {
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
    [InlineData("verilator/verilator", "verilator/verilator:latest")]
    [InlineData("busybox", "busybox:latest")]
    [InlineData("localhost:5000/tools/yosys", "localhost:5000/tools/yosys:latest")]
    [InlineData("verilator/verilator:v5.040", "verilator/verilator:v5.040")]
    [InlineData("localhost:5000/tools/yosys:1", "localhost:5000/tools/yosys:1")]
    [InlineData("hdlc/ghdl@sha256:0123", "hdlc/ghdl@sha256:0123")]
    [InlineData("hdlc/ghdl:yosys@sha256:0123", "hdlc/ghdl:yosys@sha256:0123")]
    public void PullReference_NamesOneImage(string image, string expected)
    {
        Assert.Equal(expected, ImagePull.Reference(image));
    }

    [Fact]
    public async Task ExecuteAsync_ImageWithoutTag_PullsLatestAlone()
    {
        // A pull that names neither tag nor digest makes the daemon download every tag of the repository.
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var provider = ProviderFor(port, "if-not-present");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "verilator/verilator");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.EndsWith("fromImage=verilator/verilator:latest", Uri.UnescapeDataString(PullOf(daemon)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrePullImageAsync_ImageWithoutTag_PullsLatestAlone()
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var provider = ProviderFor(port, "if-not-present");
        using var strategy = new DockerExecutionStrategy(provider);

        // The stand-in daemon refuses the pull; only what it was asked for matters here.
        await Record.ExceptionAsync(() => strategy.PrePullImageAsync("verilator/verilator", TestContext.Current.CancellationToken));

        Assert.EndsWith("fromImage=verilator/verilator:latest", Uri.UnescapeDataString(PullOf(daemon)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("never", 0)]
    [InlineData("if-not-present", 1)]
    [InlineData("always", 1)]
    public async Task PrePullImageAsync_FollowsThePullPolicy(string pullPolicy, int pulls)
    {
        // The stand-in daemon has no image, so every policy but never has a reason to pull.
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var provider = ProviderFor(port, pullPolicy);
        using var strategy = new DockerExecutionStrategy(provider);

        var failure = await Record.ExceptionAsync(() => strategy.PrePullImageAsync("hdlc/ghdl:yosys", TestContext.Current.CancellationToken));

        Assert.Equal(pulls, daemon.Paths.Count(path => path.Contains("/images/create", StringComparison.Ordinal)));
        // The stand-in daemon refuses a pull, so only a start that pulls nothing ends without a failure.
        Assert.Equal(pulls == 0, failure is null);
    }

    // A registry refuses a pull in one of two ways, seen from here: with an error status, or in a line of an answer
    // whose status is 200.
    private const string Reason = "no matching manifest for linux/amd64 in the manifest list entries";

    private static (string Status, string Body) Refusal(bool inTheAnswer) => inTheAnswer
        ? ("200 OK", $"{{\"status\":\"Pulling from hdlc/ghdl\"}}\n{{\"errorDetail\":{{\"message\":\"{Reason}\"}},\"error\":\"{Reason}\"}}\n")
        : ("404 Not Found", $"{{\"message\":\"{Reason}\"}}");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_PullRefusedForThePlatform_IsTriedWithoutItAndTheHostToldWhy(bool inTheAnswer)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.OnImagePull = path => path.Contains("platform=", StringComparison.Ordinal) ? Refusal(inTheAnswer) : ("200 OK", "{\"status\":\"Pull complete\"}\n");
        using var provider = ProviderFor(port, "always");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/ghdl:yosys");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PlatformSetting, "linux/amd64");
        var feedback = new RecordingRunFeedback();
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = feedback };

        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        var pulls = daemon.Paths.Where(path => path.Contains("/images/create", StringComparison.Ordinal)).ToList();
        Assert.Equal([true, false], pulls.Select(path => path.Contains("platform=", StringComparison.Ordinal)));
        Assert.Single(feedback.Errors, line => line.Contains("linux/amd64", StringComparison.Ordinal) && line.Contains(Reason, StringComparison.Ordinal));
    }

    // A mirror can be configured with a login in its address, which the engine then repeats in its message. The run goes
    // on with a local image and fails without one; the line of either shows the address without the login.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_LoginInTheReasonOfAPull_IsMasked(bool imageIsHere)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = imageIsHere ? () => { } : null;
        daemon.OnImagePull = _ => ("500 Internal Server Error", "{\"message\":\"Get https://name:password@mirror.example/v2/: EOF\"}");
        daemon.RunsContainers = true;
        using var provider = ProviderFor(port, "always");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/ghdl:yosys");
        var feedback = new RecordingRunFeedback();
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = feedback };

        var (success, _) = await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(imageIsHere, success);
        Assert.Contains(feedback.Errors, line => line.Contains("https://***:***@mirror.example", StringComparison.Ordinal));
        Assert.DoesNotContain(feedback.Errors, line => line.Contains("password", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_RefreshRefused_RunsTheLocalImageAndSaysSo(bool inTheAnswer)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.OnImagePull = _ => Refusal(inTheAnswer);
        daemon.RunsContainers = true;
        using var provider = ProviderFor(port, "always");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/ghdl:yosys");
        var feedback = new RecordingRunFeedback();
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = feedback };

        var (success, output) = await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.True(success, output);
        var line = Assert.Single(feedback.Errors);
        Assert.Contains(Reason, line, StringComparison.Ordinal);
        Assert.Contains("'hdlc/ghdl:yosys'", line, StringComparison.Ordinal);
        Assert.Contains("local image", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_PullRefusedWithoutALocalImage_FailsWithTheReason(bool inTheAnswer)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImagePull = _ => Refusal(inTheAnswer);
        using var provider = ProviderFor(port, "if-not-present");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/ghdl:yosys");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        var (success, output) = await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.Contains(Reason, output, StringComparison.Ordinal);
    }

    private static string PullOf(DockerDaemonDouble daemon) =>
        Assert.Single(daemon.Paths, path => path.Contains("/images/create", StringComparison.Ordinal));

    private static E2ETestServiceProvider ProviderFor(int port, string pullPolicy)
    {
        var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, pullPolicy);
        return provider;
    }

    private static ToolCommand EchoCommand() => new()
    {
        Executable = "echo",
        ToolName = "echo",
        WorkingDirectory = Path.GetTempPath(),
        CommandArguments = new List<ICommandArgument> { new E2ETestCommandArgument("unreached") }
    };
}
