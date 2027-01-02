using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A stand-in for a Docker daemon on 127.0.0.1, so that a test can see which API version a client asks for
/// without a daemon. It answers <c>GET /version</c> with the API version it was given, or without one,
/// <c>GET /_ping</c> with <c>OK</c> and any other request with 404, closes each connection after its answer and
/// records the path of every request. With <see cref="OnImageInspect"/> set, it also answers the inspection of an
/// image, as if the image were present, after running that action. <see cref="OnContainerCreate"/> lets a test hold
/// the creation of a container back, and with <see cref="RunsContainers"/> set, containers run and exit at once. With
/// <see cref="SystemInfo"/> set, it answers <c>GET /info</c>.
/// </summary>
internal sealed class DockerDaemonDouble : IDisposable
{
    private readonly TcpListener _listener;
    private readonly string? _apiVersion;
    private readonly string _versionStatus;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<string> _paths = new();
    private readonly Task _accepting;

    private DockerDaemonDouble(int port, string? apiVersion, string versionStatus)
    {
        _apiVersion = apiVersion;
        _versionStatus = versionStatus;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    /// <summary>The paths of the requests received so far, in order.</summary>
    public IReadOnlyCollection<string> Paths => _paths;

    /// <summary>
    /// When set, runs before the answer to an image inspection, which then reports the image as present; when null,
    /// that request gets 404 like any other.
    /// </summary>
    public Action? OnImageInspect { get; set; }

    /// <summary>
    /// The images that are present, by the reference a request names, each with the platform it is for, such as
    /// <c>linux/amd64</c>. The inspection of any other image follows <see cref="OnImageInspect"/>.
    /// </summary>
    public Dictionary<string, string> Images { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The digests of the image at registries, each behind its repository, which the inspection of
    /// <see cref="OnImageInspect"/> reports; none for an image built here.
    /// </summary>
    public string[] RepoDigests { get; set; } = [];

    /// <summary>
    /// When set, answers a pull, given the path it asks for, with a status and a body. As at a daemon, a pull that the
    /// registry refuses can also come back as 200 with the error in a line of the body. An <see cref="IOException"/> it
    /// throws breaks the pull off. When null, a pull gets 404.
    /// </summary>
    public Func<string, (string Status, string Body)>? OnImagePull { get; set; }

    /// <summary>
    /// When set, runs with the JSON body of a container creation before the answer to it, which stays 404 unless
    /// <see cref="RunsContainers"/> is set.
    /// </summary>
    public Action<string>? OnContainerCreate { get; set; }

    /// <summary>
    /// When true, the double creates and starts containers. Each prints <c>done</c> and has exited with
    /// <see cref="ExitCode"/> before the answer to its start arrives, as with a tool that ends sooner than a request
    /// over a slow link takes. One created with AutoRemove is gone then, as at a daemon, and any later request for it
    /// gets 404. Each has an anonymous volume, as if its image declared one.
    /// </summary>
    public bool RunsContainers { get; set; }

    /// <summary>
    /// The lines that every container prints instead of <c>done</c>, the first at once and each other one after
    /// <see cref="OutputInterval"/>, however soon the container has ended.
    /// </summary>
    public string[]? OutputLines { get; set; }

    /// <summary>
    /// The frames that every container prints instead of <see cref="OutputLines"/>, each with its stream, 1 for stdout
    /// and 2 for stderr, so that a test can say where a frame ends and which stream comes next. A request for the log of a
    /// container gets the same output as one that attaches to it.
    /// </summary>
    public (byte Stream, byte[] Bytes)[]? OutputFrames { get; set; }

    /// <summary>The time between two <see cref="OutputLines"/> or <see cref="OutputFrames"/>.</summary>
    public TimeSpan OutputInterval { get; set; }

    /// <summary>When true, the output of a container does not end after its last line.</summary>
    public bool OutputStaysOpen { get; set; }

    /// <summary>The exit code of every container that the double runs.</summary>
    public int ExitCode { get; set; }

    /// <summary>The JSON body of the answer to <c>GET /info</c>; when null, that request gets 404 like any other.</summary>
    public string? SystemInfo { get; set; }

    /// <summary>When set, runs before the answer to <c>GET /info</c>, so that a test can hold that answer back.</summary>
    public Action? OnSystemInfo { get; set; }

    /// <summary>
    /// When set, runs before the answer to the request that waits for a container to end. An <see cref="IOException"/>
    /// it throws breaks that connection without an answer.
    /// </summary>
    public Action? OnContainerWait { get; set; }

    /// <summary>
    /// The body of the answer to the request that waits for a container to end; when null, it carries <see cref="ExitCode"/>.
    /// </summary>
    public string? WaitAnswer { get; set; }

    /// <summary>
    /// Whether the inspection of a container says that a process of it was killed for lack of memory; with null, the
    /// inspection fails.
    /// </summary>
    public bool? OomKilled { get; set; } = false;

    /// <summary>The ids of the containers that exist at the double, each with whether it was created with AutoRemove.</summary>
    public ConcurrentDictionary<string, bool> Containers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The ids of the containers whose anonymous volume exists at the double. As at a daemon, the volume goes with a
    /// container that was created with AutoRemove, and with a removal that asks for it.
    /// </summary>
    public ConcurrentDictionary<string, bool> AnonymousVolumes { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Starts a stand-in daemon on <paramref name="port"/> that reports <paramref name="apiVersion"/>, with
    /// <paramref name="versionStatus"/> as the status of its answer to the version request.
    /// </summary>
    public static DockerDaemonDouble Start(int port, string? apiVersion, string versionStatus = "200 OK") => new(port, apiVersion, versionStatus);

    /// <summary>A port on 127.0.0.1 that nothing listens on, so a connection to it is refused until a double starts there.</summary>
    public static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient connection;
            try
            {
                connection = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            // On the pool, so that an answer a test holds back does not keep the next connection waiting.
            _ = Task.Run(() => AnswerAsync(connection), CancellationToken.None);
        }
    }

    private async Task AnswerAsync(TcpClient connection)
    {
        using (connection)
        {
            try
            {
                var stream = connection.GetStream();
                var (request, requestBody) = await ReadRequestAsync(stream);
                var parts = request.Split(' ', 3);
                var path = parts.Length > 1 ? parts[1] : string.Empty;
                _paths.Enqueue(path);

                var onImageInspect = OnImageInspect;
                var isImageInspect = onImageInspect != null
                    && path.Contains("/images/", StringComparison.Ordinal) && path.EndsWith("/json", StringComparison.Ordinal);
                if (isImageInspect)
                {
                    onImageInspect?.Invoke();
                }
                if (path.EndsWith("/info", StringComparison.Ordinal))
                {
                    OnSystemInfo?.Invoke();
                }
                if (path.Contains("/containers/create", StringComparison.Ordinal))
                {
                    OnContainerCreate?.Invoke(requestBody);
                }
                var frames = OutputFrames ?? OutputLines?.Select(line => ((byte)1, Encoding.UTF8.GetBytes(line + "\n"))).ToArray();
                if (frames != null
                    && (path.Contains("/attach", StringComparison.Ordinal) || path.Contains("/logs", StringComparison.Ordinal)))
                {
                    await PrintAsync(stream, frames);
                    return;
                }
                if (RunsContainers && path.Contains("/containers/", StringComparison.Ordinal))
                {
                    await stream.WriteAsync(AnswerForContainer(parts[0], path, requestBody), _stop.Token);
                    await stream.FlushAsync(_stop.Token);
                    return;
                }
                var inspected = Images.Keys.FirstOrDefault(image => Uri.UnescapeDataString(path).EndsWith($"/images/{image}/json", StringComparison.Ordinal));
                var (status, body) = inspected != null
                    ? ("200 OK", ImageOf(Images[inspected]))
                    : isImageInspect
                    ? ("200 OK", $"{{\"Id\":\"sha256:0\",\"RepoDigests\":{System.Text.Json.JsonSerializer.Serialize(RepoDigests)}}}")
                    : OnImagePull is { } onImagePull && path.Contains("/images/create", StringComparison.Ordinal)
                    ? onImagePull(path)
                    : path.EndsWith("/version", StringComparison.Ordinal)
                    ? (_versionStatus, _apiVersion is null ? "{}" : $"{{\"ApiVersion\":\"{_apiVersion}\",\"Version\":\"27.0.0\"}}")
                    : path.EndsWith("/info", StringComparison.Ordinal) && SystemInfo is { } info
                    ? ("200 OK", info)
                    : path.EndsWith("/_ping", StringComparison.Ordinal)
                        ? ("200 OK", "OK")
                        : ("404 Not Found", "{\"message\":\"not served by the double\"}");
                await stream.WriteAsync(JsonAnswer(status, body), _stop.Token);
                await stream.FlushAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The client went away or the double stopped; there is nobody left to answer.
            }
        }
    }

    private static ReadOnlySpan<byte> RawStreamHead => "HTTP/1.1 200 OK\r\nContent-Type: application/vnd.docker.raw-stream\r\n\r\n"u8;

    private async Task PrintAsync(NetworkStream stream, (byte Stream, byte[] Bytes)[] frames)
    {
        await stream.WriteAsync(RawStreamHead.ToArray(), _stop.Token);
        for (var i = 0; i < frames.Length; i++)
        {
            await Task.Delay(i == 0 ? TimeSpan.Zero : OutputInterval, _stop.Token);
            var (target, text) = frames[i];
            await stream.WriteAsync((byte[])[target, 0, 0, 0, 0, 0, (byte)(text.Length >> 8), (byte)text.Length, .. text], _stop.Token);
        }
        if (OutputStaysOpen)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, _stop.Token);
        }
    }

