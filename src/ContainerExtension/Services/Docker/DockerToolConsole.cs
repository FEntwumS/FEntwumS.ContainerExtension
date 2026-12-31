using System.Globalization;
using System.Text;
using OneWare.Essentials.ToolEngine;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Forwards container/tool output to the OneWare tool console with per-execution level gating and optional
/// timestamps, and provides the shared output-handling utilities (UI-thread dispatch and capture-size capping). One instance is shared by <see cref="DockerExecutionStrategy"/> and
/// the container run loop; the current log level flows via <see cref="AsyncLocal{T}"/>, so a
/// <see cref="BeginScope"/> call on the strategy is observed within the same execution.
/// </summary>
internal sealed class DockerToolConsole
{
    internal const int RankOff = 0, RankErrors = 1, RankInfo = 2, RankVerbose = 3;

    // Hard cap on the in-memory output string returned to the host. The live stream is still forwarded to the
    // tool console in full via the output/error handlers; only the aggregated return value is bounded, so a
    // runaway or hostile container cannot exhaust IDE memory.
    internal const int MaxCapturedOutputChars = 32 * 1024 * 1024;

    private readonly AsyncLocal<int> _currentLogLevelRank = new();
    private readonly AsyncLocal<bool> _currentShowTimestamps = new();

    internal static int LogLevelRank(string level) => level switch
    {
        "Verbose" => RankVerbose,
        "Info" => RankInfo,
        "Errors Only" => RankErrors,
        _ => RankOff
    };

    /// <summary>Configure the log level and timestamp preference for the current execution flow.</summary>
    internal void BeginScope(string logLevel, bool showTimestamps)
    {
        _currentLogLevelRank.Value = LogLevelRank(logLevel);
        _currentShowTimestamps.Value = showTimestamps;
    }

    internal bool IsLogEnabled(int minRank) => _currentLogLevelRank.Value >= minRank;

    internal void SdkLog(ToolCommand command, string message, int minRank = RankVerbose)
    {
        if (IsLogEnabled(minRank))
        {
            var line = _currentShowTimestamps.Value
                ? string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] {message}")
                : message;
            SafeInvoke(() => { (command.OutputHandler ?? command.ErrorHandler)?.Invoke(line); });
        }
    }

    // Tells the user at every log level that a run goes on, but not as asked for: the host shows the error channel. The
    // message can hold the words of the engine, so it is masked as the error line of a run is.
    internal static void Warn(ToolCommand command, string message) =>
        SafeInvoke(() => command.ErrorHandler?.Invoke($"[Docker SDK Warning] {DockerExecutionStrategy.ScrubUserPaths(message)}"));

    internal static void SafeInvoke(Action action)
    {
        if (Avalonia.Application.Current != null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(action);
        }
        else
        {
            action();
        }
    }

    // Completes once every action SafeInvoke posted before the call has run: the dispatcher runs posts of
    // the same priority in order. Without a UI thread, SafeInvoke runs actions inline and nothing is pending.
    internal static Task WhenPostedActionsRanAsync()
    {
        if (Avalonia.Application.Current == null)
        {
            return Task.CompletedTask;
        }
        return Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(static () => { }).GetTask();
    }

    // Appends to the captured-output buffer up to the cap, then stops after a one-time marker.
    // The caller must hold the lock on <paramref name="sb"/>.
    internal static void AppendCapped(StringBuilder sb, ReadOnlySpan<char> text)
    {
        if (sb.Length >= MaxCapturedOutputChars) return;
        var remaining = MaxCapturedOutputChars - sb.Length;
        if (text.Length <= remaining)
        {
            sb.Append(text);
        }
        else
        {
            sb.Append(text[..remaining]);
            sb.Append("\n[output truncated: capture limit reached; full output was streamed to the tool console]\n");
        }
    }

    // Hands the lines of one text to the handler of the tool, together, on the thread of the interface.
    internal static void Deliver(List<string> lines, Func<string, bool>? handler)
    {
        if (handler is null || lines.Count == 0)
        {
            return;
        }
        SafeInvoke(() =>
        {
            foreach (var line in lines)
            {
                try
                {
                    handler(line);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    ContainerTelemetry.TrackError("DockerToolConsole", "The output handler of a tool failed", ex);
                }
            }
        });
    }
}
