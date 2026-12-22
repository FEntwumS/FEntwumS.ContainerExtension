using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The masked <c>docker run</c> command goes to the telemetry log, and the dashboard finds the exact one for a
/// run of this session through it. Both come from <see cref="DockerRunCommandFormatter"/>, so the quoted form
/// has to keep the pair together and keep the environment values out of the log.
/// </summary>
[Collection("TelemetryTests")]
public sealed class DockerRunCommandTelemetryTests : IDisposable
{
    private readonly string _telemetryDir;

    public DockerRunCommandTelemetryTests()
    {
        _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_RunCommand", Guid.NewGuid().ToString("N"));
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
    [InlineData(false)]
    [InlineData(true)]
    public void LoggedRun_KeepsTheValuesOutOfTheLog_AndLeadsBackToTheExactCommand(bool powerShell)
    {
        var shell = powerShell ? CommandShell.PowerShell : CommandShell.Posix;
        ContainerTelemetry.ClearEntries();
        var p = new CreateContainerParameters
        {
            Image = "img:latest",
            Name = $"containerextension-ghdl-{Guid.NewGuid():N}",
            Env = new List<string> { "LICENSE_FILE=it's $HOME/secret value" },
            Labels = new Dictionary<string, string>(StringComparer.Ordinal) { ["team"] = "fpga" },
            Cmd = new List<string> { "ghdl", "-a", "$HOME_FILE.v" },
        };
        var masked = DockerRunCommandFormatter.Reconstruct(p, "docker", shell: shell);
        var exact = DockerRunCommandFormatter.Reconstruct(p, "docker", maskEnvValues: false, shell: shell);

        ContainerTelemetry.LogExecution("img:latest", "ghdl", 1.0, exitCode: 1, dockerRunCommand: masked, rawDockerRunCommand: exact);

        var entry = Assert.Single(ContainerTelemetry.GetRecentEntries(10));
        Assert.NotNull(entry.DockerRunCommand);
        Assert.DoesNotContain("secret value", entry.DockerRunCommand, StringComparison.Ordinal);
        Assert.Contains("--label team=fpga", entry.DockerRunCommand, StringComparison.Ordinal);
        Assert.Equal(exact, ContainerTelemetry.TryGetRawCommand(entry.DockerRunCommand));
        ContainerTelemetry.ClearEntries();
    }

    [Fact]
    public async Task RunsAtTheSameTime_EachLeadBackToTheirOwnCommand()
    {
        // The stand-in daemon refuses to create a container, but only once both runs have asked for one: both have
        // put their command together by then, and neither has written its history entry.
        var port = DockerDaemonDouble.FreePort();
        using var bothAsked = new CountdownEvent(2);
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.OnContainerCreate = _ =>
        {
            bothAsked.Signal();
            bothAsked.Wait(TimeSpan.FromSeconds(10));
        };
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        await Task.WhenAll(
            strategy.ExecuteAsync(CommandOf("first"), TestContext.Current.CancellationToken),
            strategy.ExecuteAsync(CommandOf("second"), TestContext.Current.CancellationToken));

        Assert.True(bothAsked.IsSet);
        var entries = ContainerTelemetry.GetRecentEntries(10);
        Assert.Equal(2, entries.Count);
        foreach (var entry in entries)
        {
            var run = entry.DockerRunCommand!.Contains("first", StringComparison.Ordinal) ? "first" : "second";
            Assert.Contains($"WHO=value-of-{run}", ContainerTelemetry.TryGetRawCommand(entry.DockerRunCommand), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RuntimePathRefusedForACommand_CostsTheRunItsCommandAlone()
    {
        // The setting accepts any file, but the path is refused in a command for a shell. A run does not use it, so the
        // container is asked for all the same; the stand-in daemon then refuses to create it.
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        await strategy.ExecuteAsync(CommandOf("before"), TestContext.Current.CancellationToken);
        Assert.NotNull(strategy.LastRawDockerRunCommand);
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DockerRuntimePathSetting, "/opt/it's here/docker");

        var (_, output) = await strategy.ExecuteAsync(CommandOf("after"), TestContext.Current.CancellationToken);

        Assert.DoesNotContain("runtime path", output, StringComparison.Ordinal);
        Assert.Equal(2, daemon.Paths.Count(path => path.Contains("/containers/create", StringComparison.Ordinal)));
        Assert.Null(ContainerTelemetry.GetRecentEntries(1)[0].DockerRunCommand);
        // The command of the run before is not offered as that of the latest one.
        Assert.Null(strategy.LastRawDockerRunCommand);
    }

    private static ToolCommand CommandOf(string run) => new()
    {
        Executable = "echo",
        ToolName = "echo",
        WorkingDirectory = Path.GetTempPath(),
        EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal) { ["WHO"] = $"value-of-{run}" },
        CommandArguments = new List<ICommandArgument> { new E2ETestCommandArgument(run) }
    };
}
