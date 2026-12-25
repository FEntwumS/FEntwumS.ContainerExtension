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
    public string DetectedRuntime => _detectedRuntime;

    private string _detectedRuntime = "";
    private readonly Task _initTask;
    private readonly DockerToolConsole _console = new();
    private ContainerRunner? _runner;
    private readonly NativeFallbackExecutor _nativeFallback;

    // Whether a daemon answered the version request of the current connection. Written last when a connection is
    // adopted, so a reader that sees true sees the whole connection.
    private bool _daemonAnswered;
    // Serializes building the connection anew before a run.
    private readonly SemaphoreSlim _reconnectGate = new(1, 1);
    // Connections that a newer one replaced. A run in flight may still use one, so they live as long as the strategy.
    private readonly ConcurrentQueue<Services.Docker.DockerConnectionFactory.Connection> _replacedConnections = new();

    /// <summary>
    /// Where a foreground run's output and errors go when the caller passes no handler for them, and where a graphical
    /// tool in the background reports. Replaceable so tests can observe it without a running host.
    /// </summary>
    internal IHostRunFeedback HostFeedback { get; set; }

    /// <summary>The X11 display that graphical tools get while the setting for it is on. Replaceable for tests.</summary>
    internal HostDisplay Display { get; init; } = new();

    /// <summary>Whether the engine runs on this machine, so that it can hand out what lives in its kernel. Replaceable for tests.</summary>
    internal HostEngine HostEngine { get; init; } = new();

    /// <summary>The machine whose USB bus and groups a programmer gets. Replaceable for tests.</summary>
    internal UsbHost UsbHost { get; init; } = UsbHost.Current;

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
    // restart, with the API version it speaks. A new connection replaces the current one only when it is better: a
    // client where there was none, or one whose daemon answered.
    internal async Task EnsureConnectedAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        if (Volatile.Read(ref _daemonAnswered))
        {
            return;
        }
        // Linked to the strategy, so that Dispose stops a connection being built and every caller waiting for one.
        using var buildCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _strategyCts.Token);
        var token = buildCts.Token;
        await _reconnectGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _daemonAnswered))
            {
                return;
            }
            var conn = await Services.Docker.DockerConnectionFactory.CreateAsync(_settingsService, token).ConfigureAwait(false);
            if (conn.Client == null)
            {
                token.ThrowIfCancellationRequested();
                return;
            }
            if ((_client != null && !conn.DaemonAnswered) || token.IsCancellationRequested || Volatile.Read(ref _disposed) == 1)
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

    // Makes a newly built connection the current one. The connection it replaces is kept, not disposed, since a run in
    // flight may still use its client; teardown of tracked containers moves to the new client without reaping them.
    private void ReplaceConnection(Services.Docker.DockerConnectionFactory.Connection conn)
    {
        var client = conn.Client!;
        ContainerRunner runner;
        try
        {
            runner = new ContainerRunner(client, _settingsService, _console, conn.DaemonUri!);
            ContainerReaper.HandOver(_client, client);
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
            [ContainerExtensionModule.SettingsKeyDisplayAccess] = _settingsService.SafeGetSetting(ContainerExtensionModule.DisplayAccessSetting, false) ? "On" : "Off",
            [ContainerExtensionModule.SettingsKeyAutoRemove] = _settingsService.SafeGetSetting(ContainerExtensionModule.AutoRemoveSetting, true) ? "On" : "Off",
            [ContainerExtensionModule.SettingsKeyLogLevel] = _settingsService.SafeGetSetting(ContainerExtensionModule.LogLevelSetting, "Errors Only"),
            [ContainerExtensionModule.SettingsKeyTimestamps] = _settingsService.SafeGetSetting(ContainerExtensionModule.ShowTimestampsSetting, true) ? "On" : "Off",
            [ContainerExtensionModule.SettingsKeyNamePrefix] = _settingsService.SafeGetSetting(ContainerExtensionModule.ContainerNamePrefixSetting, "containerextension-") is var n && string.IsNullOrWhiteSpace(n) ? "(none)" : n,
            [ContainerExtensionModule.SettingsKeyExtraLabels] = _settingsService.SafeGetSetting(ContainerExtensionModule.ExtraFlagsSetting, "") is var e && string.IsNullOrWhiteSpace(e) ? "None" : e,
            [ContainerExtensionModule.SettingsKeyUsbAccess] = _settingsService.SafeGetSetting(ContainerExtensionModule.UsbAccessSetting, false) ? "On" : "Off",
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

        var platform = _settingsService.SafeGetSetting<string>(ContainerExtensionModule.PlatformSetting, "auto")?.Trim();
        var pullParams = new ImagesCreateParameters { FromImage = ContainerRunner.PullReference(image) };
        if (!string.IsNullOrWhiteSpace(platform) && !string.Equals(platform, "auto", StringComparison.OrdinalIgnoreCase))
            pullParams.Platform = platform;

        await Client.Images.CreateImageAsync(pullParams, null, EmptyProgress<JSONMessage>.Instance, ct).ConfigureAwait(false);

        // The daemon streams registry pull failures as in-band JSON over an HTTP 200 response, so a
        // failed pull surfaces here as success. Confirm the image actually materialized locally.
        try
        {
            await Client.Images.InspectImageAsync(image, ct).ConfigureAwait(false);
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException($"Failed to pull image '{image}': image not found on registry.", ex);
        }
    }

    // The template uses the system info a connection check last cached, as a run does. Before any has been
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

        // Reap this client's tracked containers and release the process-exit hooks it may own.
        ContainerReaper.Disarm(_client);

        _imageManager?.Dispose();
        _containerManager?.Dispose();
        _connectionProvider?.Dispose();
        _client?.Dispose();
        while (_replacedConnections.TryDequeue(out var replaced))
        {
            ContainerReaper.Disarm(replaced.Client);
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
        // Podman without root names a permission too when there is no USB bus, since it may not create the folder.
        var usbBusMissing = HostAccess.IsUsbBusMissing(ex.Message);
        if (!usbBusMissing &&
            (ex.Message.Contains("permission denied", StringComparison.OrdinalIgnoreCase) ||
            (!refusedPull && ex.Message.Contains("access denied", StringComparison.OrdinalIgnoreCase)) ||
            ex is UnauthorizedAccessException ||
            (ex is System.Net.Sockets.SocketException sex && (sex.SocketErrorCode == System.Net.Sockets.SocketError.AccessDenied || sex.NativeErrorCode == 13))))
        {
            hints += $"\n  Hint: A permission error was encountered. Ensure the current user has read/write permissions to the Docker socket, or add the user to the 'docker' group.";
        }
        if (ex.Message.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
        {
            hints += $"\n  Hint: A host port conflict was detected. Please check if another container or service is using the same port, or configure a different host port mapping.";
        }
        if (usbBusMissing)
        {
            hints += "\n  Hint: There is no USB bus where the container engine runs. Attach the board there first, on a Mac in OrbStack and on Windows with usbipd, or turn off USB Access for Programmers in the settings, under Binary Management > Container Engine.";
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

    internal static bool IsTargetingEmptyGhdlLibrary(ToolCommand command)
    {
        var exe = command.Executable ?? command.ToolName ?? "";
        if (!exe.Contains("ghdl", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (command.Arguments == null)
        {
            return false;
        }

        var args = command.Arguments.ToList();
        bool isElabOrMakeOrRun = args.Any(a => a != null && (a.Equals("-m", StringComparison.Ordinal) || a.Equals("-e", StringComparison.Ordinal) || a.Equals("-r", StringComparison.Ordinal)));
        if (!isElabOrMakeOrRun || Services.Docker.DockerCommandBuilder.GhdlReadsSourceFiles(args))
        {
            return false;
        }

        string? libraryName = null;
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == null) continue;

            if (a.StartsWith("--work=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("-work=", StringComparison.OrdinalIgnoreCase))
            {
                var parts = a.Split('=', 2);
                if (parts.Length > 1)
                {
                    var val = parts[1].Replace('\\', '/').TrimEnd('/');
                    libraryName = Path.GetFileName(val);
                }
                break;
            }
            if ((a.Equals("--work", StringComparison.OrdinalIgnoreCase) || a.Equals("-work", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Count)
            {
                var val = args[i + 1]?.Replace('\\', '/').TrimEnd('/');
                if (val != null)
                {
                    libraryName = Path.GetFileName(val);
                }
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(libraryName))
        {
            return false;
        }

        string? workdir = null;
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == null) continue;

            if (a.StartsWith("--workdir=", StringComparison.OrdinalIgnoreCase))
            {
                var parts = a.Split('=', 2);
                if (parts.Length > 1)
                {
                    workdir = parts[1];
                }
                break;
            }
            if (a.Equals("-P", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                workdir = args[i + 1];
                break;
            }
            if (a.StartsWith("-P", StringComparison.OrdinalIgnoreCase) && a.Length > 2)
            {
                workdir = a[2..];
                break;
            }
        }

        var baseDir = string.IsNullOrWhiteSpace(command.WorkingDirectory) ? Directory.GetCurrentDirectory() : command.WorkingDirectory;
        var targetDir = baseDir;
        if (!string.IsNullOrWhiteSpace(workdir))
        {
            targetDir = Path.IsPathRooted(workdir) ? workdir : Path.GetFullPath(Path.Combine(baseDir, workdir));
        }

        if (!Directory.Exists(targetDir))
        {
            return false;
        }

        try
        {
            var files = Directory.GetFiles(targetDir, $"{libraryName}-obj*.cf");
            if (files.Length > 0)
            {
                bool allEmpty = true;
                foreach (var file in files)
                {
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > 4)
                    {
                        allEmpty = false;
                        break;
                    }
                }
                return allEmpty;
            }
        }
        catch
        {
            // Fallback
        }

        return false;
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

    public async Task<(int pulled, int failed, IReadOnlyList<string> failedImages)> UpdateAllImagesAsync(Action<string>? progress = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        return await ImageManager.UpdateAllImagesAsync(progress, ct).ConfigureAwait(false);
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

    // Why the engine does not run on the kernel of this machine, or null when it does.
    private async Task<string?> ReasonEngineIsElsewhereAsync(CancellationToken ct) =>
        HostEngine.ReasonElsewhere(_daemonUri, await ConnectionProvider.GetSystemInfoAsync(ct).ConfigureAwait(false));

    // The groups that open the device nodes of the USB bus, for a run that gets the bus, else null. The engine is asked
    // before the run is built, since it alone knows whether it is rootless. An engine that has never answered, which
    // would count as one with root, and a machine without a bus fail the run before an output folder is created.
    private async Task<IReadOnlyList<string>?> ResolveUsbGroupsAsync(string executable, CancellationToken ct)
    {
        if (!Services.Docker.DockerCommandBuilder.GetsUsbBus(executable, _settingsService))
        {
            return null;
        }
        var reasonElsewhere = await ReasonEngineIsElsewhereAsync(ct).ConfigureAwait(false);
        if (ConnectionProvider.CachedSystemInfo == null)
        {
            throw new DockerExecutionException("USB Access for Programmers is on, but the container engine did not say in time whether it is rootless, which decides how it hands over the USB bus. Run the tool again.");
        }
        if (reasonElsewhere == null)
        {
            HostAccess.EnsureUsbBusExists(UsbHost);
        }
        return UsbHost.NodeGroups();
    }

    // The display for a run that opens a window while the setting is on. Where the setting has no effect, the run goes on
    // without a display, as with the setting off, and the output window says why.
    private async Task<DisplaySocket?> ResolveDisplayAsync(CancellationToken ct)
    {
        if (await ReasonEngineIsElsewhereAsync(ct).ConfigureAwait(false) is { } reason)
        {
            HostFeedback.WriteNotice($"[Docker SDK] {ContainerExtensionModule.DisplayAccessSettingTitle} has no effect here: {reason}.", Brushes.DarkOrange);
            return null;
        }
        return await Display.ResolveAsync(Services.Docker.DaemonEndpointValidator.CachedUid, ct).ConfigureAwait(false);
    }

    private CreateContainerParameters BuildContainerParameters(string image, ToolCommand command, Services.Docker.DockerCommandBuilder.ContainerMount? mount, bool? workspaceAccess, OutputFolders outputFolders, IReadOnlyList<string>? usbGroups, DisplaySocket? display, Action<string> notice)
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
          outputFolders,
          usbGroups,
          notice,
          display);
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
            HostFeedback.WriteError(RunReport.ExitedWith(command, exitCode));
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
    // processes, they write nothing to the host on their own, except for a graphical tool that nobody listens
    // to, and no handler verdict decides their result.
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

        // Decided once for the whole run: a window can stay open for hours, and the setting can change meanwhile.
        var wantsDisplay = HostDisplay.IsWantedBy(command, _settingsService);
        // OneWare starts GTKWave in the background and without handlers, so why no window opens would show nowhere.
        // What a graphical tool has no handler for goes to the output window instead.
        void Tell(Func<string, bool>? handler, Action<string> tellHost, string line) => SafeInvoke(() =>
        {
            if (handler != null)
            {
                handler(line);
            }
            else if (wantsDisplay)
            {
                tellHost(line);
            }
        });
        void TellError(string line) => Tell(command.ErrorHandler, HostFeedback.WriteError, line);
        void TellNotice(string line) => Tell(command.OutputHandler ?? command.ErrorHandler, text => HostFeedback.WriteNotice(text, Brushes.DarkOrange), line);

        // Validate the command before awaiting daemon initialization. These checks are cheap and
        // daemon-independent; running them first rejects a malformed command immediately instead of
        // first blocking on EnsureInitializedAsync, which — on a host with no reachable daemon — waits
        // on the background connect and would otherwise hang before the command is ever inspected.
        // The host shows what the error handler gets, not the returned text, so a refusal goes to both.
        (bool success, string output) Refuse(string reason)
        {
            TellError($"[Docker SDK Error] {reason}");
            return (false, reason);
        }

        // An empty path counts like none, as when the request is built.
        var executable = ((string.IsNullOrWhiteSpace(command.Executable) ? command.ToolName : command.Executable) ?? string.Empty).Trim('\r', '\n', ' ', '\t');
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

        if (IsTargetingEmptyGhdlLibrary(command))
        {
            _console.SdkLog(command, "[Docker SDK] Bypassing GHDL make/elaboration on empty library targeting to prevent compilation failures.", RankInfo);
            return (true, string.Empty);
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

            if (!OperatingSystem.IsWindows())
            {
                await Services.Docker.DaemonEndpointValidator.EnsureUnixIdsLoadedAsync(ct).ConfigureAwait(false);
            }

            var display = wantsDisplay ? await ResolveDisplayAsync(ct).ConfigureAwait(false) : null;

            _console.SdkLog(command, $"[Docker SDK] Resolving image for tool '{executable}'...", RankInfo);
            (image, var imageSource) = ResolveImage(command);

            _console.SdkLog(command, $"[Docker SDK] Resolved image: {image} ({imageSource})", RankInfo);

            _console.SdkLog(command, $"[Docker SDK] Building container parameters...", RankInfo);
            var usbGroups = await ResolveUsbGroupsAsync(executable, ct).ConfigureAwait(false);
            // Building the parameters also runs the bind check, before any output folder is created.
            var createParams = BuildContainerParameters(image, command, mount, workspaceAccess, outputFolders, usbGroups, display, TellNotice);

            _console.SdkLog(command, $"[Docker SDK] Cmd = [{string.Join(", ", createParams.Cmd ?? [])}]", RankInfo);
            _console.SdkLog(command, $"[Docker SDK] WorkingDir = {createParams.WorkingDir}, Binds = [{string.Join(", ", createParams.HostConfig?.Binds ?? [])}]", RankInfo);

            _console.SdkLog(command, $"[Docker SDK] Ensuring image '{image}' is available...", RankInfo);
            // One runner for the whole run, even if a connection built anew meanwhile replaces the current one.
            var runner = _runner!;
            imageDigest = await runner.EnsureImageAsync(image, command, ct).ConfigureAwait(false);
            _console.SdkLog(command, $"[Docker SDK] Image ready. Digest = {imageDigest ?? "(none)"}", RankInfo);

            // A pull can take long, and a writing run in the same project can replace a folder or a .git with a
            // symbolic link meanwhile; the binds are checked once more right before the container is created.
            // Building the parameters refuses a run without a mount, so the mount is known here.
            Services.Docker.DockerCommandBuilder.RecheckBinds(createParams,
                mount ?? throw new InvalidOperationException("The run was built without a mount."));
            if (display != null)
            {
                await HostDisplay.EnsureUsableAsync(display, Services.Docker.DaemonEndpointValidator.CachedUid, ct).ConfigureAwait(false);
            }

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
                    TellError($"[Docker SDK] {errorMessage}");
                }
                outcome?.RecordCancellation();
                return (false, result.output);
            }

            if (display != null && HostDisplay.HintFor(result.output) is { } hint)
            {
                SafeInvoke(() => HostFeedback.WriteError(hint));
            }
            else if (exitCode != 0 && wantsDisplay && command.ErrorHandler == null)
            {
                var lastLines = result.output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(10);
                TellError(string.Join('\n', lastLines.Prepend(RunReport.ExitedWith(command, exitCode))));
            }

            _console.SdkLog(command, $"[Docker SDK] Container finished. Exit code: {exitCode}", RankInfo);
            outcome?.RecordExit(exitCode);
            return (exitCode == 0, result.output);
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            outcome?.RecordCancellation();
            // Timed out only when the timeout fired and the caller did not cancel, as for a cancelled container above.
            var timedOut = timeoutMinutes > 0 && timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested;
            errorMessage = timedOut
              ? $"Execution timed out after {timeoutMinutes:N0} minute(s)."
              : "Operation cancelled.";
            // ExecuteAsync reports a cancellation to the host; only a timeout needs a line saying why the run stopped.
            if (timedOut)
                TellError($"[Docker SDK] {errorMessage}");
            else
                _console.SdkLog(command, $"[Docker SDK] {errorMessage}", RankInfo);
            return (false, "Cancelled");
        }
        catch (Exception ex)
        {
            errorMessage = ScrubUserPaths(ex.Message);
            var namedPipe = _daemonUri?.Scheme.Equals("npipe", StringComparison.OrdinalIgnoreCase) == true;
            var err = ScrubUserPaths($"[Docker SDK Error] {ex.GetType().Name}: {ex.Message}") + FailureHints(ex, image, namedPipe);
            TellError(err);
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
