using System.Net;
using System.Net.Sockets;
using System.Text;
using ContainerExtension.Registry;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A registry that fails for the moment is asked again, at most twice, and each time with the whole request. The
/// client records its failures, so the class keeps telemetry in a folder of its own and shares the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class RegistryRetryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "OneWareTests_RegistryRetry", Guid.NewGuid().ToString("N"));

    public RegistryRetryTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_dir);
        // An earlier test may have asked a registry on the port this one gets.
        RegistryClient.InvalidateTagsCache();
    }

    public void Dispose()
    {
        try
        {
            ContainerTelemetry.Shutdown();
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, true);
            }
        }
        catch { /* best effort */ }
    }

    [Theory]
    [InlineData("408 Request Timeout")]
    [InlineData("429 Too Many Requests")]
    [InlineData("503 Service Unavailable")]
    [InlineData("")]                         // The connection ends in the middle of the answer.
    public async Task FetchTagsAsync_RepeatsTheRequest_AfterAMomentaryFailure(string failure)
    {
        var (tags, requests) = await FetchAsync(failure, "200 OK");

        Assert.Equal(["1.0"], tags);
        Assert.Equal(2, requests.Count);
        Assert.Equal("GET /v2/team/tool/tags/list HTTP/1.1", requests[0][0]);
        Assert.Contains("Accept: application/json", requests[0]);
        Assert.Contains("User-Agent: ContainerExtension/1.0", requests[0]);
        Assert.Equal(requests[0], requests[1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]                        // Around the credential in the file, as JSON writes it.
    [InlineData("\\t")]
    public async Task FetchTagsAsync_SendsTheStoredCredential_WithEveryAttempt(string padding)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows does not take the home folder from the environment.");
        // The value is a synthetic credential, "user:password" in Base64.
        const string credential = "dXNlcjpwYXNzd29yZA=="; // gitleaks:allow
        Directory.CreateDirectory(Path.Combine(_dir, ".docker"));
        var home = Environment.GetEnvironmentVariable("HOME");
        try
        {
            Environment.SetEnvironmentVariable("HOME", _dir);

            var (tags, requests) = await FetchAsync(
                port => File.WriteAllText(
                    Path.Combine(_dir, ".docker", "config.json"),
                    $$"""{ "auths": { "127.0.0.1:{{port}}": { "auth": "{{padding}}{{credential}}{{padding}}" } } }"""),
                "503 Service Unavailable", "200 OK");

            Assert.Equal(["1.0"], tags);
            Assert.Equal(2, requests.Count);
            Assert.All(requests, request => Assert.Contains($"Authorization: Basic {credential}", request));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", home);
        }
    }

    [Fact]
    public async Task FetchTagsAsync_GivesUp_AfterThreeAttempts()
    {
        var (tags, requests) = await FetchAsync("503 Service Unavailable", "503 Service Unavailable", "503 Service Unavailable", "200 OK");

        Assert.Empty(tags);
        Assert.Equal(3, requests.Count);
    }

    [Fact]
    public async Task FetchTagsAsync_AsksOnce_WhenTheRegistryRefuses()
    {
        var (tags, requests) = await FetchAsync("404 Not Found", "200 OK");

        Assert.Empty(tags);
        Assert.Single(requests);
    }

    private static Task<(List<string> Tags, List<string[]> Requests)> FetchAsync(params string[] answers) => FetchAsync(_ => { }, answers);

    // Asks a registry on a free port of 127.0.0.1 for its tags, after the given step for that port. Returns the tags
    // and the lines of every request the registry received.
    private static async Task<(List<string> Tags, List<string[]> Requests)> FetchAsync(Action<int> beforeTheFetch, params string[] answers)
    {
        var port = DockerDaemonDouble.FreePort();
        beforeTheFetch(port);
        using var fetched = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var requests = AnswerAsync(port, answers, fetched.Token);

        var tags = await RegistryClient.FetchTagsAsync($"127.0.0.1:{port}/team/tool:1.0", TestContext.Current.CancellationToken);

        await fetched.CancelAsync();
        return (tags, await requests);
    }

    // Listens on the port once it returns and gives one answer per connection, in order, until the answers are used up
    // or the fetch is over. Gives back the lines of every request.
    private static async Task<List<string[]>> AnswerAsync(int port, string[] answers, CancellationToken fetched)
    {
        const string json = """{"name":"team/tool","tags":["1.0"]}""";
        var requests = new List<string[]>();
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        try
        {
            foreach (var status in answers)
            {
                using var connection = await listener.AcceptTcpClientAsync(fetched);
                var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var lines = new List<string>();
                while (await reader.ReadLineAsync(fetched) is { Length: > 0 } line)
                {
                    lines.Add(line);
                }
                requests.Add([.. lines]);
                var answer = status.Length == 0
                    ? "HTTP/1.1 "
                    : $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), fetched);
            }
        }
        catch (OperationCanceledException)
        {
            // No further request came.
        }
        return requests;
    }
}
