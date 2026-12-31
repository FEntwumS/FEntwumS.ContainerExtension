using System.Diagnostics;
using System.Text;
using Docker.DotNet;
using Docker.DotNet.Models;
using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;
using static ContainerExtension.Services.Docker.DockerToolConsole;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Owns the container run mechanics for a connected daemon: pulling the image per the configured pull
/// policy, creating/starting the container, streaming and capturing stdout/stderr, sampling resource
/// usage, and stopping/removing on completion or cancellation. Extracted from
/// <see cref="DockerExecutionStrategy"/>, which prepares the inputs and orchestrates fallback/telemetry
/// around each run.
/// </summary>
internal sealed class ContainerRunner
{
    private readonly DockerClient _client;
    private readonly ISettingsService _settings;
    private readonly DockerToolConsole _console;
    private readonly Uri _daemonUri;

    internal ContainerRunner(DockerClient client, ISettingsService settings, DockerToolConsole console, Uri daemonUri)
    {
        _client = client;
        _settings = settings;
        _console = console;
        _daemonUri = daemonUri;
    }

    /// <summary>
    /// Whether a run pulls its image under the given pull policy. A build-only image is on no registry, so it is
    /// never pulled, whatever the policy: a pull could only fail, or fetch an image that someone else has
    /// published under that name.
    /// </summary>
    internal static bool ShouldPull(string image, string pullPolicy, bool imageExistsLocally) =>
        !ContainerExtensionModule.IsBuildOnlyImage(image) && pullPolicy switch
        {
            "always" => true,
            "never" => false,
            _ => !imageExistsLocally
        };

