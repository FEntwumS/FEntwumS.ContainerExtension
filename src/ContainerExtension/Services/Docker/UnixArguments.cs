using System.Buffers;
using System.Text;
using static ContainerExtension.Services.Docker.DockerCommandBuilder;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// What becomes of the arguments of a tool on Linux and macOS, where only a slash separates folders and a backslash belongs
/// to the argument, such as the escaped name <c>\top</c> of Yosys. <see cref="WindowsArguments"/> holds the rules for Windows.
/// </summary>
internal static class UnixArguments
{
    private const int LongestPath = 4096;
    private static readonly SearchValues<char> WordSeparators = SearchValues.Create(" \t\r\n;,");
    private static readonly SearchValues<char> PathEnds = SearchValues.Create(" \t\r\n;,:)}]>`\"'\\");
    private static readonly string[] ImageFolders = ["/bin/", "/usr/bin/", "/lib/", "/lib64/"];

    // A path in an argument: the option before it, such as -DFILE= or -P, where it stands, and whether it is in doubt.
    private readonly record struct ArgumentPath(string Option, int Start, int End, bool IsInDoubt);

    /// <summary>
    /// The folders at or below the working directory that an argument names, with whether each is to stay after the run.
    /// </summary>
    internal static List<(string Folder, bool Stays)> OutputFolders(string argument, bool isDefinition, ContainerMount mount)
    {
        var folders = new List<(string Folder, bool Stays)>();
        foreach (var path in PathsIn(argument, mount))
        {
            var named = argument[path.Start..path.End];
            // An option with an attached path names no folder, nor does a word that escapes a name with a backslash.
            if (named.StartsWith('-') || named.Contains('\\'))
            {
                continue;
            }
            try
            {
                var folder = named.EndsWith('/') ? named : Path.GetDirectoryName(named);
                // Checked with every link resolved, so that a folder behind a link out of the working directory, such as
                // out -> /home/user/.ssh, is not created. One that exists is named too, since another run may take it back.
                if (!string.IsNullOrWhiteSpace(folder) && HostFolderOf(folder, mount) is { } full && GetCanonicalPath(full) is var canonical && IsAtOrBelow(canonical, mount.WorkingDirCanonical))
                {
                    // A value without a letter, such as 1/2.5, is a number.
                    folders.Add((canonical, isDefinition && named.Any(char.IsLetter)));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ContainerTelemetry.TrackError("DockerCommandBuilder", $"Workspace path scanner failed for '{named}'", ex);
            }
        }
        return folders;
    }

    /// <summary>
    /// The argument as it arrives in the container. <paramref name="isLibrary"/> says that it is the value of a
    /// <c>--work</c> before it, <paramref name="namesUnits"/> that the call names units of GHDL and not their files.
    /// </summary>
    internal static string Deliver(string argument, bool isLibrary, bool namesUnits, ContainerMount mount, Func<string, string> onOutside)
    {
        var isUnit = namesUnits && !argument.StartsWith('-') && (argument.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) || argument.EndsWith(".vhdl", StringComparison.OrdinalIgnoreCase));
        var delivered = isLibrary ? LibraryName(argument, mount)
            : isUnit && Path.GetFileNameWithoutExtension(argument) is { Length: > 0 } unit ? unit
            : MapPaths(argument, mount, onOutside);
        // Left over from a list with Windows line ends.
        return delivered.Replace("\r", "", StringComparison.Ordinal);
    }

    /// <summary>
    /// Maps every path in <paramref name="argument"/> into the container for <paramref name="mount"/> and leaves the
    /// rest as it is. A path the container cannot reach goes to <paramref name="onOutside"/>, whose result takes its
    /// place, or stays when it is in doubt.
    /// </summary>
    internal static string MapPaths(string argument, ContainerMount mount, Func<string, string> onOutside)
    {
        var mapped = new StringBuilder(argument.Length);
        var done = 0;
        foreach (var (option, start, end, isInDoubt) in PathsIn(argument, mount))
        {
            var path = argument[start..end];
            mapped.Append(argument, done, start - done);
            mapped.Append(option.ToUpperInvariant() is "--WORK=" or "-WORK=" ? LibraryName(path, mount) : ContainerPathOf(path, mount) ?? (isInDoubt ? path : onOutside(path)));
            done = end;
        }
        return mapped.Append(argument, done, argument.Length - done).ToString();
    }

