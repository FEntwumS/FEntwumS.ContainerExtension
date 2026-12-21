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
/// the creation of a container back.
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
    /// When set, runs with the JSON body of a container creation before the answer to it, which stays 404.
    /// </summary>
    public Action<string>? OnContainerCreate { get; set; }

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
                if (path.Contains("/containers/create", StringComparison.Ordinal))
                {
                    OnContainerCreate?.Invoke(requestBody);
                }
                var (status, body) = isImageInspect
                    ? ("200 OK", "{\"Id\":\"sha256:0\"}")
                    : path.EndsWith("/version", StringComparison.Ordinal)
                    ? (_versionStatus, _apiVersion is null ? "{}" : $"{{\"ApiVersion\":\"{_apiVersion}\",\"Version\":\"27.0.0\"}}")
                    : path.EndsWith("/_ping", StringComparison.Ordinal)
                        ? ("200 OK", "OK")
                        : ("404 Not Found", "{\"message\":\"not served by the double\"}");
                var content = Encoding.UTF8.GetBytes(body);
                var head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head, _stop.Token);
                await stream.WriteAsync(content, _stop.Token);
                await stream.FlushAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // The client went away or the double stopped; there is nobody left to answer.
            }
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

    public void Dispose()
    {
        _stop.Cancel();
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
