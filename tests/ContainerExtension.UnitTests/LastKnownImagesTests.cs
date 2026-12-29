using ContainerExtension.Services.Docker;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A list of images that the engine refuses is told apart from one it gave, since nothing may be removed on the word of
/// the former. The strategy records the refusal, so the class keeps telemetry in a folder of its own and shares the
/// telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class LastKnownImagesTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_LastKnownImages", Guid.NewGuid().ToString("N"));

    public LastKnownImagesTests()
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
    public async Task ListImagesAsync_RefusedByTheEngine_IsMarkedAsTheLastKnownList()
    {
        // The double serves no list of images.
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        var images = await strategy.ListImagesAsync(TestContext.Current.CancellationToken);

        Assert.Contains(daemon.Paths, path => path.Contains("/images/json", StringComparison.Ordinal));
        Assert.IsType<DockerImageManager.LastKnownImageCollection>(images);
        Assert.Empty(images);
    }
}
