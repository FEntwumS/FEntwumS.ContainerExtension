using ContainerExtension.Views;
using OneWare.Essentials.Models;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A pull was interrupted after 5 minutes and a build after 20, which a slow connection does not manage for an image of
/// several hundred megabytes, and the dashboard did not say that either had failed.
/// </summary>
public sealed class TerminalReportTests
{
    [Fact]
    public void DownloadLimit_LeavesASlowConnectionTheTimeItNeeds()
    {
        // The build downloads about 690 MB; at 1 Mbit/s that alone takes 92 minutes.
        const double downloadSeconds = 690e6 * 8 / 1e6;
        Assert.True(TerminalReport.DownloadLimit > TimeSpan.FromSeconds(downloadSeconds));
    }

    [Fact]
    public void For_ATimeout_NamesItWhateverTheExitCodeIs()
    {
        var expected = ("Pull of 'hdlc/impl:latest' timed out after 3 hours.", true);
        Assert.Equal(expected, TerminalReport.For("Pull of 'hdlc/impl:latest'", new TerminalExecutionResult("", -1, TimedOut: true), TerminalReport.DownloadLimit));
        Assert.Equal(expected, TerminalReport.For("Pull of 'hdlc/impl:latest'", new TerminalExecutionResult("", 0, TimedOut: true), TerminalReport.DownloadLimit));
    }

    // OneWare 1.0.48 waits 30 seconds for the shell of its terminal and then reports a timeout as well.
    [Fact]
    public void For_ATerminalThatDidNotStart_DoesNotNameTheLimit()
    {
        Assert.Equal(("Pull of 'hdlc/impl:latest' did not run, since OneWare Studio could not start its terminal. Try it again.", true),
            TerminalReport.For("Pull of 'hdlc/impl:latest'", new TerminalExecutionResult("[terminal could not be started]", -1, TimedOut: true), TimeSpan.FromSeconds(30)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(130)]
    [InlineData(-1)]
    public void For_AFailure_NamesTheExitCode(int exitCode)
    {
        var (message, isError) = TerminalReport.For("Build of 'tool:local'", new TerminalExecutionResult("", exitCode, TimedOut: false), TimeSpan.FromSeconds(30));
        Assert.Equal($"Build of 'tool:local' failed with exit code {exitCode}. The terminal shows the reason.", message);
        Assert.True(isError);
    }

    [Fact]
    public void For_ASuccess_IsNoError()
    {
        Assert.Equal(("Build of 'tool:local' is complete.", false),
            TerminalReport.For("Build of 'tool:local'", new TerminalExecutionResult("", 0, TimedOut: false), TimeSpan.FromSeconds(30)));
    }
}