    private static string ImageOf(string platform)
    {
        var parts = platform.Split('/');
        return $"{{\"Id\":\"sha256:0\",\"Os\":\"{parts[0]}\",\"Architecture\":\"{parts[1]}\",\"Variant\":\"{parts.ElementAtOrDefault(2)}\"}}";
    }

    private static byte[] JsonAnswer(string status, string body) => Encoding.UTF8.GetBytes(
        $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}");

    private byte[] AnswerForContainer(string method, string path, string requestBody)
    {
        var segments = path[(path.IndexOf("/containers/", StringComparison.Ordinal) + "/containers/".Length)..].Split('?')[0].Split('/');
        var (id, action) = (segments[0], segments.Length > 1 ? segments[1] : method);
        if (id == "create")
        {
            var created = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            Containers[created] = requestBody.Contains("\"AutoRemove\":true", StringComparison.Ordinal);
            AnonymousVolumes[created] = true;
            return JsonAnswer("201 Created", $"{{\"Id\":\"{created}\",\"Warnings\":[]}}");
        }
        if (!Containers.TryGetValue(id, out var autoRemove))
        {
            return JsonAnswer("404 Not Found", $"{{\"message\":\"No such container: {id}\"}}");
        }
        switch (action)
        {
            case "attach":
                // One frame of the multiplexed stream: 1 for stdout, three zeros, the length in four bytes, the text.
                return [.. RawStreamHead, 1, 0, 0, 0, 0, 0, 0, 5, .. "done\n"u8];
            case "start":
                if (autoRemove)
                {
                    Containers.TryRemove(id, out _);
                    AnonymousVolumes.TryRemove(id, out _);
                }
                return JsonAnswer("204 No Content", "");
            case "stop":
                return JsonAnswer("204 No Content", "");
            case "wait":
                OnContainerWait?.Invoke();
                return JsonAnswer("200 OK", WaitAnswer ?? $"{{\"StatusCode\":{ExitCode}}}");
            case "json":
                return OomKilled is { } oomKilled
                    ? JsonAnswer("200 OK", $"{{\"Id\":\"{id}\",\"State\":{{\"Status\":\"exited\",\"OOMKilled\":{(oomKilled ? "true" : "false")}}}}}")
                    : JsonAnswer("500 Internal Server Error", "{\"message\":\"no state\"}");
            case "DELETE":
                Containers.TryRemove(id, out _);
                if (path.Split('?')[^1].Split('&').Any(parameter => parameter is "v=1" or "v=true"))
                {
                    AnonymousVolumes.TryRemove(id, out _);
                }
                return JsonAnswer("204 No Content", "");
            default:
                return JsonAnswer("404 Not Found", "{\"message\":\"not served by the double\"}");
        }
    }

