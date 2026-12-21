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
        Assert.Equal(expected, ContainerRunner.PullReference(image));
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
