namespace ContainerExtension.Services.Docker;

/// <summary>
/// The folders that one run creates for its outputs. Most tools write only into folders that exist, so a run creates
/// the missing folder of every path its arguments name. Which of them name an output cannot be told from the arguments
/// alone: <c>top/u1/reg_q</c> in a Yosys script is a design object, <c>out/net</c> after <c>write_json</c> a file. So
/// the folders are created for all of them, and when the run has ended, disposing this takes back each folder that the
/// run created and that is still empty. A folder that another run of the session names as well stays until the last of
/// them has ended.
/// </summary>
internal sealed class OutputFolders : IDisposable
{
    private static readonly System.Threading.Lock Gate = new();

    // The folders that runs created and still use, each with the number of its uses.
    private static readonly Dictionary<string, int> Uses =
        new(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly List<string> _used = [];

    /// <summary>
    /// Creates <paramref name="folder"/> with every missing folder above it, for as long as the run lasts. The path is
    /// canonical, so that two spellings of a folder count as one.
    /// </summary>
    internal void Create(string folder)
    {
        lock (Gate)
        {
            foreach (var level in Levels(folder))
            {
                var isUsed = Uses.TryGetValue(level, out var uses);
                if (!isUsed && Directory.Exists(level))
                {
                    continue;
                }
                Directory.CreateDirectory(level);
                Uses[level] = uses + 1;
                _used.Add(level);
            }
        }
    }

    /// <summary>Creates <paramref name="folder"/> to stay, also when a run that ends later has created it.</summary>
    internal static void CreateToStay(string folder)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(folder);
            foreach (var level in Levels(folder))
            {
                Uses.Remove(level);
            }
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            // The deepest folder comes first, so that a folder is empty once the empty ones in it are gone.
            for (var i = _used.Count - 1; i >= 0; i--)
            {
                var level = _used[i];
                if (!Uses.TryGetValue(level, out var uses))
                {
                    continue;
                }
                if (uses > 1)
                {
                    Uses[level] = uses - 1;
                    continue;
                }
                Uses.Remove(level);
                RemoveIfEmpty(level);
            }
            _used.Clear();
        }
    }

    private static IEnumerable<string> Levels(string folder)
    {
        var levels = new Stack<string>();
        for (var level = Path.TrimEndingDirectorySeparator(folder); !string.IsNullOrEmpty(level); level = Path.GetDirectoryName(level))
        {
            levels.Push(level);
        }
        return levels;
    }

    private static void RemoveIfEmpty(string folder)
    {
        try
        {
            // The tool could have put a symbolic link in the place of the folder or of one above it; what that leads to
            // is not the run's to remove.
            if (string.Equals(PathCanonicalizer.GetCanonicalPath(folder), folder, StringComparison.Ordinal))
            {
                // Without the recursive flag this fails for a folder that holds anything, so no output can be lost.
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DockerExecutionException)
        {
            // It holds an output, is in use, or is gone already.
        }
    }
}
