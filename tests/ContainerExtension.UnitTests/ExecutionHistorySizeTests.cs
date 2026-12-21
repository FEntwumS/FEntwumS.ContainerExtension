using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The execution log is read in blocks of 32 KiB; the history and its figures must cover every block.
/// </summary>
[Collection("TelemetryTests")]
public sealed class ExecutionHistorySizeTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_HistorySize", Guid.NewGuid().ToString("N"));

    public ExecutionHistorySizeTests()
    {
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
        catch { /* best effort */ }
    }

    [Theory]
    [InlineData(200, 400)]    // more than 100 KiB, lines that end in the middle of a block
    [InlineData(5, 40_000)]   // lines longer than a block
    public void GetRecentEntriesWithStats_LogOfSeveralBlocks_CountsEveryRun(int runs, int commandLength)
    {
        for (var i = 0; i < runs; i++)
        {
            ContainerTelemetry.LogExecution("img:latest", "yosys", durationSeconds: 2, exitCode: i % 2,
                dockerRunCommand: "docker run " + new string('x', commandLength));
        }
        Assert.True(new FileInfo(ContainerTelemetry.TelemetryFilePath).Length > 2 * 32 * 1024);

        var (entries, totalRuns, successRate, avgDuration) = ContainerTelemetry.GetRecentEntriesWithStats(50);

        Assert.Equal(runs, totalRuns);
        Assert.Equal(Math.Min(runs, 50), entries.Count);
        Assert.Equal(Math.Round((runs + 1) / 2 * 100.0 / runs, 1), successRate);
        Assert.Equal(2, avgDuration);
    }
}