    // GHDL knows a library by its name: the one the project gives to the files of that folder, or that of the folder.
    private static string LibraryName(string folder, ContainerMount mount) =>
        new[] { FindLibraryForDirectory(mount.WorkingDirFull, folder), Path.GetFileName(folder.TrimEnd('/')) }.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? "work";

    /// <summary>
    /// Finds the paths in an argument, for whatever maps, checks or prepares them. One rule stands above the others: a
    /// word is changed only when it is sure to be a path of the project, since a changed word can make a check pass.
    /// <list type="number">
    /// <item>An absolute path in the project, or one that leads into it by a link, becomes its place in the container.</item>
    /// <item>A relative word stays as it is: the tool starts in the same folder, and <c>cpu/u1</c> can name a module.</item>
    /// <item>A path that leads out of the project, or a file behind a link the container cannot follow, stops the run.</item>
    /// <item>A path begins a word or stands after <c>=</c> or <c>-P</c>, an absolute one also after <c>-o</c> or <c>@</c>, with or without quotes.</item>
    /// <item>In doubt is one after another letter, as in <c>-I</c>, a <c>+</c>, a colon, a bracket or a redirection.</item>
    /// <item>In doubt is what a comment names, and in quotes everything after a first word that is no absolute path.</item>
    /// <item>In doubt, a path of the project is mapped too, and any other stays: it may be one of the image.</item>
    /// <item>A blank, a line break, a comma or a semicolon ends a word, but not in the project's own path.</item>
    /// <item>In quotes, or in an argument that begins with a path, a path can hold these: it ends with the last word up to
    /// which it is there. A new one ends with the first word that has an extension, or before the next option or path.</item>
    /// <item>A slash without a name behind it, as in <c>1 / 2</c>, is no path, and neither is a URL.</item>
    /// </list>
    /// Beside a path, only a library or a unit of GHDL and a carriage return arrive changed.
    /// </summary>
    private static List<ArgumentPath> PathsIn(string argument, ContainerMount mount)
    {
        var paths = new List<ArgumentPath>();
        var closingQuotes = ClosingQuotes(argument);
        var (from, to) = InsideQuotes(0, argument.Length);
        Read("", from, to, keepsBlanks: IsRooted(argument.AsSpan()[PathAt(from, to, out var isInDoubt)..to]) && !isInDoubt, isInDoubt: false);
        return paths;

        bool IsSeparator(int at) => WordSeparators.Contains(argument[at]);

        bool OpensQuote(int at, int to) => at < to && closingQuotes[at] > 0 && closingQuotes[at] < to;

        (int From, int To) InsideQuotes(int from, int to)
        {
            while (from < to && QuoteLength(argument.AsSpan(from)) is > 0 and var length && closingQuotes[from] + length == to)
            {
                (from, to) = (from + length, to - length);
            }
            return (from, to);
        }

        // Where the value of the next word begins, behind its options.
        int PathAt(int at, int to, out bool isInDoubt)
        {
            while (at < to && IsSeparator(at))
            {
                at++;
            }
            return at + OptionLength(argument.AsSpan(at, to - at), out isInDoubt);
        }

        // Whether a path keeps its blanks only up to here: before an option, quotes, an absolute path or one from . or ..
        bool WordFollows(int at, int to)
        {
            var word = argument.AsSpan(at, to - at).TrimStart(" \t\r\n;,");
            at = PathAt(at, to, out _);
            var path = AfterQuotes(argument.AsSpan(at, to - at));
            return (word is ['-', ..] && word.TrimStart('-') is [var letter, ..] && char.IsAsciiLetter(letter)) || OpensQuote(at, to) || IsRooted(path)
                || (path is ['.', ..] && path.TrimStart('.') is ['/', ..]);
        }

        void Read(string option, int from, int to, bool keepsBlanks, bool isInDoubt)
        {
            // In quotes, what follows a word that is no absolute path is a text, such as a message or a command.
            var isText = isInDoubt || (keepsBlanks && !IsRooted(AfterQuotes(argument.AsSpan()[PathAt(from, to, out _)..to])));
            var commentEnd = 0;
            for (var i = from; i < to;)
            {
                if (IsSeparator(i) || (QuoteLength(argument.AsSpan(i)) > 0 && !OpensQuote(i, to)))
                {
                    i += Math.Max(1, QuoteLength(argument.AsSpan(i)));
                    continue;
                }
                if (argument[i] == '#')
                {
                    commentEnd = argument.IndexOfAny(['\r', '\n'], i) is >= 0 and var lineEnd ? lineEnd : to;
                }

                var start = PathAt(i, to, out var isPathInDoubt);
                isPathInDoubt |= isInDoubt || i < commentEnd;
                option = start > i ? argument[i..start] : option;
                int end;
                if (OpensQuote(start, to))
                {
                    end = closingQuotes[start] + QuoteLength(argument.AsSpan(start));
                    var (first, last) = InsideQuotes(start, end);
                    Read(option, first, last, keepsBlanks: true, isPathInDoubt);
                }
                else
                {
                    var isPlusarg = argument.AsSpan()[Math.Max(i, start - 1)..Math.Min(to, start + 1)].Contains('+');
                    start = to - AfterQuotes(argument.AsSpan(start, to - start)).Length;
                    var least = start + MountedFolderLength(argument, start, mount);
                    var isAbsolute = start < to && argument[start] == '/' && IsRooted(argument.AsSpan(start, to - start));
                    end = least;
                    while (end < to && !(IsSeparator(end) ? !keepsBlanks || !(isAbsolute || i == from) || (!IsSeparator(end - 1) && WordFollows(end, to))
                        : IsBeforePath(argument.AsSpan(end, to - end), isPlusarg) && !argument.AsSpan(start, end - start).Contains("://", StringComparison.Ordinal)))
                    {
                        end++;
                    }
                    end = isAbsolute || keepsBlanks ? EndOfPath(argument, start, least, end, isPlusarg, isAbsolute ? "" : mount.WorkingDirCanonical) : end;
                    // What begins with a colon or a + is the rest of a list, or a file of Yosys such as +/techmap.v.
                    var word = argument.AsSpan(start, end - start);
                    if (IsRooted(word) || (word is not ([] or ['/' or ':' or '+', ..]) && !word.Contains("://", StringComparison.Ordinal)
                        && (word.Contains('/') || option.EndsWith("-P", StringComparison.Ordinal) || option.EndsWith("--workdir=", StringComparison.Ordinal))))
                    {
                        paths.Add(new(option, start, end, isPathInDoubt));
                    }
                }
                isInDoubt = isText;
                option = "";
                i = Math.Max(end, i + 1);
            }
        }
    }

