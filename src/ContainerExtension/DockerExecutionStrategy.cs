using System.Buffers;
using System.Collections.Concurrent;
using Avalonia.Media;
using System.Diagnostics;
using System.Globalization;
using Docker.DotNet;
using Docker.DotNet.Models;
using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;
using ContainerExtension.Services.Docker;
using static ContainerExtension.Services.Docker.DockerToolConsole;

using System.Text.RegularExpressions;

namespace ContainerExtension;

public sealed class DockerExecutionException : Exception
{
    public DockerExecutionException(string message) : base(message) { }
    public DockerExecutionException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Core engine responsible for redirecting OneWare tool execution commands into isolated Docker containers.
/// Handles runtime daemon connection, telemetry tracing, volume mounting, and pipeline I/O streaming.
/// </summary>
public sealed partial class DockerExecutionStrategy : IToolExecutionStrategy, IDisposable
{
    private const string ToolKey = "DockerExecutionStrategy";

    private static readonly System.Diagnostics.ActivitySource DockerActivitySource = new("OneWare.ContainerExtension");

    [GeneratedRegex(@"(?<=://)[^/\s@]+:[^/\s@]+(?=@)", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UriCredentialsRegex();

    // Characters a shell would read in a runtime path left unquoted. The backslash and the parentheses of a
    // Windows path, such as C:\Program Files (x86)\..., are allowed, since every command quotes the path.
    private static readonly SearchValues<char> DisallowedPathChars = SearchValues.Create(";&|<>*?[]{}$'\"#~`!\t\n\r");

    private Uri? _daemonUri;

    private readonly ISettingsService _settingsService;
    private readonly IServiceProvider _serviceProvider;
    private DockerClient? _client;

    private DockerConnectionProvider? _connectionProvider;
    private DockerImageManager? _imageManager;
    private DockerContainerManager? _containerManager;

    private DockerConnectionProvider ConnectionProvider => _connectionProvider!;
    private DockerImageManager ImageManager => _imageManager!;
    private DockerContainerManager ContainerManager => _containerManager!;

    private readonly CancellationTokenSource _strategyCts = new();
    private int _disposed;

    // Background runs started via StartProcess, keyed by the opaque handle handed back to the caller. Each
    // value is that run's CancellationTokenSource (linked to _strategyCts) so StopProcess and Dispose can
    // cancel it. Membership is the liveness signal: a run removes its own entry when it finishes, so a key
    // present in this map means "still running".
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _backgroundRuns = new();

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            throw new ObjectDisposedException(nameof(DockerExecutionStrategy));
        }
    }

    internal DockerClient Client => _client!;

    /// <summary>The container engine the connection leads to, or an empty string when none was found.</summary>
    public string DetectedRuntime => _detectedRuntime;

    /// <summary>What to do while no engine answers, and what becomes of a run until then.</summary>
    internal string UnreachableHint =>
        (DetectedRuntime.Length == 0
            ? "No container engine was found. Start or install one, such as Docker Desktop, OrbStack or Podman."
            : $"The {DetectedRuntime} daemon does not answer. Start it.")
        + (_settingsService.SafeGetSetting(ContainerExtensionModule.AllowNativeFallbackSetting, false)
            ? " Until then, tools run on this machine where they are installed."
            : " Until then, a tool that runs in a container fails.");

    private string _detectedRuntime = "";
    private readonly Task _initTask;
    private readonly DockerToolConsole _console = new();
    private ContainerRunner? _runner;
    private readonly NativeFallbackExecutor _nativeFallback;

    // Whether a daemon answered the version request of the current connection. Written last when a connection is
    // adopted, so a reader that sees true sees the whole connection.
    private bool _daemonAnswered;
    // The setting Custom Daemon Socket that the current connection was built from.
    private string _socketSetting = "";
    // Serializes building the connection anew before a run.
    private readonly SemaphoreSlim _reconnectGate = new(1, 1);
    // Connections that a newer one replaced. A run in flight may still use one, so they live as long as the strategy.
    private readonly ConcurrentQueue<Services.Docker.DockerConnectionFactory.Connection> _replacedConnections = new();

    /// <summary>
    /// Where a foreground run's output and errors go when the caller passes no handler for them.
    /// Replaceable so tests can observe it without a running host.
    /// </summary>
    internal IHostRunFeedback HostFeedback { get; set; }

    internal async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        await _initTask.WaitAsync(ct).ConfigureAwait(false);
    }

    public DockerExecutionStrategy(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _settingsService = serviceProvider.Resolve<ISettingsService>();
        _nativeFallback = new NativeFallbackExecutor(_settingsService, _console);
        HostFeedback = new OneWareRunFeedback(serviceProvider);
        _initTask = Task.Run(InitializeInternalAsync, _strategyCts.Token);
    }

    // Delegates the daemon bootstrap to DockerConnectionFactory, then adopts the resulting client + managers
    // and arms the container reaper. On failure the factory returns a connection with a null client (having
    // logged the fault), leaving the strategy in the offline state ExecuteAsync already handles.
    private async Task InitializeInternalAsync()
    {
        var conn = await Services.Docker.DockerConnectionFactory.CreateAsync(_settingsService, _strategyCts.Token).ConfigureAwait(false);
        AdoptConnection(conn, ContainerReaper.TryArm);
    }

    // Adopts the connection's client and managers, arms the container reaper and creates the runner. A fault
    // while arming (registering the Ctrl-C handler can throw) or creating leaves the strategy offline, as a
    // failed connect does, instead of faulting the initialization every run awaits. The arming is a parameter
    // so a test can make it fail.
    internal void AdoptConnection(Services.Docker.DockerConnectionFactory.Connection conn, Func<DockerClient, bool> armReaper)
    {
        _detectedRuntime = conn.DetectedRuntime;
        _daemonUri = conn.DaemonUri;
        _client = conn.Client;
        _connectionProvider = conn.ConnectionProvider;
        _imageManager = conn.ImageManager;
        _containerManager = conn.ContainerManager;
        _socketSetting = conn.SocketSetting;
        if (_client == null) return;
        try
        {
            armReaper(_client);
            _runner = new ContainerRunner(_client, _settingsService, _console, _daemonUri!);
            Volatile.Write(ref _daemonAnswered, conn.DaemonAnswered);
        }
        catch (Exception ex)
        {
            ContainerReaper.Disarm(_client);
            _connectionProvider?.Dispose();
            _client.Dispose();
            _client = null;
            ContainerTelemetry.TrackError("DockerExecutionStrategy", "Asynchronous daemon connection initialization failed", ex);
        }
    }

