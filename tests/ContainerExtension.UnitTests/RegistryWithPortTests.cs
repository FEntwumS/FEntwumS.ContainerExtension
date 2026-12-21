using System.Net;
using System.Net.Sockets;
using System.Text;
using ContainerExtension.Registry;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A registry on a port of its own, such as <c>localhost:5000</c>, is asked for its tags like any other.
/// </summary>
public sealed class RegistryWithPortTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    public async Task FetchTagsAsync_AsksARegistryOnAPort(string host)
    {
        var port = DockerDaemonDouble.FreePort();
        var asked = AnswerOnceAsync(port, """{"name":"team/tool","tags":["1.0","2.0"]}""", TestContext.Current.CancellationToken);

        var tags = await RegistryClient.FetchTagsAsync($"{host}:{port}/team/tool:1.0", TestContext.Current.CancellationToken);

        Assert.Equal(["2.0", "1.0"], tags);
        Assert.StartsWith("GET /v2/team/tool/tags/list ", await asked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("registry.example.com", "registry.example.com")]
    [InlineData("registry.example.com:5000", "registry.example.com")]
    [InlineData("localhost:65535", "localhost")]
    [InlineData("localhost:0", null)]
    [InlineData("localhost:65536", null)]
    [InlineData("localhost:+80", null)]
    [InlineData("localhost:80:80", null)]
    [InlineData("http:", null)]                // What is left of http://host/image, which is no image reference.
    [InlineData(":5000", null)]
    [InlineData("[::1]:5000", null)]
    public void HostOfRegistry_TakesTheHostOfAValidPortAlone(string registry, string? host)
    {
        Assert.Equal(host, RegistryClient.HostOfRegistry(registry));
    }

    // Listens on the port once it returns, answers the first request with the JSON and gives back its request line.
    private static async Task<string> AnswerOnceAsync(int port, string json, CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        using var connection = await listener.AcceptTcpClientAsync(ct);
        var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var requestLine = await reader.ReadLineAsync(ct) ?? "";
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct)))
        {
            // The headers do not matter here.
        }
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}"), ct);
        return requestLine;
    }
}
