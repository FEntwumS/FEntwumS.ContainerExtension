using ContainerExtension.Services.Docker;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The commands that the dashboard runs in OneWare's terminal go to the engine that the runs use, and a pull asks for
/// the platform that a run asks for.
/// </summary>
public sealed class TerminalCommandTests
{
    [Theory]
    [InlineData("auto", "")]
    [InlineData("linux/amd64", "--platform linux/amd64 ")]
    public async Task PullCommand_NamesTheEngineAndThePlatformOfTheRuns(string platform, string option)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var strategy = await StrategyAt($"http://127.0.0.1:{port}", platform);

        Assert.Equal($"docker --host tcp://127.0.0.1:{port} pull {option}hdlc/ghdl:yosys", strategy.PullCommand(CommandShell.Posix, "hdlc/ghdl:yosys"));
    }

    [Fact]
    public async Task RuntimeCommand_FollowsAChangedSocket()
    {
        using var provider = new E2ETestServiceProvider();
        var (port, otherPort) = (DockerDaemonDouble.FreePort(), DockerDaemonDouble.FreePort());
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureConnectedAsync(TestContext.Current.CancellationToken);
        Assert.Equal($"docker --host tcp://127.0.0.1:{port} info", strategy.RuntimeCommand(CommandShell.Posix, "info"));

        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{otherPort}");
        await strategy.EnsureConnectedAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"docker --host tcp://127.0.0.1:{otherPort} info", strategy.RuntimeCommand(CommandShell.Posix, "info"));
    }

    // The forms of an address that the docker command documents for --host.
    [Theory]
    [InlineData("unix:///var/run/docker.sock", "unix:///var/run/docker.sock")]
    [InlineData("unix:///Users/a b/run/docker.sock", "unix:///Users/a b/run/docker.sock")]
    [InlineData("npipe://./pipe/docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("tcp://192.168.1.5:2375", "tcp://192.168.1.5:2375")]
    [InlineData("http://localhost:2375", "tcp://localhost:2375")]
    [InlineData("http://[::1]:2375", "tcp://[::1]:2375")]
    public void HostOption_WritesTheAddressAsTheCommandTakesIt(string daemon, string expected)
    {
        Assert.Equal(expected, DockerConnectionFactory.HostOption(new Uri(daemon)));
    }

    private static async Task<DockerExecutionStrategy> StrategyAt(string address, string platform)
    {
        var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, address);
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PlatformSetting, platform);
        var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);
        return strategy;
    }
}