    // Where a path ends that can hold a blank or a colon: with the last word up to which it, or the folder it names, is there.
    // A new one ends with its first word that has an extension; an absolute one, which arrives changed, also before a word
    // with a .. or a //.
    private static int EndOfPath(string text, int start, int least, int to, bool isPlusarg, string folder)
    {
        var (found, last) = (0, 0);
        for (var at = Math.Max(least, start + 1); at <= Math.Min(to, start + LongestPath); at++)
        {
            if (at < to && !PathEnds.Contains(text[at]) && !(text[at] == '+' && isPlusarg))
            {
                continue;
            }
            var path = Path.Join(folder, text.AsSpan(start, at - start));
            var isInNextFolder = found > 0 && text.LastIndexOf('/', at - 1) is var slash && slash > found && IsThere(path[..^(at - slash)]);
            var isOther = last > 0 && folder.Length == 0 && (text.IndexOf("..", last, at - last, StringComparison.Ordinal) >= 0 || text.IndexOf("//", last, at - last, StringComparison.Ordinal) >= 0);
            if (IsThere(path) || isInNextFolder || (found == 0 && !isOther && HasExtension(path)))
            {
                found = at;
            }
            last = isOther ? last : at;
        }
        return found > 0 ? found : last > 0 ? last : to;
    }

