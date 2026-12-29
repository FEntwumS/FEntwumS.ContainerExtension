using System.Text;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Splits one stream of a tool into lines as its text arrives, the way .NET does for a tool on the host: a line ends at a
/// line feed, at a carriage return or at both together. A progress display that goes back to the start of its line so
/// shows each step at once, instead of all of them in one line at the end.
/// </summary>
internal sealed class OutputLines
{
    // A tool that never ends its line must not fill the memory of the host; its text then goes on as the next line.
    private const int PendingMax = 8 * 1024 * 1024;

    private readonly StringBuilder _pending = new();
    private bool _endedAtCarriageReturn;

    /// <summary>The lines that <paramref name="text"/> ends; what follows them waits for the next text.</summary>
    internal List<string> Add(ReadOnlySpan<char> text)
    {
        var lines = new List<string>();
        if (text.IsEmpty)
        {
            return lines;
        }
        // The line feed of a pair that the last text cut in two.
        if (_endedAtCarriageReturn && text[0] == '\n')
        {
            text = text[1..];
        }
        _endedAtCarriageReturn = false;

        for (var end = text.IndexOfAny('\r', '\n'); end >= 0; end = text.IndexOfAny('\r', '\n'))
        {
            _pending.Append(text[..end]);
            lines.Add(TakePending());
            _endedAtCarriageReturn = text[end] == '\r' && end + 1 == text.Length;
            text = text[(end + (text[end..] is ['\r', '\n', ..] ? 2 : 1))..];
        }
        _pending.Append(text);
        if (_pending.Length > PendingMax)
        {
            lines.Add(TakePending());
        }
        return lines;
    }

    /// <summary>What the tool wrote without ending the line, if anything.</summary>
    internal List<string> End() => _pending.Length > 0 ? [TakePending()] : [];

    private string TakePending()
    {
        var line = _pending.ToString();
        _pending.Clear();
        return line;
    }
}
