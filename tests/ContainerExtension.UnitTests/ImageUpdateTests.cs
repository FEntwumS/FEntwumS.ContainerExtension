using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Update Tool Images renews the images that the tools run in, each for the platform it has, and leaves every other
/// image of the machine alone. Checked against a stand-in daemon on 127.0.0.1; a failed update records an error, so the
/// class keeps telemetry in a folder of its own and shares the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class ImageUpdateTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_ImageUpdate", Guid.NewGuid().ToString("N"));
    private readonly DockerDaemonDouble _daemon;
    private readonly TestServiceProvider _provider;
    private readonly ISettingsService _settings;

    public ImageUpdateTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        var port = DockerDaemonDouble.FreePort();
        _daemon = DockerDaemonDouble.Start(port, "1.47");
        _daemon.OnImagePull = _ => ("200 OK", "{\"status\":\"Pull complete\"}\n");
        var tools = new StrategyConfigurationToolService()
            .WithConfiguration("verilator", ContainerExtensionModule.StrategyConfigurationImageKey, "verilator/verilator")
            .WithConfiguration("broken", ContainerExtensionModule.StrategyConfigurationImageKey, "not a reference");
        foreach (var key in new[] { "ghdl", "yosys", "verilator", "broken" })
        {
            tools.Tools.Add(new ToolContext(key, key, key));
        }
        _provider = new TestServiceProvider { ToolService = tools };
        _settings = (ISettingsService)_provider.GetService(typeof(ISettingsService))!;
        _settings.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        _settings.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "fentwums/oss-cad-suite:latest");
        _settings.SetSettingValue(ContainerExtensionModule.PerToolImagePrefix + "ghdl", "hdlc/ghdl:yosys");
        // The platform of the setting is the one for a new pull; an image that is here keeps its own.
        _settings.SetSettingValue(ContainerExtensionModule.PlatformSetting, "linux/arm64");

        _daemon.Images["fentwums/oss-cad-suite:latest"] = "linux/amd64";
        _daemon.Images["hdlc/ghdl:yosys"] = "linux/amd64";
        _daemon.Images["verilator/verilator:latest"] = "linux/arm64/v8";
        _daemon.Images["postgres:16"] = "linux/arm64/v8";
    }

    public void Dispose()
    {
        _daemon.Dispose();
        _provider.Dispose();
        ContainerTelemetry.Shutdown();
        if (Directory.Exists(_telemetryDir))
        {
            Directory.Delete(_telemetryDir, true);
        }
    }

    [Fact]
    public async Task Update_PullsTheImagesOfTheToolsEachForItsOwnPlatform()
    {
        using var strategy = new DockerExecutionStrategy(_provider);

        var images = await strategy.FindUpdatableImagesAsync(TestContext.Current.CancellationToken);

        Assert.Equal([("hdlc/ghdl:yosys", "linux/amd64"), ("verilator/verilator:latest", "linux/arm64/v8")], images.Order());
        // Finding them pulls nothing, so the user can still say no to the list.
        Assert.Empty(Pulls());

        var (pulled, failed) = await strategy.UpdateImagesAsync(images, null, TestContext.Current.CancellationToken);

        Assert.Equal((2, 0), (pulled, failed.Count));
        Assert.Equal(["hdlc/ghdl:yosys for linux/amd64", "verilator/verilator:latest for linux/arm64/v8"], Pulls());
    }

    [Fact]
    public async Task Find_LeavesOutWhatNoPullCanRenew()
    {
        // Not on this machine, and a digest that always names the same image.
        _settings.SetSettingValue(ContainerExtensionModule.PerToolImagePrefix + "ghdl", "hdlc/ghdl:missing");
        _settings.SetSettingValue(ContainerExtensionModule.PerToolImagePrefix + "verilator", "hdlc/ghdl@sha256:0123");
        _daemon.Images["hdlc/ghdl@sha256:0123"] = "linux/amd64";
        using var strategy = new DockerExecutionStrategy(_provider);

        Assert.Empty(await strategy.FindUpdatableImagesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Update_NamesTheImageWhosePullTheRegistryRefuses()
    {
        _daemon.OnImagePull = path => path.Contains("ghdl", StringComparison.Ordinal)
            ? ("200 OK", "{\"error\":\"toomanyrequests\"}\n")
            : ("200 OK", "{\"status\":\"Pull complete\"}\n");
        using var strategy = new DockerExecutionStrategy(_provider);
        var images = await strategy.FindUpdatableImagesAsync(TestContext.Current.CancellationToken);

        var (pulled, failed) = await strategy.UpdateImagesAsync(images, null, TestContext.Current.CancellationToken);

        Assert.Equal(1, pulled);
        Assert.Equal("hdlc/ghdl:yosys", Assert.Single(failed));
        // Its own platform or none at all: another one would change what the tools run in.
        Assert.Single(Pulls(), pull => pull.StartsWith("hdlc/ghdl", StringComparison.Ordinal));
    }

    private List<string> Pulls() => _daemon.Paths
        .Where(path => path.Contains("/images/create?", StringComparison.Ordinal))
        .Select(path => path[(path.IndexOf('?', StringComparison.Ordinal) + 1)..].Split('&')
            .Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]), StringComparer.Ordinal))
        .Select(query => $"{query["fromImage"]} for {query.GetValueOrDefault("platform", "any")}")
        .Order(StringComparer.Ordinal).ToList();
}
