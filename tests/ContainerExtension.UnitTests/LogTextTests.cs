using System.Text;
using ContainerExtension.Services.Docker;
using ContainerExtension.Views;
using Docker.DotNet;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The log window set its whole text again for every few new lines, which at 2,000 lines took longer than the time to the
/// next update and held the interface of OneWare Studio. It now takes the new lines alone, and shows the same text.
/// </summary>
public sealed class LogTextTests
{
    // The window: its text after every change it has taken.
    private sealed class Window(LogText log)
    {
        private readonly StringBuilder _text = new();

        internal string Text => _text.ToString();

        internal LogText.Change? Update()
        {
            var taken = log.TakeChange();
            if (taken is { } change)
            {
                _text.Remove(0, change.Replace ? _text.Length : change.RemovedAtStart).Append(change.Added);
            }
            return taken;
        }
    }

    // The text the window has to show: the lines kept, cut to 2,000 once there are more than 2,500.
    private static string Expected(List<string> all, string filter)
    {
        var kept = new List<string>();
        foreach (var line in all)
        {
            kept.Add(line);
            if (kept.Count > 2500)
            {
                kept.RemoveRange(0, kept.Count - 2000);
            }
        }
        var matching = kept.Where(line => line.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        return kept.Count == 0 ? "(no output)" : matching.Count == 0 ? "(no matching lines)" : string.Join(Environment.NewLine, matching);
    }

    private static string Line(int number) => $"{number:D6} Info: routing net {number % 7}";

    [Fact]
    public void TakeChange_OfAFewNewLines_HoldsThemAlone()
    {
        var log = new LogText();
        var window = new Window(log);
        for (var i = 0; i < 2000; i++)
        {
            log.Add(Line(i));
        }
        window.Update();

        log.Add("first new line");
        log.Add("second new line");

        Assert.Equal(
            new LogText.Change(Replace: false, 0, $"{Environment.NewLine}first new line{Environment.NewLine}second new line"),
            window.Update());
        Assert.Null(window.Update());
    }

    [Fact]
    public void TakeChange_BeyondTheCap_RemovesTheOldestLinesAtTheStart()
    {
        var log = new LogText();
        var window = new Window(log);
        var all = Enumerable.Range(0, 2501).Select(Line).ToList();
        all.Take(2500).ToList().ForEach(log.Add);
        window.Update();

        log.Add(all[2500]);
        var change = window.Update()!.Value;

        Assert.False(change.Replace);
        Assert.Equal(501 * (Line(0).Length + Environment.NewLine.Length), change.RemovedAtStart);
        Assert.Equal(Environment.NewLine + all[2500], change.Added);
        Assert.Equal(Expected(all, ""), window.Text);
    }

    [Fact]
    public void TakeChange_ForAFilter_ShowsTheMatchingLinesInAnyCase()
    {
        var log = new LogText();
        var window = new Window(log);
        window.Update();
        Assert.Equal("(no output)", window.Text);

        log.Add("Info: one");
        log.Add("ERROR: two");
        window.Update();
        log.SetFilter("error");
        window.Update();
        Assert.Equal("ERROR: two", window.Text);

        log.SetFilter("nowhere");
        window.Update();
        Assert.Equal("(no matching lines)", window.Text);

        log.Add("found nowhere else");
        window.Update();
        Assert.Equal("found nowhere else", window.Text);

        log.SetFilter("");
        window.Update();
        Assert.Equal(string.Join(Environment.NewLine, "Info: one", "ERROR: two", "found nowhere else"), window.Text);
    }

    [Fact]
    public void All_WhileAFilterIsSet_HoldsEveryLineThatIsKept()
    {
        var log = new LogText();
        var window = new Window(log);
        var all = Enumerable.Range(0, 2600).Select(Line).ToList();
        all.ForEach(log.Add);
        log.SetFilter("net 3");
        window.Update();

        Assert.NotEqual(window.Text, log.All());
        Assert.Equal(Expected(all, ""), log.All());
        Assert.Contains("2,500 lines", LogText.SaveHint, StringComparison.Ordinal);
    }

    // The engine is asked for as many lines as the window can keep, so that a finished log is there whole up to the cap.
    [Fact]
    public async Task TheLogWindowAsksForAsManyLinesAsItKeeps()
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        using var configuration = new DockerClientConfiguration(new Uri($"tcp://127.0.0.1:{port}"));
        using var client = configuration.CreateClient();
        using var manager = new DockerContainerManager(client);

        await Assert.ThrowsAsync<DockerContainerNotFoundException>(async () =>
        {
            await foreach (var _ in manager.StreamContainerLogsAsync("c0ffee", TestContext.Current.CancellationToken))
            {
            }
        });

        Assert.Contains(daemon.Paths, path => path.Contains("/containers/c0ffee/logs", StringComparison.Ordinal) && path.Contains("tail=2500", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TakeChange_ForAnyOrderOfLinesFiltersAndUpdates_ShowsTheTextOfTheLines(int seed)
    {
        // A fixed seed, so that a failure repeats.
#pragma warning disable CA5394 // The order of a test's steps needs no secure random numbers.
        var random = new Random(seed);
        var log = new LogText();
        var window = new Window(log);
        var all = new List<string>();
        var filter = "";
        for (var step = 0; step < 400; step++)
        {
            // Now and then more lines at once than the window keeps, as from a tool that prints a report.
            for (var i = random.Next(20) == 0 ? 2600 : random.Next(60); i > 0; i--)
            {
                // An empty line counts as well.
                var line = random.Next(10) == 0 ? "" : Line(all.Count);
                all.Add(line);
                log.Add(line);
            }
            if (random.Next(15) == 0)
            {
                filter = random.Next(3) switch { 0 => "", 1 => "NET 3", _ => "nowhere" };
                log.SetFilter(filter);
            }
            if (random.Next(3) == 0)
            {
                window.Update();
                Assert.Equal(Expected(all, filter), window.Text);
            }
        }
#pragma warning restore CA5394
    }
}
