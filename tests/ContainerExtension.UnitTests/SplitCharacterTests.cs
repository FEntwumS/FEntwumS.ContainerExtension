using System.Text;
using ContainerExtension.Services.Docker;
using Docker.DotNet;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The engine sends the two streams of a tool over one connection, in frames that can end inside a character of more than
/// one byte. Releases 1.0.0 to 1.0.3 decoded both streams as one, so when a frame of the other stream came before the rest
/// of the character, the character arrived broken or as another one, and the run still counted as successful.
/// </summary>
[Collection("TelemetryTests")]
public sealed class SplitCharacterTests : IDisposable
{
    // U+00B5 is C2 B5 and U+00F6 is C3 B6. Their first bytes differ, so one decoder for both streams breaks both lines.
    private const string Output = "Simulated 5 \u00B5s";
    private const string Error = "Warning: gr\u00F6\u00DFe.v:3: unused wire";

    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_SplitCharacter", Guid.NewGuid().ToString("N"));
    private readonly int _port = DockerDaemonDouble.FreePort();
    private readonly DockerDaemonDouble _daemon;

    public SplitCharacterTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        _daemon = DockerDaemonDouble.Start(_port, "1.47");
        _daemon.RunsContainers = true;
        _daemon.OnImageInspect = () => { };
        var (output, outputEnd) = Cut(Output);
        var (error, errorEnd) = Cut(Error);
        _daemon.OutputFrames = [(1, output), (2, error), (1, outputEnd), (2, errorEnd)];
    }

    public void Dispose()
    {
        _daemon.Dispose();
        ContainerTelemetry.Shutdown();
        try
        {
            Directory.Delete(_telemetryDir, true);
        }
        catch (IOException) { /* best effort */ }
    }

    // The bytes of a line in two parts, cut behind the first byte of its first character that has more than one.
    private static (byte[] Start, byte[] End) Cut(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        var cut = Array.FindIndex(bytes, value => value >= 0x80) + 1;
        return (bytes[..cut], bytes[cut..]);
    }

    [Fact]
    public async Task ARun_DeliversTheCharactersOfBothStreams()
    {
        var output = new List<string>();
        var errors = new List<string>();
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{_port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "hdlc/iverilog:latest");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.LogLevelSetting, "Errors Only");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        var (success, _) = await strategy.ExecuteAsync(new ToolCommand
        {
            Executable = "vvp",
            ToolName = "vvp",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = [],
            OutputHandler = line => { output.Add(line); return true; },
            ErrorHandler = line => { errors.Add(line); return true; },
        }, TestContext.Current.CancellationToken);

        Assert.True(success);
        Assert.Equal([Output], output);
        Assert.Equal([Error], errors);
    }

    // Up to release 1.2.10, the log window also joined the pieces of the two streams into one line.
    [Fact]
    public async Task TheLogWindow_ShowsTheCharactersOfBothStreams()
    {
        using var configuration = new DockerClientConfiguration(new Uri($"tcp://127.0.0.1:{_port}"));
        using var client = configuration.CreateClient();
        using var manager = new DockerContainerManager(client);

        var lines = new List<string>();
        await foreach (var line in manager.StreamContainerLogsAsync("c0ffee", TestContext.Current.CancellationToken))
        {
            lines.Add(line);
        }

        Assert.Equal([Output, Error], lines);
    }
}