    // As the system sees it: what stands before a .. is there too.
    private static bool IsThere(string path) =>
        path is ContainerWorkDir || (Path.Exists(path) && (path.LastIndexOf("/..", StringComparison.Ordinal) is var up && (up <= 0 || IsThere(path[..up]))));

    private static bool HasExtension(string path) => Path.GetExtension(path) is ['.', var first, ..] && char.IsAsciiLetter(first);

    // The length of the options at the start of a word, one after the other: a -P, the letter of another option in front
    // of an absolute path, the @ of a response file, or everything up to a value. The last one tells whether what follows is
    // in doubt.
    private static int OptionLength(ReadOnlySpan<char> word, out bool isInDoubt)
    {
        isInDoubt = false;
        for (var length = 0; ;)
        {
            var rest = word[length..];
            var next = IsRooted(rest) || QuoteLength(rest) > 0 ? 0
                : rest is ['@', .. var file] && AfterQuotes(file) is ['/', ..] ? 1
                : rest is ['-', 'P', ..] || (rest is ['-', var letter, .. var attached] && char.IsAsciiLetter(letter) && IsRooted(AfterQuotes(attached))) ? 2
                : ValueStart(rest);
            if (next == 0)
            {
                return length;
            }
            isInDoubt = rest[next - 1] is not ('=' or '@' or 'P' or 'o');
            length += next;
        }
    }

    // Where a value begins in a word: behind an "=" or what else IsBeforePath names, or 0. In a path, both belong to a name,
    // unless an absolute path follows.
    private static int ValueStart(ReadOnlySpan<char> word)
    {
        for (var i = 0; i < word.Length && !WordSeparators.Contains(word[i]) && word[i] != '/'; i++)
        {
            if (word[i] == '=' || IsBeforePath(word[i..], word[0] == '+'))
            {
                return i + 1;
            }
        }
        return 0;
    }

    // Whether an absolute path follows a character inside a word: an "=", a bracket, a sign of a shell such as a redirection,
    // the colon of a list such as rtl:lib or the + of a plusarg such as +incdir+rtl+lib.
    private static bool IsBeforePath(ReadOnlySpan<char> text, bool isPlusarg) =>
        (text[0] is '=' or '{' or '(' or '[' or '<' or '>' or '|' or '&' or '!' or '`' or ':' || (text[0] == '+' && isPlusarg))
        && !text[1..].StartsWith("//", StringComparison.Ordinal) && IsRooted(AfterQuotes(text[1..]));

    // The length of the mounted folder's own path where it stands in the text at this place, or 0. A blank in it ends no word.
    private static int MountedFolderLength(string text, int at, ContainerMount mount) =>
        new[] { mount.RootFull, mount.RootCanonical }.FirstOrDefault(root => string.Compare(text, at, root, 0, root.Length, HostPathComparison) == 0)?.Length ?? 0;

    // A path from the root of the file system or, as a shell writes it, from the home folder. A slash alone names none.
    private static bool IsRooted(ReadOnlySpan<char> value) =>
        value is ['~', '/', ..] || (value is ['/', ..] && value.TrimStart('/') is [var first, ..] && (char.IsLetterOrDigit(first) || first is '.' or '_'));

    // The length of the quote at the start of the text: " or ' or, escaped in a string of Verilog, \".
    private static int QuoteLength(ReadOnlySpan<char> text) => text is ['"' or '\'', ..] ? 1 : text is ['\\', '"', ..] ? 2 : 0;