    /// <summary>
    /// Makes sure that <paramref name="image"/> is on this machine, as the pull policy says, and returns what
    /// <see cref="ImagePull.DigestOf"/> says of it. Calls <paramref name="pullStarts"/> right before a pull, with whether
    /// the image is on this machine already.
    /// </summary>
    internal async Task<string> EnsureImageAsync(string image, ToolCommand command, CancellationToken ct, Action<bool>? pullStarts = null)
    {
        ImageInspectResponse? local = null;
        var pullPolicy = _settings.SafeGetSetting<string>(ContainerExtensionModule.PullPolicySetting, "if-not-present");

        try
        {
            local = await _client.Images.InspectImageAsync(image, ct).ConfigureAwait(false);
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Not on this machine yet.
        }

        if (local is null && ContainerExtensionModule.IsBuildOnlyImage(image))
        {
            throw new InvalidOperationException($"Image '{image}' not found locally; it is built, not pulled.");
        }

        if (local is null && string.Equals(pullPolicy, "never", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Image '{image}' not found locally and pull policy is 'never'.");
        }

        if (local is null || ShouldPull(image, pullPolicy, imageExistsLocally: true))
        {
            _console.SdkLog(command, local != null
              ? $"[Docker SDK] Pull policy 'always' — refreshing '{image}'..."
              : $"[Docker SDK] Image '{image}' not found locally. Pulling...");
            pullStarts?.Invoke(local != null);

            try
            {
                await PullAsync(image, command, ct).ConfigureAwait(false);
                local = await _client.Images.InspectImageAsync(image, ct).ConfigureAwait(false);
                _console.SdkLog(command, $"[Docker SDK] Pull complete for '{image}'.");
            }
            catch (Exception ex) when (local != null && ex is not OperationCanceledException)
            {
                Warn(command, $"The pull of '{image}' failed ({ex.Message}). The run uses the local image {local.ID.ShortId()}, which can be older.");
            }
        }

        return ImagePull.DigestOf(image, local);
    }

    // Pulls for the platform of the setting and, when that is refused, for the one the daemon chooses.
    private async Task PullAsync(string image, ToolCommand command, CancellationToken ct)
    {
        void LogProgress(JSONMessage message)
        {
            var text = $"{message.Status} {message.ProgressMessage}".Trim();
            if (text.Length > 0)
            {
                _console.SdkLog(command, $"[Docker Pull] {text}");
            }
        }

        var platform = ImagePull.PlatformOf(_settings);
        try
        {
            await ImagePull.PullAsync(_client, image, platform, LogProgress, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (platform != null && ex is not OperationCanceledException)
        {
            Warn(command, $"The pull of '{image}' for {platform} failed ({ex.Message}). It is tried again without a platform.");
            await ImagePull.PullAsync(_client, image, null, LogProgress, ct).ConfigureAwait(false);
        }
    }

    // OomKilled is also set on exit code 137 alone when the container cannot be inspected; OomReported only when the
    // engine says that a process of the container was killed for lack of memory.
    internal record ResourceProfile(long PeakMemoryBytes, double MaxCpuPercent, int SampleCount, bool OomKilled, bool OomReported = false);

    // Merge a late-arriving stats profile into whatever the run already captured. An earlier capture always
    // wins, so the OOM correction applied after container inspect is never overwritten by the stats sampler
    // (which reports OomKilled=false); the late profile is adopted only when nothing was captured yet.
    internal static ResourceProfile? MergeLateResourceProfile(ResourceProfile? captured, ResourceProfile? late)
        => captured ?? late;

    private async Task<ResourceProfile?> CollectResourceStatsAsync(
      string containerId, ToolCommand command, CancellationToken ct)
    {
        long peakMemory = 0;
        double maxCpu = 0;
        int sampleCount = 0;
        long prevCpuTotal = 0;
        long prevSystemTotal = 0;
        var statsLock = new System.Threading.Lock();

        try
        {
            var progress = new InlineProgress<ContainerStatsResponse>(stats =>
            {
                if (stats.MemoryStats?.Usage > 0)
                {
                    var currentMem = (long)stats.MemoryStats.Usage;
                    long current;
                    do { current = Interlocked.Read(ref peakMemory); }
                    while (currentMem > current && Interlocked.CompareExchange(ref peakMemory, currentMem, current) != current);
                }

                if (stats.CPUStats?.CPUUsage?.TotalUsage > 0 && stats.CPUStats?.SystemUsage > 0)
                {
                    var cpuTotal = (long)stats.CPUStats.CPUUsage.TotalUsage;
                    var systemTotal = (long)stats.CPUStats.SystemUsage;
                    var onlineCpus = (int)(stats.CPUStats.OnlineCPUs > 0 ? stats.CPUStats.OnlineCPUs : 1);

                    lock (statsLock)
                    {
                        if (prevCpuTotal > 0 && prevSystemTotal > 0)
                        {
                            var cpuDelta = (double)(cpuTotal - prevCpuTotal);
                            var systemDelta = (double)(systemTotal - prevSystemTotal);
                            if (systemDelta > 0 && onlineCpus > 0)
                            {
                                var cpuPercent = (cpuDelta / systemDelta) * onlineCpus * 100.0;
                                var currentMax = Volatile.Read(ref maxCpu);
                                while (cpuPercent > currentMax && Interlocked.CompareExchange(ref maxCpu, cpuPercent, currentMax) != currentMax)
                                {
                                    currentMax = Volatile.Read(ref maxCpu);
                                }
                            }
                        }
                        prevCpuTotal = cpuTotal;
                        prevSystemTotal = systemTotal;
                    }
                }
                Interlocked.Increment(ref sampleCount);
            });

            await _client.Containers.GetContainerStatsAsync(
              containerId, new ContainerStatsParameters { Stream = true }, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* Ignore */ }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _console.SdkLog(command, $"[Docker SDK] Stats collection ended: {ex.Message}", RankInfo);
        }

        if (Interlocked.CompareExchange(ref sampleCount, 0, 0) == 0) return null;
        return new ResourceProfile(Interlocked.Read(ref peakMemory), Math.Round(Volatile.Read(ref maxCpu), 1), sampleCount, false);
    }

    private const string NoExitCode = "The answer of the container engine ended before it said how the tool ended. Run the tool again.";
    private const string EngineStopped = "The container engine stopped while the tool ran, so how the tool ended is unknown. Start the engine and run the tool again.";

    // How long the output of a tool that has ended may pause, and how long the rest of it may take in all. The output that
    // is still on its way ends by itself; the limits serve an engine that never ends the stream.
    private static readonly TimeSpan OutputPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OutputRest = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Waits for <paramref name="reading"/>, which reads the output of a tool that has ended, as long as
    /// <paramref name="received"/> grows within every <paramref name="pause"/> and no longer than about
    /// <paramref name="rest"/>. False when the reading had not come to an end by then.
    /// </summary>
    internal static async Task<bool> OutputEndedAsync(Task reading, Func<long> received, TimeSpan pause, TimeSpan rest)
    {
        var waited = Stopwatch.StartNew();
        long before;
        do
        {
            before = received();
            try
            {
                await reading.WaitAsync(pause, CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException) when (!reading.IsCompleted)
            {
                // Still open; go on while something arrives.
            }
        }
        while (received() != before && waited.Elapsed < rest);
        return false;
    }

    private async Task<bool> EngineAnswersAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await _client.System.PingAsync(limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    internal async Task<(long exitCode, string output, bool wasCancelled, ResourceProfile? profile)> RunContainerAsync(
      CreateContainerParameters createParams, ToolCommand command, CancellationToken ct, HandlerVerdict? verdict = null)
    {
        // The tool's own lines go through the verdict, so a handler that rejects one fails the run.
        var outputHandler = verdict is null ? command.OutputHandler : verdict.Track(command.OutputHandler);
        var errorHandler = verdict is null ? command.ErrorHandler : verdict.Track(command.ErrorHandler);
        var outputBuilder = new StringBuilder();
        var executable = (command.Executable ?? command.ToolName ?? string.Empty).Replace("\r", "");
        long exitCode = -1;
        // Written from the cancellation-callback thread and read on the main path; accessed via
        // Volatile to establish the cross-thread happens-before the EOF-drain decision relies on.
        int wasCancelledFlag = 0;

        // Docker.DotNet's AttachContainerAsync only accepts a write-closable (socket) transport: it
        // rejects any hijacked stream whose CanCloseWrite is false with
        // NotSupportedException("Cannot shutdown write on this transport"). The Windows named-pipe
        // stream reports CanCloseWrite == false, so attach is unusable over npipe — the Docker Desktop
        // default endpoint. Since the strategy only ever reads stdout/stderr and never writes stdin, on
        // npipe it streams output through the non-hijacked logs-follow endpoint instead: same
        // multiplexed framing, no write-close requirement.
        var useLogsStreaming = _daemonUri?.Scheme.Equals("npipe", StringComparison.OrdinalIgnoreCase) == true;
        // The run removes its container itself, in the finally below, and never leaves that to the daemon: a tool can
        // end before the run asks for its exit code or, on npipe, for its output, and the daemon would have removed
        // the container by then. The run and the reaper follow the user's Auto-Remove setting as captured here.
        var autoRemove = createParams.HostConfig?.AutoRemove ?? true;
        if (createParams.HostConfig is not null)
        {
            createParams.HostConfig.AutoRemove = false;
        }

        // Track the container by its unique name BEFORE creating it, closing the window in which the
        // container exists on the daemon but is not yet tracked by ID: if the process is torn down in that
        // window the exit reaper (CleanupContainers) can still stop/remove it, since Docker accepts a name
        // or an ID. Once the ID is tracked, drop the name entry so teardown and the reaper key off the ID.
        var containerName = createParams.Name;
        var trackByName = !string.IsNullOrEmpty(containerName);
        if (trackByName)
        {
            ContainerReaper.Track(_client, containerName!, autoRemove);
        }

        string containerId;
        try
        {
            var container = await _client.Containers.CreateContainerAsync(createParams, ct).ConfigureAwait(false);
            containerId = container.ID;
        }
        catch
        {
            if (trackByName)
            {
                ContainerReaper.Untrack(containerName!);
            }
            throw;
        }
        ContainerReaper.Track(_client, containerId, autoRemove);
        if (trackByName)
        {
            ContainerReaper.Untrack(containerName!);
        }

        var cancelRegistration = ct.CanBeCanceled
          ? ct.Register(() =>
          {
              Volatile.Write(ref wasCancelledFlag, 1);
              try
              {
                  // CancellationToken.None, not ct: this callback runs because ct was cancelled, and ct would
                  // abort the very stop it requests.
                  var stopTask = _client.Containers.StopContainerAsync(containerId,
                new ContainerStopParameters { WaitBeforeKillSeconds = 2 }, CancellationToken.None);
#pragma warning disable VSTHRD110
                  stopTask.ContinueWith(t =>
    {
        if (t.IsFaulted)
            ContainerTelemetry.TrackError("DockerExecutionStrategy",
          $"Async container stop failed for '{containerId.ShortId()}'", t.Exception?.InnerException);
    }, TaskScheduler.Default);
#pragma warning restore VSTHRD110
              }
              catch (Exception ex) when (ex is not OutOfMemoryException)
              {
                  ContainerTelemetry.TrackError("DockerExecutionStrategy", $"Cancel-time container stop failed for '{containerId.ShortId()}'", ex);
              }
          })
          : (CancellationTokenRegistration?)null;

        ResourceProfile? profile = null;
        Task? readTask = null;
        Task<ResourceProfile?>? statsTask = null;
        CancellationTokenSource? statsCts = null;
        CancellationTokenSource? readCts = null;
        long received = 0;
        // Hoisted out of a using-declaration so it is disposed in the finally AFTER readTask drains; a using
        // here would dispose the stream while the read loop could still touch it on an early-throw path.
        MultiplexedStream? stream = null;

        try
        {
            _console.SdkLog(command, $"[Docker SDK] Spawning {executable} in {createParams.Image}...");
            _console.SdkLog(command, $"[Docker SDK] Command: {string.Join(" ", createParams.Cmd ?? [])}", RankInfo);

            readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var readToken = readCts.Token;

            var containerStopwatch = Stopwatch.StartNew();
            if (useLogsStreaming)
            {
                // npipe: no hijacked attach. Start first, then follow the container's log stream. The
                // logging driver captures stdout/stderr from process start, so opening the stream after
                // the start call loses no output; the framing is identical to a non-TTY attach.
                await _client.Containers.StartContainerAsync(containerId, new ContainerStartParameters(), ct).ConfigureAwait(false);
                _console.SdkLog(command, $"[Docker SDK] Container {containerId.ShortId()} started.", RankInfo);
                stream = await _client.Containers.GetContainerLogsAsync(
                  containerId, false,
                  new ContainerLogsParameters { ShowStdout = true, ShowStderr = true, Follow = true, Timestamps = false }, ct).ConfigureAwait(false);
            }
            else
            {
                // Socket transports (unix/tcp): attach before start so no early output can be missed.
                stream = await _client.Containers.AttachContainerAsync(
                  containerId, false,
                  new ContainerAttachParameters { Stream = true, Stdout = true, Stderr = true }, ct).ConfigureAwait(false);
                await _client.Containers.StartContainerAsync(containerId, new ContainerStartParameters(), ct).ConfigureAwait(false);
                _console.SdkLog(command, $"[Docker SDK] Container {containerId.ShortId()} started.", RankInfo);
            }

            readTask = Task.Run(async () =>
            {
                var buffer = new byte[8192];
                var stdoutLines = new OutputLines();
                var stderrLines = new OutputLines();
                var stdoutDecoder = Encoding.UTF8.GetDecoder();
                var stderrDecoder = Encoding.UTF8.GetDecoder();
                var charBuf = System.Buffers.ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(buffer.Length));

                try
                {
                    while (!readToken.IsCancellationRequested)
                    {
                        readToken.ThrowIfCancellationRequested();
                        var result = await stream.ReadOutputAsync(buffer, 0, buffer.Length, readToken).ConfigureAwait(false);
                        if (result.EOF) break;
                        Interlocked.Add(ref received, result.Count);

                        int charCount;
                        if (result.Target == MultiplexedStream.TargetStream.StandardError)
                        {
                            charCount = stderrDecoder.GetChars(buffer, 0, result.Count, charBuf, 0, flush: false);
                            var textSpan = charBuf.AsSpan(0, charCount);
                            lock (outputBuilder)
                            {
                                AppendCapped(outputBuilder, textSpan);
                            }
                            Deliver(stderrLines.Add(textSpan), errorHandler);
                        }
                        else
                        {
                            charCount = stdoutDecoder.GetChars(buffer, 0, result.Count, charBuf, 0, flush: false);
                            var textSpan = charBuf.AsSpan(0, charCount);
                            lock (outputBuilder)
                            {
                                AppendCapped(outputBuilder, textSpan);
                            }
                            Deliver(stdoutLines.Add(textSpan), outputHandler);
                        }
                    }
                }
                catch (OperationCanceledException) { /* Ignore */ }
                finally
                {
                    // Flush any bytes held back by the decoders (an incomplete trailing multibyte
                    // sequence at EOF) before returning the rented buffer, so no output is lost.
                    try
                    {
                        var tailOut = stdoutDecoder.GetChars(buffer, 0, 0, charBuf, 0, flush: true);
                        if (tailOut > 0)
                        {
                            var tailSpan = charBuf.AsSpan(0, tailOut);
                            lock (outputBuilder) { AppendCapped(outputBuilder, tailSpan); }
                            Deliver(stdoutLines.Add(tailSpan), outputHandler);
                        }
                        var tailErr = stderrDecoder.GetChars(buffer, 0, 0, charBuf, 0, flush: true);
                        if (tailErr > 0)
                        {
                            var tailSpan = charBuf.AsSpan(0, tailErr);
                            lock (outputBuilder) { AppendCapped(outputBuilder, tailSpan); }
                            Deliver(stderrLines.Add(tailSpan), errorHandler);
                        }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // Best-effort decoder flush; ignore decoding faults on the tail.
                    }

                    System.Buffers.ArrayPool<char>.Shared.Return(charBuf);
                    Deliver(stdoutLines.End(), outputHandler);
                    Deliver(stderrLines.End(), errorHandler);
                }
            }, CancellationToken.None);

            statsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            statsTask = CollectResourceStatsAsync(containerId, command, statsCts.Token);

            try
            {
                var wait = await _client.Containers.WaitContainerAsync(containerId, ct).ConfigureAwait(false);
                // An engine that ends while the request waits can end its answer before anything stands in it.
                exitCode = (wait ?? throw new IOException(NoExitCode)).StatusCode;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Volatile.Write(ref wasCancelledFlag, 1);
                // The strategy reports the cancellation to the host; this notice is a diagnostic, not output of the tool.
                _console.SdkLog(command, "[Docker SDK] Container execution was cancelled.", RankInfo);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException or DockerApiException))
            {
                // The connection broke. Only when no engine answers any more is that known to be why.
                if (await EngineAnswersAsync(ct).ConfigureAwait(false))
                {
                    throw;
                }
                ct.ThrowIfCancellationRequested();
                throw new DockerExecutionException(EngineStopped, ex);
            }

            if (statsCts != null) await statsCts.CancelAsync().ConfigureAwait(false);

            // What the tool wrote before it ended can still be on its way, so a run that was not cancelled reads on to the
            // end of the stream before it stops the reading.
            if (Volatile.Read(ref wasCancelledFlag) == 0
                && !await OutputEndedAsync(readTask, () => Interlocked.Read(ref received), OutputPause, OutputRest).ConfigureAwait(false))
            {
                Warn(command, "The tool has ended, but the engine did not end its output, so the last lines can be missing.");
            }
            await readCts.CancelAsync().ConfigureAwait(false);
            await readTask.ConfigureAwait(false);

            try { profile = await statsTask.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                ContainerTelemetry.TrackError("DockerExecutionStrategy", "Resource stats collection timed out", null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ContainerTelemetry.TrackError("DockerExecutionStrategy", "Resource stats collection failed", ex);
            }

            try
            {
                var inspect = await _client.Containers.InspectContainerAsync(containerId, ct).ConfigureAwait(false);
                if (inspect.State.OOMKilled)
                {
                    // Synthesize a minimal profile when OOM is detected but no stats sample was
                    // captured (very short-lived container), so the OOM condition is never dropped.
                    profile = (profile ?? new ResourceProfile(0, 0, 0, true)) with { OomKilled = true, OomReported = true };
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (exitCode == 137)
                {
                    profile = profile is null ? new ResourceProfile(0, 0, 0, true) : profile with { OomKilled = true };
                }
            }

            containerStopwatch.Stop();

            var peakInfo = profile != null
              ? $", peak RAM: {profile.PeakMemoryBytes / (1024 * 1024)} MB, max CPU: {profile.MaxCpuPercent:F1}%"
               + (profile.OomKilled ? " (OOM-killed)" : "")
              : "";
            _console.SdkLog(command, $"[Docker SDK] Container {containerId.ShortId()} stopped — exit code {exitCode}, ran {containerStopwatch.Elapsed.TotalSeconds:F2}s{peakInfo}.", RankInfo);
        }
        finally
        {
            // DisposeAsync awaits an in-flight cancellation callback instead of blocking the thread on it.
            if (cancelRegistration is { } cancelReg)
            {
                await cancelReg.DisposeAsync().ConfigureAwait(false);
            }

            try { if (readCts != null) { await readCts.CancelAsync().ConfigureAwait(false); readCts.Dispose(); } } catch { /* Ignore */ }
            try { if (statsCts != null) { await statsCts.CancelAsync().ConfigureAwait(false); statsCts.Dispose(); } } catch { /* Ignore */ }

            if (readTask != null)
                try { await readTask.ConfigureAwait(false); } catch { /* Ignore */ }

            // Dispose the attach stream only after readTask has fully drained, so the read loop never
            // touches a disposed stream on the early-throw path (the using-declaration this replaced would
            // have disposed it as the try-scope unwound, before this finally awaited readTask).
            try { stream?.Dispose(); } catch { /* Ignore */ }

            // Observe statsTask so a late-completing collection cannot fault unobserved. MergeLateResourceProfile
            // keeps any earlier capture — in particular the OOM correction the inspect block applied above — and
            // adopts the late profile only when nothing was captured yet, so the OOM flag is never clobbered by
            // re-awaiting the (already-completed, OomKilled=false) stats task.
            if (statsTask != null)
            {
                try
                {
                    var lateProfile = await statsTask.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
                    profile = MergeLateResourceProfile(profile, lateProfile);
                }
                catch { /* Best-effort late capture; ignore. */ }
            }

            // With Auto-Remove on the container goes, however the run ended; with it off the user keeps the container.
            if (autoRemove)
            {
                try
                {
                    await _client.Containers.RemoveContainerAsync(containerId, ContainerReaper.RemovalWithVolumes, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Already removed, or daemon unreachable — nothing more to do.
                }
            }
            // Tracked until here, so that an exit of the host before the removal still removes the container.
            ContainerReaper.Untrack(containerId);
        }

        string finalOutput;
        lock (outputBuilder) { finalOutput = outputBuilder.ToString(); }

        return (exitCode, finalOutput, Volatile.Read(ref wasCancelledFlag) != 0, profile);
    }
}
