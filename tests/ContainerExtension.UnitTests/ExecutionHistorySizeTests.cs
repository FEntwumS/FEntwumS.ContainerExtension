using ContainerExtension.Services.Docker;
using ContainerExtension.Views;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The execution log is read in blocks of 32 KiB; the history and its figures must cover every block. The figures give
/// a share of successful runs only when the log level records them.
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
    [InlineData(5, 400_000)]  // the script of a run can take several hundred KiB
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
        Assert.All(entries, entry => Assert.Equal("docker run ".Length + commandLength, entry.DockerRunCommand!.Length));
        Assert.Equal(Math.Round((runs + 1) / 2 * 100.0 / runs, 1), successRate);
        Assert.Equal(2, avgDuration);
    }

    [Theory]
    [InlineData("Errors Only", "1 runs recorded, at Errors Only without the successful ones | avg 2s")]
    [InlineData("Info", "10 runs | 90% success | avg 2s")]
    public void RunFigures_NameAShareOfSuccessfulRunsOnlyWhenTheseAreRecorded(string logLevel, string expected)
    {
        ContainerTelemetry.LogLevelChecker = () => logLevel;
        for (var i = 0; i < 10; i++)
        {
            ContainerTelemetry.LogExecution("img:latest", "yosys", durationSeconds: 2, exitCode: i == 0 ? 1 : 0);
        }

        var (_, totalRuns, successRate, avgDuration) = ContainerTelemetry.GetRecentEntriesWithStats(50);

        Assert.Equal(expected, DockerDiagnosticsView.RunFigures(totalRuns, successRate, avgDuration, ContainerTelemetry.LeavesOutSuccessfulRuns));
    }

    // For an image built here, 1.2.9 wrote the ID that the image has on this machine, which no registry knows.
    [Fact]
    public void AnEntryOf129_HasNoReferenceToPin()
    {
        const string id = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        Directory.CreateDirectory(_telemetryDir);
        File.WriteAllText(ContainerTelemetry.TelemetryFilePath,
            $"{{\"ts\":\"2026-12-22T09:45:12.345Z\",\"image\":\"me/ghdl:mine\",\"digest\":\"{id}\",\"tool\":\"ghdl\",\"duration_s\":4.2,\"exit\":0,\"docker_run\":null}}\n");

        var old = Assert.Single(ContainerTelemetry.GetRecentEntriesWithStats(50).entries);

        Assert.Equal("me/ghdl:mine", old.Image);
        Assert.Null(ImagePull.PinnedReference(old.Image, old.ImageDigest));
    }

    [Fact]
    public void ARecordedDigest_IsReadBackForThePin()
    {
        ContainerTelemetry.LogExecution("hdlc/ghdl:yosys", "ghdl", durationSeconds: 2, exitCode: 0, imageDigest: "sha256:abc");

        var entry = Assert.Single(ContainerTelemetry.GetRecentEntriesWithStats(50).entries);

        Assert.Equal("hdlc/ghdl:yosys@sha256:abc", ImagePull.PinnedReference(entry.Image, entry.ImageDigest));
    }

    // After a successful run the history is empty at the first two levels, the default among them.
    [Theory]
    [InlineData("Errors Only", true)]
    [InlineData("Off", true)]
    [InlineData("Info", false)]
    [InlineData("Verbose", false)]
    public void EmptyHistory_NamesTheLogLevelThatLeavesARunOut(string logLevel, bool leavesOut)
    {
        ContainerTelemetry.LogLevelChecker = () => logLevel;
        ContainerTelemetry.LogExecution("img:latest", "yosys", durationSeconds: 2, exitCode: 0);

        var text = DockerDiagnosticsView.EmptyHistory(ContainerTelemetry.LeavesOutSuccessfulRuns, ContainerTelemetry.LeavesOutEveryRun);

        Assert.Equal(leavesOut ? 0 : 1, ContainerTelemetry.GetRecentEntriesWithStats(50).totalRuns);
        Assert.Equal(leavesOut, text.Contains($"The Log Level {logLevel} ", StringComparison.Ordinal));
        Assert.Equal(leavesOut, text.Contains("set Log Level to Info with Configure Settings...", StringComparison.Ordinal));
    }
}
