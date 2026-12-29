using OneWare.Essentials.Models;

namespace ContainerExtension.Views;

/// <summary>
/// How long a pull or a build may take in the terminal, and what the dashboard says once it has ended.
/// Kept free of any Avalonia dependency so the logic is unit-testable in isolation from the UI.
/// </summary>
internal static class TerminalReport
{
    /// <summary>
    /// The limit is there for a command that hangs, not for a slow connection: OneWare's terminal interrupts the command
    /// when it is reached, and the next build downloads the toolchain from the start. A command without a limit of its
    /// own gets one hour from OneWare.
    /// </summary>
    internal static readonly TimeSpan DownloadLimit = TimeSpan.FromHours(3);

    /// <summary>
    /// The line for a <paramref name="command"/>, such as "Pull of 'image'", that ended with <paramref name="result"/>
    /// after <paramref name="elapsed"/>. OneWare reports a terminal that it could not start, for which it waits 30
    /// seconds, as a timeout too, so only the time that has passed tells the two apart; the minute allows for its clock.
    /// </summary>
    internal static (string Message, bool IsError) For(string command, TerminalExecutionResult result, TimeSpan elapsed)
    {
        if (result.TimedOut)
        {
            return elapsed < DownloadLimit - TimeSpan.FromMinutes(1)
                ? ($"{command} did not run, since OneWare Studio could not start its terminal. Try it again.", true)
                : ($"{command} timed out after {DownloadLimit.TotalHours:F0} hours.", true);
        }
        return result.ExitCode == 0
            ? ($"{command} is complete.", false)
            : ($"{command} failed with exit code {result.ExitCode}. The terminal shows the reason.", true);
    }
}
