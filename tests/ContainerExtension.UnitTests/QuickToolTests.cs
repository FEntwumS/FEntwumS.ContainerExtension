using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A tool that has ended before the run asks for its exit code, as happens over a slow link to the daemon. Uses the
/// shared telemetry log, so it runs in the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class QuickToolTests : IDisposable
{
    private readonly string _telemetryDir;

    public QuickToolTests()
    {
        _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_QuickTool", Guid.NewGuid().ToString("N"));
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        ContainerTelemetry.LogLevelChecker = () => "Verbose";
        ContainerTelemetry.TelemetryOptedOutChecker = () => false;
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
        catch { /* best-effort teardown */ }
    }

    // The history offers the image with its digest as a pinned reference, which only the registry of that image knows. An
    // image can have a digest of several repositories: one that was pulled, tagged anew and pushed, for example.
    [Theory]
    [InlineData("hdlc/ghdl:yosys", new[] { "hdlc/ghdl@sha256:1" }, "sha256:1", "hdlc/ghdl:yosys@sha256:1")]
    [InlineData("hdlc/ghdl:yosys", new[] { "mirror.example/ghdl@sha256:2", "hdlc/ghdl@sha256:1" }, "sha256:1", "hdlc/ghdl:yosys@sha256:1")]
    [InlineData("hdlc/ghdl:yosys", new[] { "docker.io/hdlc/ghdl@sha256:1" }, "sha256:1", "hdlc/ghdl:yosys@sha256:1")]
    [InlineData("busybox", new[] { "docker.io/library/busybox@sha256:1" }, "sha256:1", "busybox@sha256:1")]
    [InlineData("hdlc/ghdl:yosys@sha256:1", new[] { "hdlc/ghdl@sha256:1" }, "sha256:1", "hdlc/ghdl:yosys@sha256:1")]
    [InlineData("me/ghdl:mine", new[] { "hdlc/ghdl@sha256:1" }, "local:sha256:0", null)]
    [InlineData("me/ghdl:mine", new string[0], "local:sha256:0", null)]
    [InlineData("fentwums/oss-cad-suite:latest", new[] { "fentwums/oss-cad-suite@sha256:1" }, "sha256:1", null)]
    public async Task History_RecordsTheDigestOfTheImagesOwnRepositoryOrElseTheId(string image, string[] repoDigests, string recorded, string? pinned)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.RepoDigests = repoDigests;
        daemon.RunsContainers = true;
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, image);
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        await strategy.ExecuteAsync(new ToolCommand
        {
            Executable = "echo",
            ToolName = "echo",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = new List<ICommandArgument> { new E2ETestCommandArgument("done") }
        }, TestContext.Current.CancellationToken);

        var entry = ContainerTelemetry.GetRecentEntries(1)[0];
        Assert.Equal(recorded, entry.ImageDigest);
        Assert.Equal(pinned, ImagePull.PinnedReference(entry.Image, entry.ImageDigest));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToolThatEndsBeforeItsExitCodeIsAskedFor_Succeeds(bool autoRemove)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.RunsContainers = true;
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.AutoRemoveSetting, autoRemove);
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        var command = new ToolCommand
        {
            Executable = "echo",
            ToolName = "echo",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = new List<ICommandArgument> { new E2ETestCommandArgument("done") }
        };

        var (success, output) = await strategy.ExecuteAsync(command, TestContext.Current.CancellationToken);

        Assert.True(success, output);
        Assert.Contains("done", output, StringComparison.Ordinal);
        // With Auto-Remove on the container is gone once the run has ended; with it off the user keeps it.
        Assert.Equal(autoRemove ? 0 : 1, daemon.Containers.Count);
        Assert.Equal(autoRemove ? 0 : 1, daemon.AnonymousVolumes.Count);
        // The copied command removes its container as the run does.
        Assert.Equal(autoRemove, ContainerTelemetry.GetRecentEntries(1)[0].DockerRunCommand!.Contains(" --rm ", StringComparison.Ordinal));
    }
}
