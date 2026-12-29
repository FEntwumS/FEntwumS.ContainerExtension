using Docker.DotNet;
using Docker.DotNet.Models;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Manages the connection lifecycle and health state of the Docker daemon.
/// Automatically detects disconnects and tracks system information.
/// </summary>
public sealed class DockerConnectionProvider : IDisposable
{
    private readonly DockerClient _client;
    private volatile bool _lastSystemInfoSucceeded = true;
    private volatile bool _lastStateConnected = true;
    private readonly System.Threading.Lock _stateLock = new();

    private SystemInfoResponse? _cachedSystemInfo;
    private long _systemInfoCacheExpiration;
    // While /info stalls, when the next run asks it again.
    private long _runsAskAgainAt;
    private readonly System.Threading.Lock _systemInfoLock = new();

    private Task<SystemInfoResponse?>? _activeSystemInfoTask;
    private readonly SemaphoreSlim _connectionSemaphore = new(1, 1);
    private volatile bool _disposed;

    public SystemInfoResponse? CachedSystemInfo
    {
        get
        {
            lock (_systemInfoLock)
            {
                return _cachedSystemInfo;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="info"/> describes a rootless runtime, which advertises "name=rootless" in the
    /// SecurityOptions of /info. Without system info (none read yet, or a runtime whose /info could not be
    /// read) the answer is false, so the rootful uid:gid path applies: correct for Docker, OrbStack and
    /// rootful Podman.
    /// </summary>
    internal static bool IsRootless(SystemInfoResponse? info)
        => info?.SecurityOptions?.Any(
            o => o != null && o.Contains("name=rootless", StringComparison.OrdinalIgnoreCase)) ?? false;

    public DockerConnectionProvider(DockerClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async ValueTask<bool> PingAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_client.System == null)
        {
            lock (_stateLock)
            {
                _lastStateConnected = false;
            }
            return false;
        }

        try
        {
            await _connectionSemaphore.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Provider disposed concurrently while acquiring the connection gate.
            return false;
        }
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            try
            {
                await _client.System.PingAsync(timeoutCts.Token).ConfigureAwait(false);
                lock (_stateLock)
                {
                    if (!_lastStateConnected)
                    {
                        ContainerTelemetry.TrackError("DockerConnectionProvider", "Daemon ping recovered", null, "Connection restored");
                    }
                    _lastStateConnected = true;
                }
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (_stateLock)
                {
                    if (_lastStateConnected)
                    {
                        _lastStateConnected = false;
                        ContainerTelemetry.TrackError("DockerConnectionProvider", "Daemon ping failed (first failure)", ex);
                    }
                }
                return false;
            }
        }
        finally
        {
            try { _connectionSemaphore.Release(); }
            catch (ObjectDisposedException) { /* provider disposed concurrently; nothing to release */ }
        }
    }

    /// <summary>
    /// Asks for the system info before a run is built, which takes it from <see cref="CachedSystemInfo"/>. Some engines
    /// can stall /info while everything a run needs works, so once a question ran out of its time, no run waits for
    /// another one for a minute. The dashboard asks at every refresh.
    /// </summary>
    internal async Task RefreshSystemInfoForRunAsync(CancellationToken ct)
    {
        lock (_systemInfoLock)
        {
            if (Environment.TickCount64 < _runsAskAgainAt)
            {
                return;
            }
        }
        await GetSystemInfoAsync(ct).ConfigureAwait(false);
    }

    public async Task<SystemInfoResponse?> GetSystemInfoAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Task<SystemInfoResponse?> task;
        lock (_systemInfoLock)
        {
            if (_cachedSystemInfo != null && Environment.TickCount64 < _systemInfoCacheExpiration)
            {
                return _cachedSystemInfo;
            }
            if (_activeSystemInfoTask == null)
            {
                var t = RetrieveSystemInfoInternalAsync(CancellationToken.None);
                if (!t.IsCompleted)
                {
                    _activeSystemInfoTask = t;
                }
                task = t;
            }
            else
            {
                task = _activeSystemInfoTask;
            }
        }

        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<SystemInfoResponse?> RetrieveSystemInfoInternalAsync(CancellationToken ct)
    {
        if (_client.System == null)
        {
            lock (_stateLock)
            {
                _lastSystemInfoSucceeded = false;
            }
            lock (_systemInfoLock)
            {
                _activeSystemInfoTask = null;
            }
            return null;
        }

        try
        {
            await _connectionSemaphore.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Provider disposed concurrently while acquiring the connection gate.
            lock (_stateLock)
            {
                _lastSystemInfoSucceeded = false;
            }
            return null;
        }
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            try
            {
                var info = await _client.System.GetSystemInfoAsync(timeoutCts.Token).ConfigureAwait(false);
                lock (_stateLock)
                {
                    if (!_lastSystemInfoSucceeded)
                    {
                        ContainerTelemetry.TrackError("DockerConnectionProvider", "GetSystemInfoAsync recovered", null, "Connection restored");
                    }
                    _lastSystemInfoSucceeded = true;
                }
                lock (_systemInfoLock)
                {
                    _cachedSystemInfo = info;
                    _systemInfoCacheExpiration = Environment.TickCount64 + 10_000; // Cache for 10 seconds
                    _runsAskAgainAt = 0;
                }
                return info;
            }
            catch (OperationCanceledException)
            {
                lock (_stateLock)
                {
                    _lastSystemInfoSucceeded = false;
                }
                lock (_systemInfoLock)
                {
                    _runsAskAgainAt = Environment.TickCount64 + 60_000;
                }
                return null;
            }
            catch (ObjectDisposedException)
            {
                lock (_stateLock)
                {
                    _lastSystemInfoSucceeded = false;
                }
                return null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (_stateLock)
                {
                    if (_lastSystemInfoSucceeded)
                    {
                        _lastSystemInfoSucceeded = false;
                        ContainerTelemetry.TrackError("DockerConnectionProvider", "GetSystemInfoAsync failed (first failure)", ex);
                    }
                }
                return null;
            }
        }
        finally
        {
            try { _connectionSemaphore.Release(); }
            catch (ObjectDisposedException) { /* provider disposed concurrently; nothing to release */ }
            lock (_systemInfoLock)
            {
                _activeSystemInfoTask = null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connectionSemaphore.Dispose();
        GC.SuppressFinalize(this);
    }
}
