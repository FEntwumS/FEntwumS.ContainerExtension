using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A command that is refused before its run starts fails with a reason the user sees, not only with one in the
/// return value, which OneWare Studio does not show.
/// </summary>
public sealed class RefusedCommandTests
{
    [Theory]
    [InlineData("iverilog", "-DCHECK=a&&b")]
    [InlineData("ghdl", "-gMSG=a;b")]
    [InlineData("yosys", "log a||b")]
    [InlineData("yosys;ls", "top.v")]
    [InlineData("yosys\u0001", "top.v")]
    public async Task ExecuteAsync_RefusedCommand_TellsTheHostWhy(string executable, string argument)
    {
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{DockerDaemonDouble.FreePort()}");
        var feedback = new RecordingRunFeedback();
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = feedback };
        var command = new ToolCommand
        {
            Executable = executable,
            ToolName = executable,
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = new List<ICommandArgument> { new E2ETestCommandArgument(argument) }
        };

        var (success, output) = await strategy.ExecuteAsync(command, TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.NotEmpty(output);
        Assert.Equal($"[Docker SDK Error] {output}", Assert.Single(feedback.Errors));
    }
}
