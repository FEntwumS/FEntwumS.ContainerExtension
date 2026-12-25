using System.Globalization;
using System.Text.RegularExpressions;
using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// The display a run gets: its name for the tool, such as <c>:0</c>, and its one socket on the host and in the container.
/// </summary>
internal sealed record DisplaySocket(string Name, string HostPath, string ContainerPath);

/// <summary>
/// Decides which run gets the X11 display of this machine and checks the display's socket. X11 does not separate its
/// programs from each other: one that reaches the display can read the keys typed into every other X11 window. So the
/// setting is off by default, only a tool that opens a window gets the display, and it gets the socket of that display
/// alone, never the folder with all of them and no login cookie. Who may connect stays the decision of the X server:
/// the extension does not call <c>xhost</c>. The properties are what this class reads of the machine; tests replace them.
/// </summary>
internal sealed partial class HostDisplay
{
    internal const string Variable = "DISPLAY";
    // S5443 warns of writing into a publicly writable folder. Nothing is written here: X servers put their sockets there,
    // and whom the socket belongs to is checked before it is used.
#pragma warning disable S5443
    private const string SocketFolder = "/tmp/.X11-unix";
#pragma warning restore S5443
    private const string RootUid = "0";

    // The words with which GTKWave, a GTK program in general, nextpnr and a Qt program in general report that they got no
    // window. GTKWave then ends with exit code 0, so the code does not tell.
    private static readonly string[] NoWindowReports =
        ["Could not initialize GTK", "cannot open display", "no Qt platform plugin could be initialized", "could not connect to display"];

    // The words with which an X server, a newer and an older one, refuses a program that shows no login cookie, and one
    // that shows a wrong one, as with an XAUTHORITY in the project's .env file. With xhost it admits both by their user.
    // The tool's own report is the same when the system blocks the socket and the X server is never reached.
    private static readonly string[] RefusalsByTheServer =
        ["Authorization required", "No protocol specified", "Invalid MIT-MAGIC-COOKIE-1 key", "Client is not authorized to connect to Server"];

    private const string NoRoomInTheServer = "Maximum number of clients reached";

    internal const string NotAdmittedHint =
        "[Docker SDK] The tool got the display but could not open a window on it, because the X server does not admit it. " +
        "To admit programs of your own user, and nobody else, run this once in a terminal and start the tool again: " +
        "xhost +si:localuser:$(id -un). Do not use 'xhost +', which opens your screen to everyone.";

    internal const string NoRoomHint =
        "[Docker SDK] The tool got the display but could not open a window on it, because the X server already serves as many programs as it admits. " +
        "Close other windows and start the tool again.";

    internal const string BlockedHint =
        "[Docker SDK] The tool got the display but could not open a window on it, although the X server reported no refusal. " +
        "Most likely the system keeps the container from the socket of the display, as SELinux can, for example on Fedora; xhost does not change that. " +
        "The guide Graphical Tools on Linux says how to find out, under The System Blocks the Socket.";

    // The arguments with which nextpnr runs code of the project beside its window or in its place: the Python file of
    // --on-failure when it crashes, and the library that draws the window, for which Qt reads the same arguments.
    private static readonly string[] CodeArguments = ["--on-failure", "-platformpluginpath", "--platformpluginpath"];

    internal Func<string?> CurrentDisplay { get; init; } = static () => Environment.GetEnvironmentVariable(Variable);

    internal string HostSocketFolder { get; init; } = SocketFolder;

