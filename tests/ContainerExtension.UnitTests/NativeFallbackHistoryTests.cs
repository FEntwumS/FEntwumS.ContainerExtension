using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A run of the native fallback is recorded in the execution history whatever its end, as a container run is:
/// a cancelled run as cancelled, and a run whose executable cannot be started with its error.
/// </summary>
[Collection("TelemetryTests")]
public sealed class NativeFallbackHistoryTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_NativeHistory", Guid.NewGuid().ToString("N"));
    private readonly string _workspace = Path.Combine(Path.GetTempPath(), "nh_" + Guid.NewGuid().ToString("N"));

    public NativeFallbackHistoryTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        ContainerTelemetry.LogLevelChecker = () => "Errors Only";
        ContainerTelemetry.TelemetryOptedOutChecker = () => false;
        Directory.CreateDirectory(_workspace);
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
            if (Directory.Exists(_workspace))
            {
                Directory.Delete(_workspace, true);
            }
        }
        catch { /* best effort */ }
    }

    private ToolCommand Command(string executable, params string[] arguments) => new()
    {
        Executable = executable,
        ToolName = executable,
        WorkingDirectory = _workspace,
        CommandArguments = arguments.Select(argument => (ICommandArgument)new TestCommandArgument(argument)).ToList(),
        EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal),
    };

    private static NativeFallbackExecutor Executor() => new(new MockSettingsService(), new DockerToolConsole());

    [Fact]
    public async Task CancelledRun_IsRecordedAsCancelled()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The run uses the sleep program of a Unix host.");
        }
        var sleep = NativeFallbackExecutor.FindExecutableInPath("sleep");
        Assert.NotNull(sleep);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var (success, _) = await Executor().ExecuteNativelyAsync(Command("sleep", "30"), sleep, Stopwatch.StartNew(), cancellation.Token);

        Assert.False(success);
        var entry = Assert.Single(ContainerTelemetry.GetRecentEntries());
        Assert.Equal("native-fallback", entry.Image);
        Assert.Equal("sleep", entry.Tool);
        Assert.True(entry.WasCancelled);
    }

    [Fact]
    public async Task RunThatCannotStart_IsRecordedWithItsError()
    {
        // A file that is no program: starting it fails on every platform.
        var notAProgram = Path.Combine(_workspace, "not-a-program.txt");
        await File.WriteAllTextAsync(notAProgram, "text", TestContext.Current.CancellationToken);

        var (success, _) = await Executor().ExecuteNativelyAsync(Command("not-a-program"), notAProgram, Stopwatch.StartNew(), TestContext.Current.CancellationToken);

        Assert.False(success);
        var entry = Assert.Single(ContainerTelemetry.GetRecentEntries());
        Assert.Equal("native-fallback", entry.Image);
        Assert.False(entry.WasCancelled);
        Assert.NotEqual(0, entry.ExitCode);
        Assert.False(string.IsNullOrEmpty(entry.ErrorMessage));
    }
}