    // Before a run, a ping or a refresh of the dashboard: when the connection built at startup failed, or no daemon
    // answered its version request, build it anew, so that a daemon started after OneWare is reached without a
    // restart, with the API version it speaks. Such a connection replaces the current one only when it is better: a
    // client where there was none, or one whose daemon answered. When the setting of the socket has changed, the
    // connection to the new address replaces the current one in any case, so that no run goes to the old engine.
    internal async Task EnsureConnectedAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        if (Volatile.Read(ref _daemonAnswered) && !SocketSettingChanged())
        {
            return;
        }
        // Linked to the strategy, so that Dispose stops a connection being built and every caller waiting for one.
        using var buildCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _strategyCts.Token);
        var token = buildCts.Token;
        await _reconnectGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var otherSocket = SocketSettingChanged();
            if (Volatile.Read(ref _daemonAnswered) && !otherSocket)
            {
                return;
            }
            var conn = await Services.Docker.DockerConnectionFactory.CreateAsync(_settingsService, token).ConfigureAwait(false);
            var better = conn.Client != null && (_client == null || conn.DaemonAnswered);
            if (!(better || otherSocket) || token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
            {
                DisposeConnection(conn);
                token.ThrowIfCancellationRequested();
                return;
            }
            ReplaceConnection(conn);
        }
        finally
        {
            _reconnectGate.Release();
        }
    }

    private bool SocketSettingChanged() => !string.Equals(
        Volatile.Read(ref _socketSetting), Services.Docker.DockerConnectionFactory.SocketSettingOf(_settingsService), StringComparison.Ordinal);

    // Makes a newly built connection the current one, also one without a client, as after a failed start. The connection
    // it replaces is kept, not disposed, since a run in flight may still use its client; the teardown on exit moves to
    // the new client without reaping.
    private void ReplaceConnection(Services.Docker.DockerConnectionFactory.Connection conn)
    {
        var client = conn.Client;
        ContainerRunner? runner = null;
        try
        {
            if (client != null)
            {
                runner = new ContainerRunner(client, _settingsService, _console, conn.DaemonUri!);
                ContainerReaper.HandOver(_client, client);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ContainerReaper.Disarm(client);
            DisposeConnection(conn);
            ContainerTelemetry.TrackError("DockerExecutionStrategy", "Daemon reconnection failed", ex);
            return;
        }
        var replaced = new Services.Docker.DockerConnectionFactory.Connection(_detectedRuntime, _daemonUri, _client, _connectionProvider, _imageManager, _containerManager);
        _detectedRuntime = conn.DetectedRuntime;
        _daemonUri = conn.DaemonUri;
        _connectionProvider = conn.ConnectionProvider;
        _imageManager = conn.ImageManager;
        _containerManager = conn.ContainerManager;
        _runner = runner;
        _client = client;
        if (replaced.Client != null)
        {
            _replacedConnections.Enqueue(replaced);
        }
        Volatile.Write(ref _daemonAnswered, conn.DaemonAnswered);
        Volatile.Write(ref _socketSetting, conn.SocketSetting);
    }

    private static void DisposeConnection(Services.Docker.DockerConnectionFactory.Connection conn)
    {
        conn.ImageManager?.Dispose();
        conn.ContainerManager?.Dispose();
        conn.ConnectionProvider?.Dispose();
        conn.Client?.Dispose();
    }

    // Read at every call, as every other setting is, so a changed Container Runtime Path applies to the next
    // terminal command and the next copied command without a restart. The path is returned as configured:
    // each command that uses it quotes it for its shell (DockerRunCommandFormatter).
    public string GetRuntimePath()
    {
        var p = _settingsService.SafeGetSetting(ContainerExtensionModule.DockerRuntimePathSetting, "");
        if (string.IsNullOrWhiteSpace(p))
        {
            return "docker";
        }
        if (p.StartsWith('-') || p.AsSpan().ContainsAny(DisallowedPathChars))
        {
            throw new DockerExecutionException("Disallowed characters or format detected in container runtime path.");
        }
        return p;
    }

    // A command of the container runtime for the terminal, at the configured path and for the engine that the next run
    // uses, also right after a change of the socket. Left to itself, the runtime follows its context or DOCKER_HOST,
    // which can name another engine.
    internal async Task<string> RuntimeCommandAsync(CommandShell shell, string[] arguments, CancellationToken ct)
    {
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        return DockerRunCommandFormatter.RuntimeCommand(GetRuntimePath(), shell, _daemonUri is { } daemon
            ? ["--host", Services.Docker.DockerConnectionFactory.HostOption(daemon), .. arguments]
            : arguments);
    }

    // The pull behind a button of the dashboard, for the platform a run asks for. It goes through the runtime and not
    // through the daemon's API, since only the runtime sends the login it has stored for a private registry.
    internal string[] PullArguments(string image) => ImagePull.PlatformOf(_settingsService) is { } platform
        ? ["pull", "--platform", platform, image]
        : ["pull", image];

    public Dictionary<string, string> GetActiveSettingsSummary()
    {
        return new Dictionary<string, string>(16, StringComparer.Ordinal)
        {
            [ContainerExtensionModule.SettingsKeyImage] = _settingsService.SafeGetSetting(ContainerExtensionModule.DefaultImageSetting, ContainerExtensionModule.FallbackImage),
            [ContainerExtensionModule.SettingsKeyPullPolicy] = _settingsService.SafeGetSetting(ContainerExtensionModule.PullPolicySetting, "if-not-present"),
            [ContainerExtensionModule.SettingsKeyPlatform] = _settingsService.SafeGetSetting(ContainerExtensionModule.PlatformSetting, "auto"),
            [ContainerExtensionModule.SettingsKeyMemory] = _settingsService.SafeGetSetting(ContainerExtensionModule.MemoryLimitSetting, 0.0) is var m && m > 0 ? $"{m:N0} MB" : "No limit",
            [ContainerExtensionModule.SettingsKeyCpu] = _settingsService.SafeGetSetting(ContainerExtensionModule.CpuLimitSetting, 0.0) is var c && c > 0 ? string.Create(CultureInfo.InvariantCulture, $"{c:0.#} cores") : "No limit",
            [ContainerExtensionModule.SettingsKeyTimeout] = _settingsService.SafeGetSetting(ContainerExtensionModule.TimeoutSetting, 0.0) is var t && t > 0 ? $"{t:N0} min" : "None",
            [ContainerExtensionModule.SettingsKeyNetwork] = _settingsService.SafeGetSetting(ContainerExtensionModule.NetworkModeSetting, "bridge"),
            [ContainerExtensionModule.SettingsKeyAutoRemove] = _settingsService.SafeGetSetting(ContainerExtensionModule.AutoRemoveSetting, true) ? "On" : "Off",
            [ContainerExtensionModule.SettingsKeyLogLevel] = _settingsService.SafeGetSetting(ContainerExtensionModule.LogLevelSetting, "Errors Only"),
            [ContainerExtensionModule.SettingsKeyTimestamps] = _settingsService.SafeGetSetting(ContainerExtensionModule.ShowTimestampsSetting, true) ? "On" : "Off",
            [ContainerExtensionModule.SettingsKeyNamePrefix] = _settingsService.SafeGetSetting(ContainerExtensionModule.ContainerNamePrefixSetting, "containerextension-") is var n && string.IsNullOrWhiteSpace(n) ? "(none)" : n,
            [ContainerExtensionModule.SettingsKeyExtraLabels] = _settingsService.SafeGetSetting(ContainerExtensionModule.ExtraFlagsSetting, "") is var e && string.IsNullOrWhiteSpace(e) ? "None" : e,
            [ContainerExtensionModule.SettingsKeyDashboardRefresh] = _settingsService.SafeGetSetting(ContainerExtensionModule.DashboardRefreshSetting, "Manual"),
            [ContainerExtensionModule.SettingsKeyRetention] = _settingsService.SafeGetSetting(ContainerExtensionModule.TelemetryRetentionSetting, "25"),
            [ContainerExtensionModule.SettingsKeyRuntimePath] = _settingsService.SafeGetSetting(ContainerExtensionModule.DockerRuntimePathSetting, "") is var r && string.IsNullOrWhiteSpace(r) ? "docker (PATH)" : r,
            [ContainerExtensionModule.SettingsKeyBypassNamedPipeCheck] = _settingsService.SafeGetSetting(ContainerExtensionModule.BypassNamedPipeCheckSetting, false) ? "Bypassed" : "Active",
            [ContainerExtensionModule.SettingsKeyAllowNativeFallback] = _settingsService.SafeGetSetting(ContainerExtensionModule.AllowNativeFallbackSetting, false) ? "Enabled" : "Disabled"
        };
    }

    public string GetDefaultImage()
    {
        var image = _settingsService.SafeGetSetting(ContainerExtensionModule.DefaultImageSetting, "");
        return string.IsNullOrWhiteSpace(image) ? ContainerExtensionModule.FallbackImage : image;
    }

    public async Task PrePullImageAsync(string image, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        try
        {
            await _client!.Images.InspectImageAsync(image, ct).ConfigureAwait(false);
            return;
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { /* Image not found locally, proceed to pull */ }

        // Pulls only what a run would pull: nothing under the policy never, and no build-only image.
        var pullPolicy = _settingsService.SafeGetSetting<string>(ContainerExtensionModule.PullPolicySetting, "if-not-present");
        if (!ContainerRunner.ShouldPull(image, pullPolicy, imageExistsLocally: false))
        {
            return;
        }

        // Tried once: where the platform of the setting is refused, the run pulls without it and tells the user.
        await ImagePull.PullAsync(Client, image, ImagePull.PlatformOf(_settingsService), null, ct).ConfigureAwait(false);
    }

    // The template uses the system info that a run or the Container Dashboard last read. Before any has been
    // read the runtime counts as rootful, so the template keeps the host uid:gid.
    public string GenerateDockerRunCommand()
        => Services.Docker.DockerRunCommandFormatter.Generate(
            _settingsService, GetRuntimePath(), GetDefaultImage(),
            isRootless: Services.Docker.DockerConnectionProvider.IsRootless(_connectionProvider?.CachedSystemInfo));

    // The exact docker run command from the most recent execution this session, with REAL env values and
    // paths (unmasked). Kept in memory only — never logged or persisted — so the dashboard can copy a
    // verbatim, runnable command to the clipboard while the on-disk telemetry log stays scrubbed.
    internal string? LastRawDockerRunCommand { get; private set; }

    private static readonly System.Threading.Lock WeakProcessLock = new();

    public WeakReference<Process> StartWeakProcess(ToolCommand command)
    {
        lock (WeakProcessLock)
        {
            var runCts = new CancellationTokenSource();

            var dummyProcess = new Process();
            dummyProcess.StartInfo = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "ping" : "sleep",
                Arguments = OperatingSystem.IsWindows() ? "127.0.0.1 -n 86400" : "86400",
                CreateNoWindow = true,
                UseShellExecute = false
            };
            dummyProcess.EnableRaisingEvents = true;
            dummyProcess.Exited += (s, e) =>
            {
                try
                {
                    runCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Exception is intentionally ignored because runCts may have already been disposed when container execution finishes naturally.
                }
            };

            try
            {
                dummyProcess.Start();
            }
            catch (Exception ex)
            {
                ContainerTelemetry.TrackError("DockerExecutionStrategy", "Failed to start dummy process in StartWeakProcess", ex);
                // The sentinel never started, so the returned dummy's Exited event can no longer relay a
                // kill into runCts. Cancel here so killing the replacement cannot leave the container
                // running with its only host cancellation handle severed.
                try { runCts.Cancel(); } catch (ObjectDisposedException) { /* already finished */ }
                try { dummyProcess.Dispose(); } catch { /* original handle is being discarded */ }
                dummyProcess = new Process();
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await ExecuteCoreAsync(command, runCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    try
                    {
                        ContainerTelemetry.TrackError("DockerExecutionStrategy", "StartWeakProcess task crashed", ex, command.Executable);
                        var errMsg = $"[ERROR] Execution of background task '{command.Executable}' failed: {ex.Message}";
                        SafeInvoke(() =>
                        {
                            (command.ErrorHandler ?? command.OutputHandler)?.Invoke(errMsg);
                        });
                    }
                    catch (Exception)
                    {
                        // Exception is intentionally ignored because error handling failure during shutdown/crash is non-critical.
                    }
                }
                finally
                {
                    try
                    {
                        if (!dummyProcess.HasExited)
                        {
                            dummyProcess.Kill(true);
                        }
                    }
                    catch (Exception)
                    {
                        // Exception is intentionally ignored because dummy process may have already exited.
                    }
                    try
                    {
                        runCts.Dispose();
                    }
                    catch (Exception)
                    {
                        // Exception is intentionally ignored because token source disposal errors are non-critical.
                    }
                }
            }, CancellationToken.None);

            return new WeakReference<Process>(dummyProcess);
        }
    }

    /// <summary>
    /// Starts <paramref name="command"/> as a tracked, long-running background container run and returns an
    /// opaque handle. Unlike <see cref="StartWeakProcess(ToolCommand)"/> (which exposes a host sentinel
    /// <see cref="Process"/>), a Docker run has no host process, so the run is tracked by handle: cancel it
    /// with <see cref="StopProcess(Guid)"/> or query it with <see cref="IsProcessRunning(Guid)"/>. The run
    /// removes its own entry when it completes.
    /// </summary>
    public Guid StartProcess(ToolCommand command)
    {
        ThrowIfDisposed();

        var handle = Guid.NewGuid();
        // Linked to the strategy token so Dispose (which cancels _strategyCts) tears down in-flight runs.
        var runCts = CancellationTokenSource.CreateLinkedTokenSource(_strategyCts.Token);
        _backgroundRuns[handle] = runCts;

        _ = Task.Run(async () =>
        {
            try
            {
                await ExecuteCoreAsync(command, runCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                try
                {
                    ContainerTelemetry.TrackError("DockerExecutionStrategy", "StartProcess background task crashed", ex, command.Executable);
                    var errMsg = $"[ERROR] Execution of background task '{command.Executable}' failed: {ex.Message}";
                    SafeInvoke(() =>
                    {
                        (command.ErrorHandler ?? command.OutputHandler)?.Invoke(errMsg);
                    });
                }
                catch (Exception)
                {
                    // Exception is intentionally ignored because error handling failure during shutdown/crash is non-critical.
                }
            }
            finally
            {
                // Removing the entry marks the run as finished; the disposer of runCts is always this task's
                // finally, so StopProcess only ever cancels (never disposes) and no double-dispose can occur.
                _backgroundRuns.TryRemove(handle, out _);
                try
                {
                    runCts.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Exception is intentionally ignored because the source may already be disposed during shutdown.
                }
            }
        }, CancellationToken.None);

        return handle;
    }

    /// <summary>
    /// Stops a background run previously started with <see cref="StartProcess(ToolCommand)"/> by cancelling
    /// its token; the run then tears its container down cooperatively. Returns <c>true</c> if a live run was
    /// found for <paramref name="handle"/>, otherwise <c>false</c>.
    /// </summary>
    public bool StopProcess(Guid handle)
    {
        if (!_backgroundRuns.TryRemove(handle, out var runCts))
        {
            return false;
        }

        try
        {
            runCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The background run completed and disposed its own CTS between the TryRemove and this Cancel.
        }
        return true;
    }

    /// <summary>
    /// Returns whether a background run started with <see cref="StartProcess(ToolCommand)"/> is still
    /// tracked for <paramref name="handle"/>. A completed or stopped run is no longer tracked.
    /// </summary>
    public bool IsProcessRunning(Guid handle) => _backgroundRuns.ContainsKey(handle);

    public string GetStrategyName() => "Docker Container (DotNet API)";

    public string GetStrategyKey() => ToolKey;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // Cancel any tracked background runs before tearing down the strategy CTS they are linked to. Each
        // run's own finally disposes its CTS and removes its entry, so here we only cancel (guarded against a
        // run that just finished and disposed its CTS).
        foreach (var handle in _backgroundRuns.Keys)
        {
            if (_backgroundRuns.TryRemove(handle, out var runCts))
            {
                try
                {
                    runCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Exception is intentionally ignored because the run disposed its own CTS as it completed.
                }
            }
        }

        try
        {
            _strategyCts.Cancel();
            _strategyCts.Dispose();
        }
        catch
        {
            // Ignore cancel/dispose errors
        }

        // A connection being built stops with the cancellation above; wait until it is done, so that it is not taken
        // over after the connections below are released.
        if (!_reconnectGate.Wait(TimeSpan.FromSeconds(5), CancellationToken.None))
        {
            ContainerTelemetry.TrackError("DockerExecutionStrategy", "A daemon connection was still being built when the strategy was disposed", null);
        }

        // Reap the tracked containers and release the process-exit hooks, before any client is disposed. The owner is
        // a replaced client when the last connection has none.
        ContainerReaper.Disarm(_client);
        foreach (var replaced in _replacedConnections)
        {
            ContainerReaper.Disarm(replaced.Client);
        }

        _imageManager?.Dispose();
        _containerManager?.Dispose();
        _connectionProvider?.Dispose();
        _client?.Dispose();
        while (_replacedConnections.TryDequeue(out var replaced))
        {
            DisposeConnection(replaced);
        }
        _reconnectGate.Dispose();
        ContainerTelemetry.Shutdown();
    }

    public async IAsyncEnumerable<string> StreamContainerLogsAsync(string containerId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await foreach (var log in ContainerManager.StreamContainerLogsAsync(containerId, ct).ConfigureAwait(false))
        {
            yield return log;
        }
    }

    /// <summary>
    /// The hint lines a failed run adds below its error line, chosen by the failure's message and type, and for a
    /// daemon on a Windows named pipe by a connect that gave up.
    /// </summary>
    internal static string FailureHints(Exception ex, string image, bool namedPipe = false)
    {
        var hints = "";
        // A registry that refuses a pull says "pull access denied", which says nothing about local permissions.
        var refusedPull = ex.Message.Contains("pull access denied", StringComparison.OrdinalIgnoreCase);
        var noSuchImage = ex.Message.Contains("No such image", StringComparison.OrdinalIgnoreCase);
        var notFoundLocally = ex.Message.Contains("not found locally", StringComparison.OrdinalIgnoreCase);
        if ((refusedPull || noSuchImage || notFoundLocally) && ContainerExtensionModule.IsBuildOnlyImage(image))
        {
            // No registry has this image, so neither a pull nor a login can bring it.
            hints += $"\n  Hint: The image '{image}' is built locally and is on no registry. Build it with Build Local Image in the Container Dashboard.";
        }
        else
        {
            if (noSuchImage)
            {
                hints += $"\n  Hint: Run 'docker pull {image}' to cache the image locally.";
            }
            if (refusedPull)
            {
                hints += $"\n  Hint: The image '{image}' does not exist on Docker Hub or requires authentication.";
            }
        }
        // The wording of Docker, of Docker with the containerd image store and of Podman.
        if (ex.Message.Contains("no matching manifest for", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("no match for platform in manifest", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("no image found in manifest list for architecture", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("no image found in image index for architecture", StringComparison.OrdinalIgnoreCase))
        {
            hints += $"\n  Hint: The image '{image}' is not published for the processor of this machine. In the settings, under Binary Management > Container Engine, set Image Platform to a platform it is published for, on a Mac with an Apple chip usually linux/amd64, and run the tool again.";
        }
        if (ex.Message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
            (!refusedPull && ex.Message.Contains("access denied", StringComparison.OrdinalIgnoreCase)) ||
            ex is UnauthorizedAccessException ||
            (ex is System.Net.Sockets.SocketException sex && (sex.SocketErrorCode == System.Net.Sockets.SocketError.AccessDenied || sex.NativeErrorCode == 13)))
        {
            hints += $"\n  Hint: A permission error was encountered. Ensure the current user has read/write permissions to the Docker socket, or add the user to the 'docker' group.";
        }
        if (ex.Message.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
        {
            hints += $"\n  Hint: A host port conflict was detected. Please check if another container or service is using the same port, or configure a different host port mapping.";
        }
        // With Bypass Named Pipe Security Check on, a pipe that nobody serves is only found by the connect, which
        // gives up with a TimeoutException, as when Docker Desktop is not running.
        if (namedPipe && IsConnectTimeout(ex))
        {
            hints += "\n  Hint: No process serves the Docker named pipe. Start Docker Desktop, or the container runtime that should serve the pipe, and try again.";
        }
        return hints;
    }

    // Whether the failure, or one it wraps, is a connect that gave up. A regular expression that ran out of time is a
    // TimeoutException too, and no connect.
    private static bool IsConnectTimeout(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current is TimeoutException and not System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return true;
            }
        }
        return false;
    }

    private static string ScrubUserPaths(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return "";
        }
        try
        {
            input = UriCredentialsRegex().Replace(input, "***:***");
        }
        catch { /* Ignore regex errors */ }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            input = input.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
        }
        var user = Environment.UserName;
        // Replace the account name only at identifier boundaries with a 3-character floor, mirroring
        // ContainerTelemetry.ScrubSensitiveInfo: a bare substring replace corrupts unrelated text such as
        // "max-frequency" when the username is short or a common token. Escape the name so it is matched
        // literally, never as a regex pattern.
        if (!string.IsNullOrWhiteSpace(user) && user.Length >= 3)
        {
            try
            {
                input = System.Text.RegularExpressions.Regex.Replace(input,
                    $@"(?<![A-Za-z0-9]){System.Text.RegularExpressions.Regex.Escape(user)}(?![A-Za-z0-9])",
                    "***", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(1000));
            }
            catch { /* Ignore regex timeout/errors */ }
        }
        return input;
    }
    private sealed class LogTelemetryState
    {
        public string Image = string.Empty;
        public string Executable = string.Empty;
        public double Duration;
        public long ExitCode;
        public string? ImageDigest;
        public bool WasCancelled;
        public string? RunCommand;
        // In-memory only, never persisted: the exact unmasked command for the dashboard's verbatim copy.
        public string? RawRunCommand;
        public long? PeakMemory;
        public double? MaxCpu;
        public bool OomKilled;
        public int MaxEntries;
        public string? ErrorMessage;
    }

    public async ValueTask<bool> PingAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        try
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            // The ping ran out of its time while the connection was built anew: like a ping that times out, no daemon
            // answered in time.
            return false;
        }
        return await PingCurrentConnectionAsync(ct).ConfigureAwait(false);
    }

    // Pings over the connection as it is, without building it anew; without a connection no daemon can answer.
    private async ValueTask<bool> PingCurrentConnectionAsync(CancellationToken ct)
    {
        return _connectionProvider is { } provider && await provider.PingAsync(ct).ConfigureAwait(false);
    }

    public async Task<SystemInfoResponse?> GetSystemInfoAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ConnectionProvider.GetSystemInfoAsync(ct).ConfigureAwait(false);
    }

    public async Task<IList<ContainerListResponse>> ListContainersAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ContainerManager.ListContainersAsync(ct).ConfigureAwait(false);
    }

    public async Task<IList<ImagesListResponse>> ListImagesAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ImageManager.ListImagesAsync(ct).ConfigureAwait(false);
    }

    public async Task StopContainerAsync(string containerId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ContainerManager.StopContainerAsync(containerId, ct).ConfigureAwait(false);
    }

    public async Task StartContainerAsync(string containerId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ContainerManager.StartContainerAsync(containerId, ct).ConfigureAwait(false);
    }

    public async Task RestartContainerAsync(string containerId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ContainerManager.RestartContainerAsync(containerId, ct).ConfigureAwait(false);
    }

    public async Task RemoveContainerAsync(string containerId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ContainerManager.RemoveContainerAsync(containerId, ct).ConfigureAwait(false);
    }

    public async Task RemoveImageAsync(string imageId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await ImageManager.RemoveImageAsync(imageId, ct).ConfigureAwait(false);
    }

    /// <summary>The images on this machine that the tools of OneWare run in, as far as a pull can renew them.</summary>
    internal async Task<IReadOnlyList<(string Image, string? Platform)>> FindUpdatableImagesAsync(CancellationToken ct = default)
    {
        // Read before the first await, on the thread of the caller: OneWare changes the list of tools on the UI thread.
        var used = ImagesOfTheTools();
        await EnsureConnectedAsync(ct).ConfigureAwait(false);
        return await ImageManager.FindUpdatableAsync(used, ct).ConfigureAwait(false);
    }

    internal async Task<(int Pulled, IReadOnlyList<string> Failed)> UpdateImagesAsync(
        IReadOnlyList<(string Image, string? Platform)> images, Action<string>? progress = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ImageManager.UpdateAsync(images, progress, ct).ConfigureAwait(false);
    }

    // The image that a run of each tool takes, and the default one. A tool whose plugin declares no valid image has
    // none; its run says so.
    private HashSet<string> ImagesOfTheTools()
    {
        var images = new HashSet<string>(StringComparer.Ordinal) { GetDefaultImage() };
        if (_serviceProvider.GetService(typeof(IToolService)) is IToolService toolService)
        {
            foreach (var tool in toolService.GetAllTools())
            {
                try
                {
                    images.Add(ResolveImage(new ToolCommand { ToolName = tool.Key, CommandArguments = [] }).Image);
                }
                catch (DockerExecutionException)
                {
                    // Reported by the run of the tool.
                }
            }
        }
        return images;
    }

    public async Task<int> PruneDanglingImagesAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ImageManager.PruneDanglingImagesAsync(ct).ConfigureAwait(false);
    }

    public static (int imageCount, long totalSizeBytes, long reclaimableBytes) ComputeDiskUsage(IList<ImagesListResponse> images)
      => DockerImageManager.ComputeDiskUsage(images);

    /// <summary>
    /// Picks the image for a run from the first source that names one: the <c>ONEWARE_DOCKER_IMAGE</c>
    /// override, the call's own <c>docker.image</c>, the user's per-tool image, the <c>docker.image</c> the
    /// tool's plugin declares (with any override OneWare keeps for it), the Default Toolchain Image, and
    /// last the fallback image. Also returns that source, for the run log.
    /// </summary>
    internal (string Image, string Source) ResolveImage(ToolCommand command)
    {
        var toolName = command.ToolName ?? string.Empty;

        var envImage = Environment.GetEnvironmentVariable("ONEWARE_DOCKER_IMAGE");
        if (!string.IsNullOrWhiteSpace(envImage))
            return (CleanImage(envImage), "ONEWARE_DOCKER_IMAGE");

        if (command.StrategyConfigurationOverrides.TryGetValue(ContainerExtensionModule.StrategyConfigurationImageKey, out var callImage)
            && !string.IsNullOrWhiteSpace(callImage))
            return (CheckedImage(callImage, "this call"), $"{ContainerExtensionModule.StrategyConfigurationImageKey} of this call");

        var perToolKey = $"{ContainerExtensionModule.PerToolImagePrefix}{toolName.ToLowerInvariant()}";
        var perToolImage = _settingsService.SafeGetSetting(perToolKey, "");
        if (!string.IsNullOrWhiteSpace(perToolImage))
            return (CleanImage(perToolImage), perToolKey);

        // Optional: a host without a tool service, such as the tests, declares no configuration per tool.
        if (_serviceProvider.GetService(typeof(IToolService)) is IToolService toolService
            && toolService.GetStrategyConfiguration(toolName).TryGetValue(ContainerExtensionModule.StrategyConfigurationImageKey, out var toolImage)
            && !string.IsNullOrWhiteSpace(toolImage))
            return (CheckedImage(toolImage, $"tool '{toolName}'"), $"{ContainerExtensionModule.StrategyConfigurationImageKey} of tool '{toolName}'");

        var defaultImage = _settingsService.SafeGetSetting(ContainerExtensionModule.DefaultImageSetting, "");
        if (!string.IsNullOrWhiteSpace(defaultImage))
            return (CleanImage(defaultImage), ContainerExtensionModule.DefaultImageSettingTitle);

        return (ContainerExtensionModule.FallbackImage, "fallback");
    }

    private static string CleanImage(string image)
    {
        image = image.Trim();
        return image.Contains('\r') ? image.Replace("\r", "", StringComparison.Ordinal) : image;
    }

    // An image a call or a plugin names has passed no settings validator, so it is checked here. The
    // message leaves the value out: a reference that fails the grammar may carry anything.
    private static string CheckedImage(string image, string owner)
    {
        image = CleanImage(image);
        if (!Validations.DockerImageFormatValidation.IsValidReference(image))
        {
            throw new DockerExecutionException(
                $"The {ContainerExtensionModule.StrategyConfigurationImageKey} of {owner} is not a valid image reference. Expected: repo:tag, namespace/repo:tag, or registry.io/ns/repo:tag");
        }
        return image;
    }

    /// <summary>
    /// Picks the workspace access for a run from the first source that names one, in the order of
    /// <see cref="ResolveImage"/>: the call's own <c>docker.workspace</c>, then the one the tool's plugin declares (with
    /// any override OneWare keeps for it). <c>rw</c> mounts the project writable and <c>ro</c> read-only; without
    /// either, null lets the tool's name and output flags decide.
    /// </summary>
    internal bool? ResolveWorkspaceAccess(ToolCommand command)
    {
        var toolName = command.ToolName ?? string.Empty;

        if (command.StrategyConfigurationOverrides.TryGetValue(ContainerExtensionModule.StrategyConfigurationWorkspaceKey, out var callAccess)
            && !string.IsNullOrWhiteSpace(callAccess))
            return ParseWorkspaceAccess(callAccess, "this call");

        // Optional: a host without a tool service, such as the tests, declares no configuration per tool.
        if (_serviceProvider.GetService(typeof(IToolService)) is IToolService toolService
            && toolService.GetStrategyConfiguration(toolName).TryGetValue(ContainerExtensionModule.StrategyConfigurationWorkspaceKey, out var toolAccess)
            && !string.IsNullOrWhiteSpace(toolAccess))
            return ParseWorkspaceAccess(toolAccess, $"tool '{toolName}'");

        return null;
    }

    // The message leaves the value out, as for an image reference that fails its check.
    private static bool ParseWorkspaceAccess(string access, string owner)
    {
        return access.Trim().ToLowerInvariant() switch
        {
            "rw" => true,
            "ro" => false,
            _ => throw new DockerExecutionException(
                $"The {ContainerExtensionModule.StrategyConfigurationWorkspaceKey} of {owner} must be rw or ro."),
        };
    }

    private CreateContainerParameters BuildContainerParameters(string image, ToolCommand command, Services.Docker.DockerCommandBuilder.ContainerMount? mount, bool? workspaceAccess, OutputFolders outputFolders)
    {
        var sysInfo = ConnectionProvider.CachedSystemInfo;
        double? remoteCpuCores = sysInfo?.NCPU;
        var isRootless = Services.Docker.DockerConnectionProvider.IsRootless(sysInfo);
        return Services.Docker.DockerCommandBuilder.BuildContainerParameters(
          image,
          command,
          _settingsService,
          Services.Docker.DaemonEndpointValidator.CachedUid,
          Services.Docker.DaemonEndpointValidator.CachedGid,
          (cmd, msg) => _console.SdkLog(cmd, msg),
          remoteCpuCores,
          isRootless,
          workspaceAccess,
          mount,
          outputFolders);
    }

    /// <summary>
    /// The resource profile (peak container memory, max CPU, OOM flag) of the most recently completed
    /// container execution. A diagnostic side channel for the benchmark harness, which needs the real
    /// in-container memory the stats stream captures; <see cref="ExecuteAsync(ToolCommand)"/> can only
    /// return success and output through the <c>IToolExecutionStrategy</c> contract. Not read in
    /// production, so the overwrite under concurrent executions is benign.
    /// </summary>
    internal ContainerRunner.ResourceProfile? LastResourceProfile { get; private set; }

    /// <summary>
    /// Translates a host tool command into an ephemeral container execution payload.
    /// Manages pulling images, configuring container properties, executing the command, and streaming results.
    /// </summary>
    /// <param name="command">The tool command payload to execute.</param>
    /// <returns>A tuple indicating success status and any buffered output if captured.</returns>
    public Task<(bool success, string output)> ExecuteAsync(ToolCommand command)
    {
        return ExecuteAsync(command, CancellationToken.None);
    }

    /// <summary>
    /// Runs <paramref name="command"/> as a foreground tool call. Handlers the caller left unset fall back to
    /// the host's output window and log, as they do under OneWare's native strategy.
    /// </summary>
    internal async Task<(bool success, string output)> ExecuteAsync(ToolCommand command, CancellationToken cancellationToken)
    {
        HostFeedback.WriteNotice(RunReport.CommandLine(command), Brushes.CornflowerBlue);
        using var statusCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var status = await HostFeedback.BeginStatusAsync(command.StatusMessage, command.State, command.ShowTimer,
            () => CancelQuietly(statusCancellation)).ConfigureAwait(false);
        var verdict = new HandlerVerdict();
        var outcome = new RunOutcome();
        var (success, output) = await ExecuteCoreAsync(command.WithDefaultHandlers(HostFeedback), statusCancellation.Token, verdict, outcome).ConfigureAwait(false);
        // The handlers run on the UI thread; their verdict is complete once every posted call has run.
        await WhenPostedActionsRanAsync().ConfigureAwait(false);
        if (outcome.Cancelled)
        {
            HostFeedback.WriteNotice(RunReport.Cancelled(command), Brushes.DarkOrange);
        }
        else if (outcome.ExitCode is { } exitCode && exitCode != 0)
        {
            HostFeedback.WriteError(RunReport.ExitedWith(command, exitCode, outcome.OutOfMemoryAt));
        }
        return (success && !verdict.Rejected && !status.Terminated, output);
    }

    // The status entry can outlive the run by a moment, so a late cancel may meet a disposed source.
    private static void CancelQuietly(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run has already ended.
        }
    }

    // The container run itself. Background runs call it directly: like the native strategy's background
    // processes, they write nothing to the host on their own, and no handler verdict decides their result.
    private async Task<(bool success, string output)> ExecuteCoreAsync(ToolCommand command, CancellationToken cancellationToken,
        HandlerVerdict? verdict = null, RunOutcome? outcome = null)
    {
        using var activity = DockerActivitySource.StartActivity("DockerExecutionStrategy.Execute");
        // Only emit telemetry tags when the user has not opted out, and never record the raw host
        // path: it embeds the username. The leaf name alone is sufficient for diagnostics.
        if (ContainerTelemetry.TelemetryOptedOutChecker?.Invoke() != true)
        {
            activity?.SetTag("tool.name", command.ToolName);
            activity?.SetTag("tool.executable", System.IO.Path.GetFileNameWithoutExtension(command.Executable ?? string.Empty));
        }

        // Validate the command before awaiting daemon initialization. These checks are cheap and
        // daemon-independent; running them first rejects a malformed command immediately instead of
        // first blocking on EnsureInitializedAsync, which — on a host with no reachable daemon — waits
        // on the background connect and would otherwise hang before the command is ever inspected.
        // The host shows what the error handler gets, not the returned text, so a refusal goes to both.
        (bool success, string output) Refuse(string reason)
        {
            SafeInvoke(() => command.ErrorHandler?.Invoke($"[Docker SDK Error] {reason}"));
            return (false, reason);
        }

        var executable = (command.Executable ?? command.ToolName ?? string.Empty).Trim('\r', '\n', ' ', '\t');
        executable = Services.Docker.DockerCommandBuilder.HealEscapedPaths(executable);

        if (!string.IsNullOrEmpty(executable))
        {
            var normalized = executable.Replace('\\', '/');
            var exeName = System.IO.Path.GetFileName(normalized);

            if (exeName.AsSpan().ContainsAny(DockerCommandBuilder.ShellSpecialChars))
            {
                return Refuse("Command executable contains prohibited shell control characters.");
            }

            foreach (var ch in exeName)
            {
                if (char.IsControl(ch))
                {
                    return Refuse("Command executable contains invalid control characters.");
                }
            }
        }

        if (command.Arguments != null)
        {
            var isYosys = (command.Executable != null && command.Executable.Contains("yosys", StringComparison.OrdinalIgnoreCase))
                || (command.ToolName != null && command.ToolName.Contains("yosys", StringComparison.OrdinalIgnoreCase));

            foreach (var arg in command.Arguments)
            {
                if (arg != null)
                {
                    var hasForbidden = arg.Contains("$(") || arg.Contains("`") || arg.Contains("&&") || arg.Contains("||")
                        || (!isYosys && arg.Contains(";"));

                    if (hasForbidden)
                    {
                        return Refuse("Nested shell expansion or command separators detected in argument: " + arg);
                    }
                }
            }
        }

        CancellationToken strategyToken;
        try
        {
            ThrowIfDisposed();
            await EnsureInitializedAsync(_strategyCts.Token).ConfigureAwait(false);
            // Capture the strategy token inside the guarded scope: a shutdown-time Dispose can race the
            // linked-CTS construction below, where reading _strategyCts.Token would otherwise throw an
            // ObjectDisposedException outside any try.
            strategyToken = _strategyCts.Token;
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(strategyToken, cancellationToken);
            await EnsureConnectedAsync(connectCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
            // Dispose raced this call during shutdown: the strategy CTS was disposed/cancelled as the
            // prologue (which reads it outside any try) ran. Return a cancelled result rather than
            // letting an ObjectDisposedException/OperationCanceledException escape ExecuteAsync unhandled.
            return (false, string.Empty);
        }

        var stopwatch = Stopwatch.StartNew();
        string image = ContainerExtensionModule.FallbackImage;
        string? imageDigest = null;
        string? reconstructedDockerRun = null;
        // This run's own exact command for its history entry; LastRawDockerRunCommand may be another run's by then.
        string? rawDockerRun = null;
        long exitCode = -1;
        bool nativeFallbackUsed = false;
        bool wasCancelled = false;
        // Whether the image is being pulled, so that a timeout can say so.
        bool pulling = false;
        ContainerRunner.ResourceProfile? resourceProfile = null;

        var timeoutMinutes = _settingsService.SafeGetSetting<double>(ContainerExtensionModule.TimeoutSetting, 0);
        if (double.IsNaN(timeoutMinutes) || double.IsInfinity(timeoutMinutes) || timeoutMinutes < 0)
        {
            timeoutMinutes = 0;
        }
        else if (timeoutMinutes > 10080)
        {
            timeoutMinutes = 10080;
        }
        CancellationTokenSource? timeoutCts = null;
        CancellationTokenSource cts;
        if (timeoutMinutes > 0)
        {
            timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(timeoutMinutes));
            cts = CancellationTokenSource.CreateLinkedTokenSource(strategyToken, timeoutCts.Token, cancellationToken);
        }
        else
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(strategyToken, cancellationToken);
        }
        var ct = cts.Token;

        _console.BeginScope(
            _settingsService.SafeGetSetting<string>(ContainerExtensionModule.LogLevelSetting, "Errors Only"),
            _settingsService.SafeGetSetting<bool>(ContainerExtensionModule.ShowTimestampsSetting, true));

        _console.SdkLog(command, $"[Docker SDK] ExecuteAsync started for '{executable}'.", RankInfo);

        string? errorMessage = null;

        // Disposed after the finally below, so once the container is gone.
        using var outputFolders = new OutputFolders();

        try
        {
            bool isDockerOffline = false;
            Exception? dockerConnectionEx = null;

            if (_daemonUri is null || _client is null || _connectionProvider is null)
            {
                // EnsureInitializedAsync caught a connection failure (URI resolution, named-pipe
                // verification, or client construction) and returned with the connection fields unset.
                // Treat this as offline so the native fallback can engage and an actionable message
                // surfaces, instead of dereferencing a null _daemonUri/_client below and reporting the
                // resulting NullReferenceException as an internal error.
                isDockerOffline = true;
                dockerConnectionEx = new DockerExecutionException("The container runtime could not be initialized. Verify the daemon is running and the runtime path or socket is correct.");
            }
            else if (_daemonUri.Scheme.Equals("unix", StringComparison.OrdinalIgnoreCase))
            {
                var socketPath = _daemonUri.LocalPath;
                var (live, socketErr) = await Services.Docker.DaemonEndpointValidator.IsUnixSocketLiveAndWritableAsync(socketPath, ct).ConfigureAwait(false);
                if (!live)
                {
                    isDockerOffline = true;
                    dockerConnectionEx = new DockerExecutionException(socketErr ?? $"Docker socket at '{socketPath}' is not active or readable.");
                }
                else if (_settingsService.SafeGetSetting(ContainerExtensionModule.AllowNativeFallbackSetting, false))
                {
                    // The socket accepts a connection but the daemon API may not answer (a stale or
                    // listening-but-dead socket). Only probe this when native fallback is enabled — the sole
                    // case where reclassifying as offline changes behavior (it lets the host-native fallback
                    // engage instead of failing at container creation) — which keeps the ping and its
                    // API-version-negotiation cost off the hot path in the default configuration. The
                    // try/catch mirrors the generic branch so a non-cancellation ping fault also routes to
                    // the fallback; genuine cancellation (OperationCanceledException) still propagates.
                    try
                    {
                        if (!await PingCurrentConnectionAsync(ct).ConfigureAwait(false))
                        {
                            isDockerOffline = true;
                            dockerConnectionEx = new DockerExecutionException($"Docker socket at '{socketPath}' is listening, but the daemon API is not responding.");
                        }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                    {
                        isDockerOffline = true;
                        dockerConnectionEx = new DockerExecutionException($"Docker socket at '{socketPath}' connection failed.", ex);
                    }
                }
            }
            else if (_daemonUri.Scheme.Equals("npipe", StringComparison.OrdinalIgnoreCase))
            {
                var pipeName = _daemonUri.AbsolutePath.TrimStart('/');
                if (pipeName.StartsWith("pipe/", StringComparison.OrdinalIgnoreCase))
                {
                    pipeName = pipeName[5..];
                }
                if (string.IsNullOrEmpty(pipeName))
                {
                    pipeName = "docker_engine";
                }
                var pipeCheck = await Services.Docker.DaemonEndpointValidator.VerifyWindowsNamedPipeAsync(pipeName, _settingsService.SafeGetSetting(ContainerExtensionModule.BypassNamedPipeCheckSetting, false), ct: ct).ConfigureAwait(false);
                if (Services.Docker.DaemonEndpointValidator.NamedPipeCheckFailure(pipeCheck, pipeName) is { } pipeFailure)
                {
                    isDockerOffline = true;
                    dockerConnectionEx = pipeFailure;
                }
            }
            else
            {
                try
                {
                    var live = await PingCurrentConnectionAsync(ct).ConfigureAwait(false);
                    if (!live)
                    {
                        isDockerOffline = true;
                        dockerConnectionEx = new DockerExecutionException("Docker daemon is unreachable.");
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    isDockerOffline = true;
                    dockerConnectionEx = new DockerExecutionException("Docker daemon connection failed.", ex);
                }
            }

            // A ping cancelled by the caller answers "no daemon", like one that timed out; a cancelled run
            // must end as a cancellation here, not reach the native fallback as an offline daemon.
            ct.ThrowIfCancellationRequested();

            if (isDockerOffline)
            {
                var allowNative = _settingsService.SafeGetSetting(ContainerExtensionModule.AllowNativeFallbackSetting, false);
                if (allowNative)
                {
                    var resolvedPath = NativeFallbackExecutor.FindExecutableInPath(executable);
                    if (resolvedPath != null)
                    {
                        // ExecuteNativelyAsync logs its own host-native telemetry entry; flag the fallback so
                        // the finally does not also log a phantom container entry (exit -1) for a run that
                        // never happened, nor wipe the real one under retention=None.
                        nativeFallbackUsed = true;
                        return await _nativeFallback.ExecuteNativelyAsync(command, resolvedPath, stopwatch, ct, verdict, outcome).ConfigureAwait(false);
                    }
                    else
                    {
                        _console.SdkLog(command, $"[Docker SDK Fallback Warning] Allow Native Fallback is enabled, but '{executable}' was not found on the host system PATH.", RankInfo);
                    }
                }
                throw dockerConnectionEx ?? new DockerExecutionException("Docker daemon is offline.");
            }

            // Paths are mapped for the folder the run mounts. Without an absolute working directory the run fails
            // below, when it is built, with a message saying so; until then the arguments are prepared unmapped.
            var mount = !string.IsNullOrWhiteSpace(command.WorkingDirectory) && Path.IsPathRooted(command.WorkingDirectory)
                ? Services.Docker.DockerCommandBuilder.ResolveMount(command.WorkingDirectory)
                : null;
            command.PrepareCommand(System.Runtime.InteropServices.OSPlatform.Linux,
                path => mount == null ? path : Services.Docker.DockerCommandBuilder.MapPreparedPath(path, mount));

            // Resolved once, on the prepared arguments, so that the line below and the binds agree on write access.
            var workspaceAccess = ResolveWorkspaceAccess(command);
            if (mount != null && !string.Equals(mount.ContainerWorkingDir, "/workspace", StringComparison.Ordinal))
            {
                // A project file in a folder above the working directory widens what the tool reads; say which one, and
                // that the tool writes only in its working directory.
                var access = Services.Docker.DockerCommandBuilder.IsWorkspaceWritable(command, workspaceAccess)
                    ? ", its working directory, which alone is mounted writable."
                    : ".";
                _console.SdkLog(command, $"[Docker SDK] Mounting the project root '{mount.RootFull}' read-only at /workspace; the tool starts in {mount.ContainerWorkingDir}{access}", RankInfo);
            }

            // Only the engine knows whether it is rootless, which decides the user of the run, and how many processors it
            // has. The run is built from the last answer; until there is one, the engine counts as rootful.
            await ConnectionProvider.GetSystemInfoAsync(ct).ConfigureAwait(false);

            if (!OperatingSystem.IsWindows())
            {
                await Services.Docker.DaemonEndpointValidator.EnsureUnixIdsLoadedAsync(ct).ConfigureAwait(false);
            }

            _console.SdkLog(command, $"[Docker SDK] Resolving image for tool '{executable}'...", RankInfo);
            (image, var imageSource) = ResolveImage(command);

            _console.SdkLog(command, $"[Docker SDK] Resolved image: {image} ({imageSource})", RankInfo);

            _console.SdkLog(command, $"[Docker SDK] Building container parameters...", RankInfo);
            // Building the parameters also runs the bind check, before any output folder is created.
            var createParams = BuildContainerParameters(image, command, mount, workspaceAccess, outputFolders);

            _console.SdkLog(command, $"[Docker SDK] Cmd = [{string.Join(", ", createParams.Cmd ?? [])}]", RankInfo);
            _console.SdkLog(command, $"[Docker SDK] WorkingDir = {createParams.WorkingDir}, Binds = [{string.Join(", ", createParams.HostConfig?.Binds ?? [])}]", RankInfo);

            _console.SdkLog(command, $"[Docker SDK] Ensuring image '{image}' is available...", RankInfo);
            // One runner for the whole run, even if a connection built anew meanwhile replaces the current one.
            var runner = _runner!;
            // The first pull of an image can take many minutes, so a foreground run announces it at every log level.
            var announced = false;
            imageDigest = await runner.EnsureImageAsync(image, command, ct, imageIsHere =>
            {
                pulling = true;
                announced = outcome != null && !imageIsHere;
                if (announced)
                {
                    HostFeedback.WriteNotice(RunReport.PullStarts(command, image), Brushes.CornflowerBlue);
                }
            }).ConfigureAwait(false);
            pulling = false;
            if (announced)
            {
                HostFeedback.WriteNotice(RunReport.PullEnded(command, image), Brushes.CornflowerBlue);
            }
            _console.SdkLog(command, $"[Docker SDK] Image ready. Digest = {imageDigest}", RankInfo);

            // A pull can take long, and a writing run in the same project can replace a folder or a .git with a
            // symbolic link meanwhile; the binds are checked once more right before the container is created.
            // Building the parameters refuses a run without a mount, so the mount is known here.
            Services.Docker.DockerCommandBuilder.RecheckBinds(createParams,
                mount ?? throw new InvalidOperationException("The run was built without a mount."));

            try
            {
                var runtimePath = GetRuntimePath();
                reconstructedDockerRun = Services.Docker.DockerRunCommandFormatter.Reconstruct(createParams, runtimePath);
                rawDockerRun = Services.Docker.DockerRunCommandFormatter.Reconstruct(createParams, runtimePath, maskEnvValues: false);
                _console.SdkLog(command, $"[Docker SDK] Equivalent CLI: {reconstructedDockerRun}", RankInfo);
            }
            catch (DockerExecutionException ex)
            {
                // The run itself goes through the daemon's API and does not use the runtime path.
                _console.SdkLog(command, $"[Docker SDK] No equivalent CLI: {ex.Message}", RankInfo);
            }
            LastRawDockerRunCommand = rawDockerRun;

            _console.SdkLog(command, $"[Docker SDK] Creating and starting container...", RankInfo);
            var result = await runner.RunContainerAsync(createParams, command, ct, verdict).ConfigureAwait(false);
            exitCode = result.exitCode;
            wasCancelled = result.wasCancelled;
            resourceProfile = result.profile;
            LastResourceProfile = resourceProfile;

            if (wasCancelled)
            {
                // RunContainerAsync drains output and returns on cancellation rather than throwing, so
                // the OperationCanceledException catch below never runs on the timeout path. Surface the
                // timeout cause here, where the timeout source is distinguishable from a caller cancel,
                // so the user sees "timed out after N minutes" instead of a bare exit code of -1.
                if (timeoutMinutes > 0 && timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
                {
                    errorMessage = $"Execution timed out after {timeoutMinutes:N0} minute(s).";
                    SafeInvoke(() => command.ErrorHandler?.Invoke($"[Docker SDK] {errorMessage}"));
                }
                outcome?.RecordCancellation();
                return (false, result.output);
            }

            _console.SdkLog(command, $"[Docker SDK] Container finished. Exit code: {exitCode}", RankInfo);
            outcome?.RecordExit(exitCode, resourceProfile is { OomReported: true } ? createParams.HostConfig?.Memory ?? 0 : null);
            return (exitCode == 0, result.output);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            wasCancelled = true;
            outcome?.RecordCancellation();
            // Timed out only when the timeout fired and the caller did not cancel, as for a cancelled container above.
            var timedOut = timeoutMinutes > 0 && timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested;
            errorMessage = timedOut
              ? $"Execution timed out after {timeoutMinutes:N0} minute(s){(pulling ? $", during the pull of '{image}', which counts towards the Execution Timeout" : "")}."
              : "Operation cancelled.";
            // ExecuteAsync reports a cancellation to the host; only a timeout needs a line saying why the run stopped.
            if (timedOut)
                SafeInvoke(() => command.ErrorHandler?.Invoke($"[Docker SDK] {errorMessage}"));
            else
                _console.SdkLog(command, $"[Docker SDK] {errorMessage}", RankInfo);
            return (false, "Cancelled");
        }
        catch (Exception failure)
        {
            // The client cancels a request that stays without an answer for too long, which is no cancellation of the run.
            var ex = failure is OperationCanceledException
                ? new DockerExecutionException("The container engine did not answer in time. Restart the engine if this happens again.", failure)
                : failure;
            errorMessage = ScrubUserPaths(ex.Message);
            var namedPipe = _daemonUri?.Scheme.Equals("npipe", StringComparison.OrdinalIgnoreCase) == true;
            var err = ScrubUserPaths($"[Docker SDK Error] {ex.GetType().Name}: {ex.Message}") + FailureHints(ex, image, namedPipe);
            SafeInvoke(() => command.ErrorHandler?.Invoke(err));
            var friendlyEx = new DockerExecutionException(errorMessage, ex);
            ContainerTelemetry.TrackError("DockerExecutionStrategy", $"ExecuteAsync failed for '{executable}'", friendlyEx);
            return (false, errorMessage);
        }
        finally
        {
            cts.Dispose();
            timeoutCts?.Dispose();
            stopwatch.Stop();
            var retentionStr = _settingsService.SafeGetSetting<string>(ContainerExtensionModule.TelemetryRetentionSetting, "25");
            if (!nativeFallbackUsed && string.Equals(retentionStr, "None", StringComparison.Ordinal))
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        ContainerTelemetry.ClearEntries();
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        System.Diagnostics.Debug.WriteLine($"Telemetry clear failed: {ex.Message}");
                    }
                }, CancellationToken.None);
            }
            else if (!nativeFallbackUsed)
            {
                var maxEntries = string.Equals(retentionStr, "Unlimited", StringComparison.Ordinal) ? 0 : int.TryParse(retentionStr, out var n) ? n : 100;
                if (ContainerTelemetry.IsTestEnvironment)
                {
                    try
                    {
                        ContainerTelemetry.LogExecution(
                          image: image,
                          tool: Path.GetFileNameWithoutExtension(executable),
                          durationSeconds: stopwatch.Elapsed.TotalSeconds,
                          exitCode: exitCode,
                          imageDigest: imageDigest,
                          wasCancelled: wasCancelled,
                          dockerRunCommand: reconstructedDockerRun,
                          rawDockerRunCommand: rawDockerRun,
                          peakMemoryBytes: resourceProfile?.PeakMemoryBytes,
                          maxCpuPercent: resourceProfile?.MaxCpuPercent,
                          oomKilled: resourceProfile?.OomKilled ?? false,
                          maxEntries: maxEntries,
                          errorMessage: errorMessage);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        System.Diagnostics.Debug.WriteLine($"Telemetry logging failed: {ex.Message}");
                    }
                }
                else
                {
                    var state = new LogTelemetryState
                    {
                        Image = image,
                        Executable = executable,
                        Duration = stopwatch.Elapsed.TotalSeconds,
                        ExitCode = exitCode,
                        ImageDigest = imageDigest,
                        WasCancelled = wasCancelled,
                        RunCommand = reconstructedDockerRun,
                        RawRunCommand = rawDockerRun,
                        PeakMemory = resourceProfile?.PeakMemoryBytes,
                        MaxCpu = resourceProfile?.MaxCpuPercent,
                        OomKilled = resourceProfile?.OomKilled ?? false,
                        MaxEntries = maxEntries,
                        ErrorMessage = errorMessage
                    };
                    ThreadPool.QueueUserWorkItem(static s =>
                    {
                        try
                        {
                            ContainerTelemetry.LogExecution(
                              image: s.Image,
                              tool: Path.GetFileNameWithoutExtension(s.Executable),
                              durationSeconds: s.Duration,
                              exitCode: s.ExitCode,
                              imageDigest: s.ImageDigest,
                              wasCancelled: s.WasCancelled,
                              dockerRunCommand: s.RunCommand,
                              rawDockerRunCommand: s.RawRunCommand,
                              peakMemoryBytes: s.PeakMemory,
                              maxCpuPercent: s.MaxCpu,
                              oomKilled: s.OomKilled,
                              maxEntries: s.MaxEntries,
                              errorMessage: s.ErrorMessage);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            System.Diagnostics.Debug.WriteLine($"Telemetry logging failed: {ex.Message}");
                        }
                    }, state, preferLocal: false);
                }
            }

            if (!nativeFallbackUsed && stopwatch.Elapsed.TotalSeconds > 30)
            {
                var status = exitCode == 0 ? "succeeded" : (wasCancelled ? "cancelled" : "failed");
                Console.WriteLine(
                  $"[ContainerExtension] {status}: {executable} completed in {stopwatch.Elapsed.TotalSeconds:F1}s (exit {exitCode})");
            }
        }
    }
}
