using System.Collections.Concurrent;
using Docker.DotNet;
using Docker.DotNet.Models;
using OneWare.Essentials.Services;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Tracks live containers and force-reaps them on process exit, Ctrl-C, or strategy disposal, so an abrupt
/// shutdown cannot leave orphaned containers behind. Process-global by nature — a single set of exit
/// handlers and one tracked-container registry — hence static: the first client to <see cref="TryArm"/>
/// becomes the owner and drives teardown.
/// </summary>
internal static class ContainerReaper
{
    // Each container with the client of its own engine: after a change of the socket, runs of two engines can be alive.
    private static readonly ConcurrentDictionary<string, (DockerClient Client, bool AutoRemove)> Active = new(StringComparer.Ordinal);
    private static DockerClient? _clientForCleanup;
    private static int _cleanupExecuted;
    private static ConsoleCancelEventHandler? _cancelKeyPressHandler;

    /// <summary>Begin tracking a container (by ID or name) so it is stopped, and optionally removed, on shutdown.</summary>
    internal static void Track(DockerClient client, string idOrName, bool autoRemove) => Active.TryAdd(idOrName, (client, autoRemove));

    /// <summary>Stop tracking a container that has already been dealt with.</summary>
    internal static void Untrack(string idOrName) => Active.TryRemove(idOrName, out _);

    /// <summary>
    /// The parameters of every removal the extension does on its own: it takes the anonymous volumes of the container
    /// along, as the daemon does for a container created with <c>--rm</c>.
    /// </summary>
    internal static ContainerRemoveParameters RemovalWithVolumes => new() { Force = true, RemoveVolumes = true };

    /// <summary>
    /// Installs process-exit and Ctrl-C reaping for <paramref name="client"/>, once per process. Returns
    /// true if this call became the owner (installed the handlers); false if another client already owns
    /// teardown.
    /// </summary>
    internal static bool TryArm(DockerClient client)
    {
        if (Interlocked.CompareExchange(ref _clientForCleanup, client, null) is null)
        {
            AppDomain.CurrentDomain.ProcessExit += OnShutdown;
            _cancelKeyPressHandler = (s, e) => OnShutdown(s, e);
            Console.CancelKeyPress += _cancelKeyPressHandler;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Hands teardown from <paramref name="previous"/> to <paramref name="next"/> when a connection replaces
    /// another, without reaping: runs of the previous client may still be in flight, and their containers stay
    /// tracked with it. Arms <paramref name="next"/> when nobody owns teardown yet; leaves another owner alone.
    /// </summary>
    internal static void HandOver(DockerClient? previous, DockerClient next)
    {
        if (previous != null && Interlocked.CompareExchange(ref _clientForCleanup, next, previous) == previous)
        {
            return;
        }
        TryArm(next);
    }

    /// <summary>
    /// Disposal counterpart of <see cref="TryArm"/>: if <paramref name="client"/> is the current owner,
    /// unregisters the handlers and reaps the tracked containers with their still-valid clients, then re-enables
    /// reaping so a later owner can still clean up on exit. A null or non-owning client is a no-op.
    /// </summary>
    internal static void Disarm(DockerClient? client)
    {
        if (client != null &&
            Interlocked.CompareExchange(ref _clientForCleanup, null, client) == client)
        {
            AppDomain.CurrentDomain.ProcessExit -= OnShutdown;
            if (_cancelKeyPressHandler != null)
            {
                try
                {
                    Console.CancelKeyPress -= _cancelKeyPressHandler;
                }
                catch
                {
                    // Ignore Console unregistration errors on shutdown
                }
                _cancelKeyPressHandler = null;
            }

            // The CAS above already nulled the owner field, so the unregistered ProcessExit handler is now a
            // no-op and cannot perform this cleanup; run it here. Guard against a
            // ProcessExit firing concurrently, then re-arm so a later strategy instance still cleans up on exit.
            if (Interlocked.Exchange(ref _cleanupExecuted, 1) == 0)
            {
                ReapAll();
            }
            Volatile.Write(ref _cleanupExecuted, 0);
        }
    }

    private static void OnShutdown(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _cleanupExecuted, 1) != 0)
        {
            return;
        }
        if (_clientForCleanup != null)
        {
            ReapAll();
        }
    }

