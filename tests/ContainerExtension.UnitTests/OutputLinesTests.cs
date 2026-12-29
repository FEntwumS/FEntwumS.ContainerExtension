using ContainerExtension.Services.Docker;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The output of a tool becomes lines as .NET makes them for a tool on the host. A progress display used to stay unseen
/// until the tool ended its line, which with a carriage return alone is at the end of the run.
/// </summary>
[Collection("TelemetryTests")]
public sealed class OutputLinesTests
{
    // The lines that arrive with each text, and after the last one those that End adds.
    private static List<string>[] Split(params string[] texts)
    {
        var output = new OutputLines();
        return [.. texts.Select(text => output.Add(text)), output.End()];
    }

    [Fact]
    public void ACarriageReturnAlone_EndsALineAtOnce()
    {
        Assert.Equal([["", "10%"], ["50%"], ["100%"], ["done"], []], Split("\r10%\r", "50%\r", "100%\r", "\ndone\n"));
    }

    [Theory]
    [InlineData("one\ntwo\nthree\n")]
    [InlineData("one\r\ntwo\r\nthree\r\n")]
    [InlineData("one\rtwo\rthree\r")]
    [InlineData("one\ntwo\r\nthree")]
    public void EveryLineEnd_GivesTheSameLines_HoweverTheTextIsCut(string text)
    {
        string[] expected = ["one", "two", "three"];

        Assert.Equal(expected, Split(text).SelectMany(step => step));
        Assert.Equal(expected, Split([.. text.Select(character => character.ToString())]).SelectMany(step => step));
    }

    [Fact]
    public void AnEmptyLine_StaysALine()
    {
        Assert.Equal([["one", "", "two"], []], Split("one\n\ntwo\n"));
    }

    [Fact]
    public void ALineWithoutAnEnd_ComesWhenTheRestOrTheEndDoes()
    {
        Assert.Equal([[], ["partial line"], [], ["last"]], Split("partial", " line\n", "last"));
    }

    [Fact]
    public void ATextThatNeverEndsItsLine_GoesOnAsTheNextLineAtTheCap()
    {
        var steps = Split(new string('a', 9 * 1024 * 1024), "rest\n");

        Assert.Equal(9 * 1024 * 1024, Assert.Single(steps[0]).Length);
        Assert.Equal(["rest"], steps[1]);
    }

    [Fact]
    public void AHandlerThatFails_GetsTheNextLineAllTheSame()
    {
        var lines = new List<string>();

        DockerToolConsole.Deliver(["one", "two"], line =>
        {
            lines.Add(line);
            throw new InvalidOperationException("no");
        });
        DockerToolConsole.Deliver(["three"], null);

        Assert.Equal(["one", "two"], lines);
    }
}