    // A display of this machine by its number, with or without a screen, as in :0 or :1.0.
    [GeneratedRegex(@"\A:(?<number>[0-9]{1,5})(?<screen>\.[0-9]{1,5})?\z", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LocalDisplay();

    /// <summary>Whether the setting is on and the program that runs opens a window. An empty path counts like none.</summary>
    internal static bool IsWantedBy(ToolCommand command, ISettingsService? settingsService) =>
        OpensAWindow([(string.IsNullOrWhiteSpace(command.Executable) ? command.ToolName : command.Executable) ?? "", .. (command.Arguments ?? []).Where(argument => argument != null)]) &&
        settingsService.SafeGetSetting(ContainerExtensionModule.DisplayAccessSetting, false);

    /// <summary>
    /// Whether a command, a program with its arguments, opens a window: GTKWave always, nextpnr with <c>--gui</c>. The
    /// file name of the program decides, neither the folder it lies in nor the name it has in OneWare.
    /// </summary>
    internal static bool OpensAWindow(IReadOnlyList<string> command)
    {
        var program = DockerCommandBuilder.ToolFileName(command[0]);
        return string.Equals(program, "gtkwave", StringComparison.Ordinal) ||
            (program.StartsWith("nextpnr-", StringComparison.Ordinal) && NextpnrOpensItsWindow([.. command.Skip(1)]));
    }

    // Without a window, nextpnr runs the Python files among its arguments, and a project adds arguments to every run through
    // its device settings. So --gui counts only where nextpnr reads it as an option: not after "--", where every word is a
    // file, nor right after another option, whose value it can be, as in --log --gui. OneWare Studio writes it after the
    // path of the result.
    private static bool NextpnrOpensItsWindow(List<string> arguments)
    {
        var gui = arguments.IndexOf("--gui");
        return gui >= 0 && !arguments.Take(gui).Contains("--", StringComparer.Ordinal) &&
            (gui == 0 || !arguments[gui - 1].StartsWith('-')) &&
            !arguments.Exists(argument => Array.Exists(CodeArguments, code => argument.StartsWith(code, StringComparison.Ordinal)));
    }

    /// <summary>
    /// The current display with its checked socket. Throws <see cref="DockerExecutionException"/>, with the reason, when
    /// there is no display, when it is not one of this machine, such as <c>host:0</c>, or when its socket fails the check.
    /// </summary>
    internal async Task<DisplaySocket> ResolveAsync(string? uid, CancellationToken ct)
    {
        var current = CurrentDisplay();
        if (string.IsNullOrWhiteSpace(current))
        {
            throw Refused($"OneWare Studio has no display to pass on, since the variable {Variable} is not set");
        }
        var match = LocalDisplay().Match(current);
        if (!match.Success)
        {
            throw Refused($"the variable {Variable} names no display of this machine, such as :0. A display that is reached by " +
                "network, such as host:0 or one that ssh forwards, is not passed to a container");
        }
        var number = int.Parse(match.Groups["number"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        var socket = string.Create(CultureInfo.InvariantCulture, $"X{number}");
        var display = new DisplaySocket(string.Create(CultureInfo.InvariantCulture, $":{number}{match.Groups["screen"].Value}"),
            Path.Combine(HostSocketFolder, socket), $"{SocketFolder}/{socket}");
        await EnsureUsableAsync(display, uid, ct).ConfigureAwait(false);
        return display;
    }

    /// <summary>
    /// Throws <see cref="DockerExecutionException"/> unless the display's socket lies where it is expected, reached through
    /// no symbolic link, belongs to root or the user <paramref name="uid"/>, and a server accepts a connection on it,
    /// which no file but a socket does. The connection is closed at once.
    /// </summary>
    internal static async Task EnsureUsableAsync(DisplaySocket display, string? uid, CancellationToken ct)
    {
        var path = display.HostPath;
        if (!File.Exists(path))
        {
            throw Refused($"the display {display.Name} has no socket {path}");
        }
        if (!string.Equals(PathCanonicalizer.GetCanonicalPath(path), path, StringComparison.Ordinal))
        {
            throw Refused($"a symbolic link leads from {path} to another place");
        }
        var owner = await DaemonEndpointValidator.GetUnixFileOwnerAsync(path, ct).ConfigureAwait(false);
        if (!IsTrustedOwner(owner, uid))
        {
            throw Refused(owner == null ? $"the owner of {path} cannot be read" : $"{path} belongs to another user, neither to root nor to you");
        }
        var (live, _) = await DaemonEndpointValidator.IsUnixSocketLiveAndWritableAsync(path, ct).ConfigureAwait(false);
        if (!live)
        {
            throw Refused($"no X server answers at {path}");
        }
    }

    /// <summary>Whether the display's socket may belong to <paramref name="owner"/>: to root, as whom many X servers run, or to the user <paramref name="uid"/>.</summary>
    internal static bool IsTrustedOwner(string? owner, string? uid) =>
        owner != null && (string.Equals(owner, RootUid, StringComparison.Ordinal) || string.Equals(owner, uid, StringComparison.Ordinal));

    /// <summary>
    /// What to tell the user when a tool that got the display reports in <paramref name="output"/> that it could not open
    /// a window on it, or null when it reports nothing of the kind.
    /// </summary>
    internal static string? HintFor(string? output)
    {
        bool Holds(params string[] words) => Array.Exists(words, word => output?.Contains(word, StringComparison.OrdinalIgnoreCase) == true);

        if (!Holds(NoWindowReports))
        {
            return null;
        }
        if (Holds(NoRoomInTheServer))
        {
            return NoRoomHint;
        }
        return Holds(RefusalsByTheServer) ? NotAdmittedHint : BlockedHint;
    }

    private static DockerExecutionException Refused(string reason) =>
        new($"{ContainerExtensionModule.DisplayAccessSettingTitle} is on, but {reason}.");
}