    // Stops and force-removes every tracked container through its own client, concurrently, under a
    // single shared time budget, rather than blocking the caller (Dispose can run on the UI thread) for up
    // to 2 s per container in sequence.
    internal static void ReapAll()
    {
        var keys = Active.Keys;
        if (keys.Count == 0)
        {
            return;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var tasks = new List<Task>();
        foreach (var key in keys)
        {
            if (Active.TryRemove(key, out var tracked))
            {
                tasks.Add(StopAndRemoveContainerAsync(tracked.Client, key, tracked.AutoRemove, cts.Token));
            }
        }

        try
        {
            // Synchronous block is intentional: the reaper runs from Dispose and the ProcessExit handler,
            // neither of which has an async context to await into. Scope the suppression to this one site.
#pragma warning disable VSTHRD002
            Task.WhenAll(tasks).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }
        catch (Exception)
        {
            // Best effort on exit
        }
    }

    internal static async Task StopAndRemoveContainerAsync(DockerClient client, string key, bool shouldAutoRemove, CancellationToken ct)
    {
        try
        {
            await client.Containers.StopContainerAsync(key, new ContainerStopParameters { WaitBeforeKillSeconds = 1 }, ct).ConfigureAwait(false);
            if (shouldAutoRemove)
            {
                await client.Containers.RemoveContainerAsync(key, RemovalWithVolumes, ct).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Best effort per container
        }
    }

    /// <summary>
    /// Removes, at startup, the stopped containers that an earlier session left behind: every exited, dead or
    /// created container that carries <see cref="ContainerExtensionModule.ContainerOwnerLabel"/> and whose name
    /// starts with the Container Name Prefix; when the prefix is empty, the label decides alone. A container without
    /// the label stays, whatever its name: it belongs
    /// to another tool or to an earlier version of the extension. With Auto-Remove off the user keeps stopped
    /// containers on purpose, so nothing is removed. A failure to remove one is recorded and the sweep goes on;
    /// a cancellation ends it.
    /// </summary>
    internal static async Task ReapLeftoverContainersAsync(IContainerOperations containers, ISettingsService? settings, CancellationToken ct)
    {
        if (!settings.SafeGetSetting(ContainerExtensionModule.AutoRemoveSetting, true))
        {
            return;
        }

        var prefix = (settings.SafeGetSetting(ContainerExtensionModule.ContainerNamePrefixSetting, (string?)null) ?? "").Trim();
        var filters = new Dictionary<string, IDictionary<string, bool>>(StringComparer.Ordinal)
        {
            { "status", new Dictionary<string, bool>(StringComparer.Ordinal) { { "exited", true }, { "dead", true }, { "created", true } } },
            { "label", new Dictionary<string, bool>(StringComparer.Ordinal) { { $"{ContainerExtensionModule.ContainerOwnerLabel}=true", true } } },
        };
        if (prefix.Length > 0)
        {
            filters["name"] = new Dictionary<string, bool>(StringComparer.Ordinal) { { prefix, true } };
        }

        var leftovers = await containers.ListContainersAsync(new ContainersListParameters { All = true, Filters = filters }, ct).ConfigureAwait(false);
        if (leftovers == null)
        {
            return;
        }

        foreach (var container in leftovers)
        {
            if (container == null || string.IsNullOrEmpty(container.ID)) continue;
            var matchesPrefix = prefix.Length == 0 || (container.Names != null && container.Names.Any(n =>
                n != null && (n.StartsWith(prefix, StringComparison.Ordinal) ||
                             n.StartsWith($"/{prefix}", StringComparison.Ordinal))));
            var ownedByTheExtension = container.Labels != null
                && container.Labels.TryGetValue(ContainerExtensionModule.ContainerOwnerLabel, out var owner)
                && string.Equals(owner, "true", StringComparison.Ordinal);
            if (!matchesPrefix || !ownedByTheExtension) continue;
            var names = container.Names != null ? string.Join(", ", container.Names) : container.ID;
            try
            {
                await containers.RemoveContainerAsync(container.ID, RemovalWithVolumes, ct).ConfigureAwait(false);
                await Console.Out.WriteLineAsync($"[ContainerExtension] Reaped dangling container: {names}").ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                ContainerTelemetry.TrackError("ContainerExtensionModule", $"Failed to reap container {names}", ex);
            }
        }
    }
}
