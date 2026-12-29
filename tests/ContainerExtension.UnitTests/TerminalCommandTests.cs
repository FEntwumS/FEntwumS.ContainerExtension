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

        Assert.Equal($"docker --host tcp://127.0.0.1:{port} pull {option}hdlc/ghdl:yosys", await CommandOf(strategy, strategy.PullArguments("hdlc/ghdl:yosys")));
    }

    // Whether or not an engine answers at the new address: the old one is never the one to prune.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RuntimeCommand_FollowsAChangedSocketAtOnce(bool answers)
    {
        using var provider = new E2ETestServiceProvider();
        var (port, otherPort) = (DockerDaemonDouble.FreePort(), DockerDaemonDouble.FreePort());
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider);
        using var other = answers ? DockerDaemonDouble.Start(otherPort, "1.47") : null;
        Assert.Equal($"docker --host tcp://127.0.0.1:{port} info", await CommandOf(strategy, "info"));

        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{otherPort}");

        Assert.Equal($"docker --host tcp://127.0.0.1:{otherPort} system prune -f", await CommandOf(strategy, "system", "prune", "-f"));
    }

    // The forms of an address that the docker command documents for --host; an SSH address is left to the command.
    [Theory]
    [InlineData("unix:///var/run/docker.sock", "--host unix:///var/run/docker.sock")]
    [InlineData("unix:///Users/a b/run/docker.sock", "--host unix:///Users/a b/run/docker.sock")]
    [InlineData("npipe://./pipe/docker_engine", "--host npipe:////./pipe/docker_engine")]
    [InlineData("tcp://192.168.1.5:2375", "--host tcp://192.168.1.5:2375")]
    [InlineData("http://localhost:2375", "--host tcp://localhost:2375")]
    [InlineData("http://[::1]:2375", "--host tcp://[::1]:2375")]
    [InlineData("https://build:2376", "--host tcp://build:2376")]
    [InlineData("ssh://user@build", "")]
    [InlineData("ssh://user@build:2222", "")]
    public void EngineOption_WritesTheAddressAsDockerTakesIt(string daemon, string expected)
    {
        Assert.Equal(expected, string.Join(' ', DockerConnectionFactory.EngineOption("docker", new Uri(daemon))));
    }

    // Podman takes --url in every version and --host only since 4.2, and it knows unix, tcp and ssh addresses alone.
    [Theory]
    [InlineData("podman", "unix:///run/user/1000/podman/podman.sock", "--url unix:///run/user/1000/podman/podman.sock")]
    [InlineData("/usr/bin/podman", "http://localhost:2375", "--url tcp://localhost:2375")]
    [InlineData("/opt/podman/bin/podman-remote", "unix:///run/podman/podman.sock", "--url unix:///run/podman/podman.sock")]
    [InlineData(@"C:\Program Files\RedHat\Podman\podman.exe", "npipe://./pipe/podman-machine-default", "")]
    [InlineData("/opt/podman/docker", "unix:///run/podman/podman.sock", "--host unix:///run/podman/podman.sock")]
    public void EngineOption_WritesTheAddressAsPodmanTakesIt(string runtime, string daemon, string expected)
    {
        Assert.Equal(expected, string.Join(' ', DockerConnectionFactory.EngineOption(runtime, new Uri(daemon))));
    }

    [Fact]
    public async Task RuntimeCommand_NamesTheEngineAsTheConfiguredRuntimeTakesIt()
    {
        using var provider = new E2ETestServiceProvider();
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DockerRuntimePathSetting, "/usr/bin/podman");
        using var strategy = new DockerExecutionStrategy(provider);

        Assert.Equal($"/usr/bin/podman --url tcp://127.0.0.1:{port} info", await CommandOf(strategy, "info"));
    }

    private static Task<string> CommandOf(DockerExecutionStrategy strategy, params string[] arguments) =>
        strategy.RuntimeCommandAsync(CommandShell.Posix, arguments, TestContext.Current.CancellationToken);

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