    // Reads the request line and the body of a request. The body, if any, is either as long as Content-Length says or
    // sent in chunks, whose size lines stay in the result.
    private async Task<(string RequestLine, string Body)> ReadRequestAsync(NetworkStream stream)
    {
        var received = new List<byte>();
        var buffer = new byte[1024];
        while (received.Count < 64 * 1024)
        {
            var read = await stream.ReadAsync(buffer, _stop.Token);
            if (read == 0)
            {
                break;
            }
            received.AddRange(buffer.AsSpan(0, read).ToArray());
            // Docker.DotNet ends its header lines with a bare line feed, so the head ends at the first empty line
            // whichever way its lines end.
            var text = Encoding.Latin1.GetString(received.ToArray()).Replace("\r", "", StringComparison.Ordinal);
            var headEnd = text.IndexOf("\n\n", StringComparison.Ordinal);
            if (headEnd < 0)
            {
                continue;
            }
            var head = text[..headEnd];
            var body = text[(headEnd + 2)..];
            var length = head.Split('\n').Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                .Select(line => int.Parse(line["Content-Length:".Length..], System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
            var chunked = head.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);
            if (chunked ? body.EndsWith("0\n\n", StringComparison.Ordinal) : body.Length >= length)
            {
                return (head.Split('\n')[0], body);
            }
        }
        return (string.Empty, string.Empty);
    }

    /// <summary>Stops as a daemon does that ends: open connections break, and new ones are refused.</summary>
    public void Stop()
    {
        _stop.Cancel();
        RefuseConnections();
    }

    /// <summary>Refuses new connections, while the open ones still get their answer.</summary>
    public void RefuseConnections() => _listener.Stop();

    public void Dispose()
    {
        Stop();
        _listener.Dispose();
        try
        {
            _accepting.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // The accept loop ends with the listener; how it ended does not matter here.
        }
        _stop.Dispose();
    }
}
