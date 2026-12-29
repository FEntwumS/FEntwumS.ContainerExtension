using ContainerExtension.Services.Docker;
using Docker.DotNet;
using OneWare.Essentials.Services;
using Xunit;

namespace ContainerExtension.UnitTests;

// Constructing DockerExecutionStrategy triggers background telemetry init that touches the process-global
// sink, so this class shares the telemetry serialization collection.
[Collection("TelemetryTests")]
public sealed class StrategyInitializationTests
{
    [Fact]
    public async Task AdoptConnection_WhenArmingTheReaperThrows_LeavesTheStrategyOffline()
    {
        using var provider = new TestServiceProvider();
        // An unreachable socket lets the strategy's own initialization finish offline before the test adopts
        // a connection of its own.
        var settings = (MockSettingsService)provider.GetService(typeof(ISettingsService))!;
        settings.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, "unix:///invalid/offline/socket.sock");
        using var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);

        var daemonUri = new Uri("http://127.0.0.1:9");
        using var client = new DockerClientConfiguration(daemonUri).CreateClient();
        var connection = new DockerConnectionFactory.Connection("docker", daemonUri, client, null, null, null);

        var ex = Record.Exception(() => strategy.AdoptConnection(connection,
            _ => throw new InvalidOperationException("Registering the Ctrl-C handler failed.")));

        Assert.Null(ex);
        Assert.Null(strategy.Client);
    }

    // Tools run on this machine only where the user allows it, which is off by default.
    [Theory]
    [InlineData("", false, "No container engine was found.", "a tool that runs in a container fails")]
    [InlineData("orbstack", false, "The orbstack daemon does not answer.", "a tool that runs in a container fails")]
    [InlineData("", true, "No container engine was found.", "tools run on this machine")]
    public async Task UnreachableHint_SaysWhatIsMissingAndWhatBecomesOfARun(string runtime, bool allowNative, string missing, string consequence)
    {
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, "unix:///invalid/offline/socket.sock");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.AllowNativeFallbackSetting, allowNative);
        using var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);

        strategy.AdoptConnection(new DockerConnectionFactory.Connection(runtime, null, null, null, null, null), _ => true);

        Assert.StartsWith(missing, strategy.UnreachableHint, StringComparison.Ordinal);
        Assert.Contains(consequence, strategy.UnreachableHint, StringComparison.Ordinal);
    }
}
