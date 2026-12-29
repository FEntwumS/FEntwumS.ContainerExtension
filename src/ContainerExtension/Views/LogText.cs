using System.Text;
using ContainerExtension.Services.Docker;

namespace ContainerExtension.Views;

/// <summary>
/// The lines of a container's log and the text its window shows of them. The log's stream adds the lines on its own
/// thread; the window takes what has changed since it last asked, so that it never has to set the whole text again for
/// a few new lines.
/// Kept free of any Avalonia dependency so the logic is unit-testable in isolation from the UI.
/// </summary>
internal sealed class LogText
{
    private const int LinesMax = DockerContainerManager.LogLinesMax;
    private const int LinesKept = 2000;

    /// <summary>What <see cref="All"/> leaves out, said where the log is saved.</summary>
    internal static readonly string SaveHint = string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"Save the log as a .txt file, with the lines that the filter hides. The window keeps at most the last {LinesMax:N0} lines.");

    /// <summary>
    /// What the window does to its text: with <paramref name="Replace"/> it shows <paramref name="Added"/> alone, else it
    /// removes that many characters at the start and appends <paramref name="Added"/>.
    /// </summary>
    internal readonly record struct Change(bool Replace, int RemovedAtStart, string Added);

    private readonly System.Threading.Lock _lock = new();
    private readonly List<string> _lines = [];
    // The lines in the window, each by its number since the log was opened.
    private readonly Queue<(long Number, int Length)> _shown = new();
    private long _firstNumber;
    private long _nextNumber;
    private string _filter = "";
    private bool _replace = true;

    private long EndNumber => _firstNumber + _lines.Count;

    internal void Add(string line)
    {
        lock (_lock)
        {
            _lines.Add(line);
            if (_lines.Count > LinesMax)
            {
                var removed = _lines.Count - LinesKept;
                _lines.RemoveRange(0, removed);
                _firstNumber += removed;
            }
        }
    }

    /// <summary>Shows only the lines that hold <paramref name="filter"/> in any case, or every line for an empty one.</summary>
    internal void SetFilter(string filter)
    {
        lock (_lock)
        {
            _filter = filter;
            _replace = true;
        }
    }

    /// <summary>Every line that is kept, whatever the filter shows.</summary>
    internal string All()
    {
        lock (_lock)
        {
            return string.Join(Environment.NewLine, _lines);
        }
    }

    /// <summary>What has changed in the text since the last call, or null when nothing has.</summary>
    internal Change? TakeChange()
    {
        lock (_lock)
        {
            if (!_replace && _nextNumber == EndNumber)
            {
                return null;
            }

            var removed = 0;
            while (_shown.TryPeek(out var first) && (_replace || first.Number < _firstNumber))
            {
                removed += first.Length + Environment.NewLine.Length;
                _shown.Dequeue();
            }
            // Without a line left, the window holds a placeholder or nothing that stays.
            var replace = _shown.Count == 0;
            var next = _replace ? _firstNumber : Math.Max(_nextNumber, _firstNumber);
            _replace = false;
            _nextNumber = EndNumber;

            var added = new StringBuilder();
            for (var number = next; number < EndNumber; number++)
            {
                var line = _lines[(int)(number - _firstNumber)];
                if (_filter.Length > 0 && !line.Contains(_filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (_shown.Count > 0)
                {
                    added.Append(Environment.NewLine);
                }
                added.Append(line);
                _shown.Enqueue((number, line.Length));
            }

            if (_shown.Count == 0)
            {
                return new Change(Replace: true, 0, _lines.Count == 0 ? "(no output)" : "(no matching lines)");
            }
            return new Change(replace, replace ? 0 : removed, added.ToString());
        }
    }
}