    private static ReadOnlySpan<char> AfterQuotes(ReadOnlySpan<char> text)
    {
        while (QuoteLength(text) is > 0 and var length)
        {
            text = text[length..];
        }
        return text;
    }

    // For every quote in the text, where the next one like it closes, or -1. A quote closes at the end of a word or in
    // front of another that closes, so the ' of 8'hff and of bob's is none.
    private static int[] ClosingQuotes(string text)
    {
        var closing = new int[text.Length];
        var next = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var end = i + QuoteLength(text.AsSpan(i));
            closing[i] = next.GetValueOrDefault(text[i..end], -1);
            var isEscaped = text[i] != '\\' && i > 0 && text[i - 1] == '\\';
            if (end > i && !isEscaped && (end == text.Length || WordSeparators.Contains(text[end]) || next.ContainsValue(end)))
            {
                next[text[i..end]] = i;
            }
        }
        return closing;
    }

    private static string GetCanonicalPath(string path) => PathCanonicalizer.GetCanonicalPath(path);

    /// <summary>
    /// One path as the container sees it, or null for one that it cannot reach: outside the mounted folder, or impossible to
    /// resolve, such as one in a loop of symbolic links, which is not shown to stay inside.
    /// </summary>
    internal static string? ContainerPathOf(string path, ContainerMount mount)
    {
        try
        {
            if (!path.StartsWith('/'))
            {
                var full = Path.Join(mount.WorkingDirCanonical, path);
                var place = GetCanonicalPath(full);
                var isPlain = PathsEqual(place, Path.GetFullPath(full));
                return IsAtOrBelow(place, mount.RootCanonical) && (isPlain || !NamesAFile(path, full) || CanBeFollowed(full, mount)) ? path : null;
            }
            var end = path.EndsWith('/') ? "/" : "";
            if (IsContainerSpacePath(path, mount))
            {
                // Path.GetFullPath would read this path of the container as one of the host.
                return CollapseContainerPath(path) is { } collapsed ? collapsed + end : null;
            }
            var canonical = GetCanonicalPath(path);
            return PathsEqual(canonical, mount.RootCanonical) ? ContainerWorkDir + end
                : IsAtOrBelow(canonical, mount.RootCanonical) ? $"{ContainerWorkDir}/{canonical[WithTrailingSeparator(mount.RootCanonical).Length..]}{end}"
                : IsPathOfTheImage(path) ? path : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    // What every Linux has at the same place.
    private static bool IsPathOfTheImage(string path) =>
        path is "/dev/null" or "/dev/zero" or "/dev/urandom" or "/dev/stdout" or "/dev/stderr"
        || (Array.Exists(ImageFolders, folder => path.StartsWith(folder, StringComparison.Ordinal)) && !path.Contains("..", StringComparison.Ordinal));

    // Whether a relative word names a file: one that is there, or a name with an extension, such as out/top.json or rtl/*.v.
    // Any other can be a name of the design, such as cpu/u1, cpu/t:$mul or cpu/\u1.q.
    private static bool NamesAFile(string path, string full) =>
        IsThere(full) || (HasExtension(path) && !path.AsSpan().ContainsAny(":$\\["));

    // Whether the container can follow every link on the way to a place. One with an absolute target names a folder of the
    // host, and one that leads out of the mounted folder and back into it by the name of that folder leads nowhere there.
    private static bool CanBeFollowed(string path, ContainerMount mount)
    {
        if (string.Equals(path, mount.RootCanonical, StringComparison.Ordinal))
        {
            return true;
        }
        if (Path.GetDirectoryName(path) is not { } folder || !CanBeFollowed(folder, mount))
        {
            return false;
        }
        var canonicalFolder = GetCanonicalPath(folder);
        var place = Path.Join(canonicalFolder, Path.GetFileName(path));
        var target = new FileInfo(place).LinkTarget;
        return IsAtOrBelow(Path.GetFullPath(place), mount.RootCanonical)
            && (target == null || (!Path.IsPathRooted(target) && CanBeFollowed(Path.Join(canonicalFolder, target), mount)));
    }
}
