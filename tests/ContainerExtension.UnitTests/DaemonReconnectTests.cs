using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Coverage for building the daemon connection anew before a run, against a stand-in daemon on 127.0.0.1 that
/// starts only after the strategy did. The runs record their failures, so the class keeps telemetry in a folder of
/// its own and shares the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class DaemonReconnectTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_Reconnect", Guid.NewGuid().ToString("N"));

    public DaemonReconnectTests()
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

    [Fact]
    public async Task ExecuteAsync_DaemonStartedAfterTheStrategy_IsReachedWithItsApiVersion()
    {
        // Nothing answers while the strategy starts, so its connection falls back to a fixed API version.
        var port = DockerDaemonDouble.FreePort();
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);
        using var daemon = DockerDaemonDouble.Start(port, "1.47");

        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.Contains(daemon.Paths, path => path.StartsWith("/v1.47/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_AfterAStartWithoutConnection_BuildsItAnew()
    {
        // No client can be built for this address, so the strategy starts without a connection. Then the address is
        // set to one where a daemon answers.
        var port = DockerDaemonDouble.FreePort();
        using var provider = ProviderFor("ftp://127.0.0.1:1");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);
        Assert.Null(strategy.Client);
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        using var daemon = DockerDaemonDouble.Start(port, "1.47");

        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.Contains(daemon.Paths, path => path.StartsWith("/v1.47/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_DaemonAnsweredAtStart_KeepsTheConnection()
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);
        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        // Only the startup asked for the version; neither run built the connection anew.
        Assert.Single(daemon.Paths, path => path == "/version");
    }

    [Fact]
    public async Task ExecuteAsync_DaemonSocketChanged_ReachesTheOtherDaemon()
    {
        var (port, otherPort) = (DockerDaemonDouble.FreePort(), DockerDaemonDouble.FreePort());
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var other = DockerDaemonDouble.Start(otherPort, "1.46");
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);
        var before = daemon.Paths.Count;

        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{otherPort}");
        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);
        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.Equal(before, daemon.Paths.Count);
        Assert.Contains(other.Paths, path => path.StartsWith("/v1.46/images/", StringComparison.Ordinal));
        // The changed address was connected to once, not for every run.
        Assert.Single(other.Paths, path => path == "/version");
    }

    [Theory]
    [InlineData("http://127.0.0.1:1")] // nobody answers there
    [InlineData("ftp://127.0.0.1:1")]  // no client can be built for it
    public async Task ExecuteAsync_DaemonSocketChangedToADeadAddress_FailsInsteadOfUsingTheOldDaemon(string address)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.RunsContainers = true;
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        var (first, _) = await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);
        var before = daemon.Paths.Count;

        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, address);
        var (second, _) = await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(before, daemon.Paths.Count);
    }

    [Fact]
    public async Task ExecuteAsync_DaemonAnswersTheVersionWithAnError_KeepsTheConnection()
    {
        // A daemon that answers the version request with an error status answers all the same.
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47", versionStatus: "500 Internal Server Error");
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);
        await strategy.ExecuteAsync(EchoCommand(), TestContext.Current.CancellationToken);

        Assert.Single(daemon.Paths, path => path == "/version");
    }

    [Fact]
    public async Task PingAsync_DaemonStartedAfterTheStrategy_AnswersOverItsApiVersion()
    {
        // The dashboard and the startup check of the extension ask by a ping whether the daemon answers.
        var port = DockerDaemonDouble.FreePort();
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);
        using var daemon = DockerDaemonDouble.Start(port, "1.47");

        var alive = await strategy.PingAsync(TestContext.Current.CancellationToken);

        Assert.True(alive);
        Assert.Contains("/v1.47/_ping", daemon.Paths);
    }

    [Fact]
    public async Task PingAsync_RunningOutOfTimeWhileBuildingAnew_ReadsAsNoDaemon()
    {
        // A daemon that takes connections but never answers, as one that is still starting: building the connection
        // anew outlasts the ping, which must read as no daemon, as a ping that times out does, and not throw.
        var port = DockerDaemonDouble.FreePort();
        using var provider = ProviderFor($"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
        silent.Start();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromMilliseconds(500));

        var alive = await strategy.PingAsync(budget.Token);

        Assert.False(alive);
    }

    [Fact]
    public async Task PingAsync_WithoutConnection_ReadsAsNoDaemon()
    {
        using var provider = ProviderFor("ftp://127.0.0.1:1");
        using var strategy = new DockerExecutionStrategy(provider);
        await strategy.EnsureInitializedAsync(TestContext.Current.CancellationToken);

        var alive = await strategy.PingAsync(TestContext.Current.CancellationToken);

        Assert.False(alive);
    }

    private static E2ETestServiceProvider ProviderFor(string daemonSocket)
    {
        var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, daemonSocket);
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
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
