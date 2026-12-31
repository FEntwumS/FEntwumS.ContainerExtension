using System.Text;
using static ContainerExtension.Services.Docker.DockerCommandBuilder;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// What becomes of the arguments of a tool on Windows: the code of release 1.2.10, line by line, since nobody has checked
/// a change to it on Windows. <see cref="UnixArguments"/> holds the rules for Linux and macOS.
/// </summary>
internal static class WindowsArguments
{
    /// <summary>
    /// The folders at or below the working directory that an argument names, with whether each is to stay after the run.
    /// </summary>
    internal static List<(string Folder, bool Stays)> OutputFolders(string arg, bool isDefinition, ContainerMount mount)
    {
        var outputFolders = new List<(string Folder, bool Stays)>();
        try
        {
            ReadOnlySpan<char> argSpan = arg.AsSpan();
            var segments = new List<string>(arg.Length / 10 + 2);
            int start = 0;
            bool inDoubleQuotes = false;
            bool inSingleQuotes = false;
            bool escaped = false;
            for (int idx = 0; idx < argSpan.Length; idx++)
            {
                char c = argSpan[idx];
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"' && !inSingleQuotes)
                {
                    inDoubleQuotes = !inDoubleQuotes;
                }
                else if (c == '\'' && !inDoubleQuotes)
                {
                    inSingleQuotes = !inSingleQuotes;
                }
                else if ((c == ' ' || (c == '=' && !Path.IsPathRooted(argSpan[start..idx]))) && !inDoubleQuotes && !inSingleQuotes)
                {
                    if (idx > start)
                    {
                        segments.Add(argSpan[start..idx].ToString());
                    }
                    start = idx + 1;
                }
            }
            if (argSpan.Length > start)
            {
                segments.Add(argSpan[start..].ToString());
            }

            foreach (var rawSeg in segments)
            {
                var segment = rawSeg.Trim('"', '\'', '\r', '\n', ' ');
                // An option, a plusarg such as +incdir+rtl/inc or a URL is no path.
                if (string.IsNullOrEmpty(segment) || segment.StartsWith('-') ||
                    (segment.StartsWith('+') && segment.IndexOf('+', 1) > 0) || segment.Contains("://", StringComparison.Ordinal))
                {
                    continue;
                }

                if (segment.Contains('/') || segment.Contains('\\'))
                {
                    var potentialPath = segment;
                    var dir = (potentialPath.EndsWith('/') || potentialPath.EndsWith('\\'))
                      ? potentialPath
                      : Path.GetDirectoryName(potentialPath);

                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        // A path OneWare already mapped while it prepared the command is in container form;
                        // its folder lies below the mounted folder on the host.
                        var absoluteDir = HostFolderOf(dir, mount);
                        if (absoluteDir == null)
                        {
                            continue;
                        }
                        // Only a folder at or below the working directory is created, the one folder a writing
                        // tool may write to; elsewhere in the project the tool could not write anyway.
                        // Containment is checked on the fully canonical candidate alone, not the lexical path:
                        // a path OneWare mapped to /workspace comes back below the project root and may be
                        // spelled differently from the working directory, and GetCanonicalPath resolves
                        // intermediate symlinks realpath-style (appending any not-yet-created leaf verbatim),
                        // so a checked-in symlinked ancestor (e.g. out -> /home/victim/.ssh) is exposed as an
                        // out-of-bound target here; ResolvePhysicalPath would leave it unresolved and let
                        // Directory.CreateDirectory follow it at the OS level.
                        var canonicalDir = GetCanonicalPath(absoluteDir);
                        // One that exists is named as well: it can be another run's, which would take it back.
                        if (IsAtOrBelow(canonicalDir, mount.WorkingDirCanonical))
                        {
                            // A value without a letter, such as 1/2.5, is a number.
                            outputFolders.Add((canonicalDir, isDefinition && segment.Any(char.IsLetter)));
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ContainerTelemetry.TrackError("DockerCommandBuilder", $"Workspace path scanner failed for '{arg}'", ex);
        }
        return outputFolders;
    }

    /// <summary>
    /// The argument as it arrives in the container. A path the container cannot reach goes to
    /// <paramref name="onOutside"/>, whose result takes its place.
    /// </summary>
    internal static string Deliver(string a, bool isWorkValue, bool isGhdlMakeOrElabOrRun, ContainerMount mount, Func<string, string> onOutside)
    {
        var workingDirFull = mount.WorkingDirFull;
        string mapped;
        if (isWorkValue)
        {
            var normalized = a.Replace('\\', '/');
            var libName = Path.GetFileName(normalized.TrimEnd('/'));
            var mappedLib = FindLibraryForDirectory(workingDirFull, normalized);
            mapped = !string.IsNullOrWhiteSpace(mappedLib) ? mappedLib : (string.IsNullOrWhiteSpace(libName) ? "work" : libName);
        }
        else if (isGhdlMakeOrElabOrRun && (a.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".vhdl", StringComparison.OrdinalIgnoreCase)))
        {
            var normalized = a.Replace('\\', '/');
            var baseName = Path.GetFileNameWithoutExtension(normalized);
            mapped = string.IsNullOrWhiteSpace(baseName) ? a : baseName;
        }
        else if (IsSinglePathArgument(a, out var prefix, out var pathPart))
        {
            mapped = prefix + MapPathToContainer(pathPart, mount, onOutside);
        }
        else if (a.Contains(' ') || a.Contains(';') || a.Contains(','))
        {
            mapped = MapCommandScriptPaths(a, mount, onOutside);
        }
        else
        {
            mapped = ShouldMapArgument(a) ? MapPathToContainer(a, mount, onOutside) : a;
        }
        return NormalizeSeparators(mapped);
    }

    public static bool ShouldMapArgument(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return false;
        }
        var span = arg.AsSpan();
        if (span.Contains("://".AsSpan(), StringComparison.Ordinal))
        {
            return false;
        }
        if (span.StartsWith("--workdir=".AsSpan(), StringComparison.Ordinal) || span.StartsWith("-P".AsSpan(), StringComparison.Ordinal))
        {
            return true;
        }
        if (Path.IsPathRooted(span) || span.ContainsAny('/', '\\'))
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// The mapper OneWare applies while it prepares the arguments, before the run is built. OneWare hands it the
    /// whole value of a path placeholder, which may be a quoted, space-separated list of paths; such a value is
    /// split as a script is. A path the container cannot reach stays as it is here, so that building the run
    /// finds it again and fails with every such path named once.
    /// </summary>
    internal static string MapPreparedPath(string value, ContainerMount mount)
    {
        ArgumentNullException.ThrowIfNull(mount);
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }
        if (!Path.IsPathRooted(value) && value.AsSpan().IndexOfAny('"', '\'') >= 0)
        {
            return MapCommandScriptPaths(value, mount, static outside => outside, stripOuterQuotes: false);
        }
        return MapPathToContainer(value, mount, static outside => outside);
    }

    /// <summary>
    /// Maps <paramref name="path"/> into the container for <paramref name="mount"/>. A path the container cannot
    /// reach goes to <paramref name="onOutside"/>, whose result takes its place.
    /// </summary>
    internal static string MapPathToContainer(string path, ContainerMount mount, Func<string, string> onOutside)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var prefix = "";
        var part = path;
        string? mapped;
        try
        {
            // In a rooted path, an "=" belongs to the name of a file or a folder.
            var eqIdx = Path.IsPathRooted(path) ? -1 : path.IndexOf('=');
            if (eqIdx > 0)
            {
                var optionPrefix = path[..(eqIdx + 1)];
                var suffix = path[(eqIdx + 1)..];
                if (!string.IsNullOrWhiteSpace(suffix) && (suffix.Contains('/') || suffix.Contains('\\') || Path.IsPathRooted(suffix) || optionPrefix.Equals("--workdir=", StringComparison.Ordinal)))
                {
                    // Special case for GHDL work library path passed to --work=
                    if (optionPrefix.Equals("--work=", StringComparison.OrdinalIgnoreCase) || optionPrefix.Equals("-work=", StringComparison.OrdinalIgnoreCase))
                    {
                        var normalized = suffix.Replace('\\', '/');
                        var libName = Path.GetFileName(normalized.TrimEnd('/'));
                        var mappedLib = FindLibraryForDirectory(mount.WorkingDirFull, normalized);
                        var finalLibName = !string.IsNullOrWhiteSpace(mappedLib) ? mappedLib : (string.IsNullOrWhiteSpace(libName) ? "work" : libName);
                        return optionPrefix + finalLibName;
                    }

                    prefix = optionPrefix;
                    part = suffix;
                }
            }

            if (prefix.Length == 0 && path.StartsWith("-P", StringComparison.Ordinal) && path.Length > 2 && !string.IsNullOrWhiteSpace(path[2..]))
            {
                prefix = "-P";
                part = path[2..];
            }

            mapped = MapPathToContainerInternal(part, mount);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A path that cannot be resolved, such as one in a loop of symbolic links, is not shown to stay inside.
            mapped = null;
        }
        return prefix + (mapped ?? onOutside(part));
    }

