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