    private static string GetCanonicalPath(string path) => PathCanonicalizer.GetCanonicalPath(path);

    // Maps one path for the mount, or returns null for a path outside it. The mounted folder is the project root or
    // the working directory; the container starts in the working directory below /workspace.
    internal static string? MapPathToContainerInternal(string path, ContainerMount mount)
    {
        var rootCanonical = mount.RootCanonical;
        var rootNormalized = WithTrailingSeparator(rootCanonical);
        var workingDirCanonical = mount.WorkingDirCanonical;

        var osComparison = HostPathComparison;

        var normalizedPath = path.Replace('\\', '/');

        if (IsContainerSpacePath(normalizedPath, mount))
        {
            // Already a container-space path (/workspace/...). Collapse '.'/'..' and enforce containment so a
            // crafted "/workspace/../etc/passwd" cannot escape the bind mount. Do NOT use Path.GetFullPath here;
            // it would re-anchor this Linux container path against the host OS root.
            return CollapseContainerPath(normalizedPath);
        }

        var isRelative = !Path.IsPathRooted(path);
        var fullPath = GetCanonicalPath(isRelative ? Path.Combine(workingDirCanonical, path) : path);
        var insideMount = fullPath.StartsWith(rootNormalized, osComparison) || fullPath.Equals(rootCanonical, osComparison);

        // The container starts in the working directory, so a relative path that stays in the mounted folder names the
        // same file there, and the tool's messages name it as the caller passed it. A path through a symbolic link
        // keeps its resolved form below, since the target of an absolute link does not exist inside the container.
        if (isRelative && insideMount
            && fullPath.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(workingDirCanonical, normalizedPath))), osComparison))
        {
            return normalizedPath;
        }

        if (fullPath.StartsWith(rootNormalized, osComparison))
        {
            var relativePath = fullPath[rootNormalized.Length..].Replace('\\', '/');
            return $"{ContainerWorkDir}/{relativePath}";
        }
        if (fullPath.Equals(rootCanonical, osComparison))
        {
            return ContainerWorkDir;
        }

        // Prevent directory traversal outside workspace
        if (Path.IsPathRooted(path) && !path.Contains("..") &&
            (string.Equals(path, "/dev/null", StringComparison.Ordinal) ||
             string.Equals(path, "/dev/zero", StringComparison.Ordinal) ||
             string.Equals(path, "/dev/urandom", StringComparison.Ordinal) ||
             path.StartsWith("/bin/", StringComparison.Ordinal) ||
             path.StartsWith("/usr/bin/", StringComparison.Ordinal) ||
             path.StartsWith("/lib/", StringComparison.Ordinal) ||
             path.StartsWith("/lib64/", StringComparison.Ordinal)))
        {
            return path.Replace('\\', '/');
        }
        return null;
    }

    private static string NormalizeSeparators(string val)
    {
        if (string.IsNullOrEmpty(val)) return val;
        var hasCr = val.Contains('\r');
        var hasBackslash = val.Contains('\\');
        if (!hasCr && !hasBackslash) return val;
        var result = val;
        if (hasCr) result = result.Replace("\r", "", StringComparison.Ordinal);
        if (hasBackslash) result = result.Replace('\\', '/');
        return result;
    }

    /// <summary>
    /// Maps the paths in <paramref name="script"/> for <paramref name="mount"/>. A script wrapped in quotes as a whole
    /// is unwrapped first, unless <paramref name="stripOuterQuotes"/> is false: a list of quoted paths, such as
    /// <c>"a.v" "b.v"</c>, starts and ends with a quote without being wrapped.
    /// </summary>
    internal static string MapCommandScriptPaths(string script, ContainerMount mount, Func<string, string> onOutside, bool stripOuterQuotes = true)
    {
        if (string.IsNullOrWhiteSpace(script)) return script;

        var trimmedScript = script;
        var leadingQuotes = new List<char>();
        var trailingQuotes = new List<char>();

        while (stripOuterQuotes && trimmedScript.Length >= 2)
        {
            if (trimmedScript.StartsWith('"') && trimmedScript.EndsWith('"'))
            {
                leadingQuotes.Add('"');
                trailingQuotes.Add('"');
                trimmedScript = trimmedScript[1..^1];
            }
            else if (trimmedScript.StartsWith('\'') && trimmedScript.EndsWith('\''))
            {
                leadingQuotes.Add('\'');
                trailingQuotes.Add('\'');
                trimmedScript = trimmedScript[1..^1];
            }
            else
            {
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(trimmedScript)) return script;

        var sb = new StringBuilder();
        var span = trimmedScript.AsSpan();
        int start = 0;
        bool inDoubleQuotes = false;
        bool inSingleQuotes = false;
        bool escaped = false;

        for (int idx = 0; idx < span.Length; idx++)
        {
            char c = span[idx];
            if (escaped)
            {
                escaped = false;
            }
            else if (c == '\\')
            {
                escaped = true;
            }
            else if (c == '"' && !inSingleQuotes)
            {
                inDoubleQuotes = !inDoubleQuotes;
            }
            else if (c == '\'' && !inDoubleQuotes)
            {
                inSingleQuotes = !inSingleQuotes;
            }
            else if ((c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == ';' || c == ',' || (c == '=' && !Path.IsPathRooted(span[start..idx])))
                && !inDoubleQuotes && !inSingleQuotes)
            {
                if (idx > start)
                {
                    var part = span[start..idx].ToString();
                    sb.Append(MapSingleScriptSegment(part, mount, onOutside));
                }
                sb.Append(c);
                start = idx + 1;
            }
        }
        if (span.Length > start)
        {
            var part = span[start..].ToString();
            sb.Append(MapSingleScriptSegment(part, mount, onOutside));
        }

        var result = sb.ToString();
        if (leadingQuotes.Count > 0)
        {
            var finalSb = new StringBuilder(result.Length + leadingQuotes.Count * 2);
            for (int i = 0; i < leadingQuotes.Count; i++)
            {
                finalSb.Append(leadingQuotes[i]);
            }
            finalSb.Append(result);
            for (int i = trailingQuotes.Count - 1; i >= 0; i--)
            {
                finalSb.Append(trailingQuotes[i]);
            }
            return finalSb.ToString();
        }
        return result;
    }

    private static string MapSingleScriptSegment(string segment, ContainerMount mount, Func<string, string> onOutside)
    {
        if (string.IsNullOrWhiteSpace(segment)) return segment;

        var trimmed = segment.Trim('"', '\'', ';', ',');
        if (ShouldMapArgument(trimmed))
        {
            var mapped = MapPathToContainer(trimmed, mount, onOutside);
            var idx = segment.IndexOf(trimmed, StringComparison.Ordinal);
            if (idx >= 0)
            {
                var prefix = segment[..idx];
                var suffix = segment[(prefix.Length + trimmed.Length)..];
                return prefix + mapped + suffix;
            }
        }
        return segment;
    }

    private static bool IsSinglePathArgument(string arg, out string prefix, out string pathPart)
    {
        prefix = "";
        pathPart = arg;

        if (string.IsNullOrWhiteSpace(arg))
        {
            return false;
        }
        if (Path.IsPathRooted(arg) || arg.StartsWith("~/", StringComparison.Ordinal) || arg.StartsWith("~\\", StringComparison.Ordinal))
        {
            return true;
        }

        var eqIdx = arg.IndexOf('=');
        if (eqIdx > 0)
        {
            var p = arg[..(eqIdx + 1)];
            var s = arg[(eqIdx + 1)..];
            if (p.Equals("--work=", StringComparison.OrdinalIgnoreCase) || p.Equals("-work=", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (Path.IsPathRooted(s) || s.StartsWith("~/", StringComparison.Ordinal) || s.StartsWith("~\\", StringComparison.Ordinal))
            {
                prefix = p;
                pathPart = s;
                return true;
            }
        }

        if (arg.StartsWith("-P", StringComparison.Ordinal) && arg.Length > 2)
        {
            var s = arg[2..];
            if (Path.IsPathRooted(s) || s.StartsWith("~/", StringComparison.Ordinal) || s.StartsWith("~\\", StringComparison.Ordinal))
            {
                prefix = "-P";
                pathPart = s;
                return true;
            }
        }
        if (arg.StartsWith("-o", StringComparison.Ordinal) && arg.Length > 2)
        {
            var s = arg[2..];
            if (Path.IsPathRooted(s) || s.StartsWith("~/", StringComparison.Ordinal) || s.StartsWith("~\\", StringComparison.Ordinal))
            {
                prefix = "-o";
                pathPart = s;
                return true;
            }
        }

        return false;
    }
}
