using System.Net.Sockets;
using ContainerExtension.Services.Docker;
using Docker.DotNet;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Coverage for <see cref="DaemonEndpointValidator"/>. Focuses on the absolute-path resolution of
/// system utilities that defeats PATH hijacking. The checks of who serves a daemon's named pipe and who
/// owns its socket need a live endpoint and have no automated test; the hardening-challenge suite only
/// checks the impersonation level of the pipe client that SecureStreamOpenerAsync opens. The socket
/// probe's handling of a cancellation runs against a socket the test listens on itself, and both a request
/// through the secure pipe credentials and the probe of the pipe check against a pipe that nobody serves;
/// the failure for each result of that check needs no pipe.
/// </summary>
public sealed class DaemonEndpointValidatorTests
{
    [Theory]
    [InlineData("stat")]
    [InlineData("id")]
    [InlineData("open")]
    [InlineData("xdg-open")]
    public void ResolveTrustedUnixBinary_ReturnsRootedAbsolutePath(string name)
    {
        var resolved = DaemonEndpointValidator.ResolveTrustedUnixBinary(name);
        Assert.True(Path.IsPathRooted(resolved), $"'{resolved}' must be absolute, never resolved via PATH");
        Assert.EndsWith("/" + name, resolved, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveTrustedUnixBinary_PrefersAnExistingTrustedLocation()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            return; // POSIX-only: /usr/bin or /bin
        }
        var resolved = DaemonEndpointValidator.ResolveTrustedUnixBinary("stat");
        // stat is a coreutils/BSD staple present on every supported POSIX host.
        Assert.True(File.Exists(resolved), $"expected a real binary at '{resolved}'");
    }

    [Fact]
    public void UnixSocketCandidates_OnLinux_IncludeTheSocketsOfDockerDesktopAndRootlessDocker()
    {
        var paths = DaemonEndpointValidator.UnixSocketCandidates("/home/dev", "1000", linux: true).Select(c => c.path).ToList();

        Assert.Contains(Path.Combine("/home/dev", ".docker/desktop/docker.sock"), paths);
        Assert.Contains("/run/user/1000/docker.sock", paths);
        // The system-wide socket stays the first one tried.
        Assert.Equal("/var/run/docker.sock", paths[0]);
    }

    [Fact]
    public void UnixSocketCandidates_ElsewhereThanLinux_LeaveTheLinuxSocketsOut()
    {
        var paths = DaemonEndpointValidator.UnixSocketCandidates("/Users/dev", "501", linux: false).Select(c => c.path).ToList();

        Assert.DoesNotContain(Path.Combine("/Users/dev", ".docker/desktop/docker.sock"), paths);
        Assert.DoesNotContain("/run/user/501/docker.sock", paths);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "orbstack")]
    public async Task ProbeUnixSockets_NamesAnEngineOnlyWhenItLeftATrace(bool leftItsSocket, string runtime)
    {
        using var engines = new EngineFolders();
        if (leftItsSocket)
        {
            engines.LeaveBehind(".orbstack/run/docker.sock");
        }

        Assert.Equal(runtime, (await engines.ProbeAsync()).Runtime);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnixSocketCandidates_EndWithTheSocketsOfRancherDesktopAndAPodmanMachineOnMacOs(bool linux)
    {
        string InHome(string path) => Path.Combine("/home/dev", path);
        string[] onLinux = linux ? [InHome(".docker/desktop/docker.sock"), "/run/user/1000/docker.sock"] : [];
        string[] onMacOs = linux ? [] : [Path.Combine(Path.GetTempPath(), "podman/podman-machine-default-api.sock")];

        var paths = DaemonEndpointValidator.UnixSocketCandidates("/home/dev", "1000", linux).Select(c => c.path);

        Assert.Equal(
            [
                "/var/run/docker.sock", InHome(".docker/run/docker.sock"), .. onLinux, "/run/user/1000/podman/podman.sock",
                InHome(".colima/default/docker.sock"), InHome(".local/share/containers/podman/machine/podman.sock"),
                InHome(".orbstack/run/docker.sock"), InHome(".rd/docker.sock"), .. onMacOs,
            ], paths);
    }

    [Theory]
    [InlineData(".rd/docker.sock", "rancher desktop")]
    [InlineData(PodmanMachineSocket, "podman")]
    public async Task ProbeUnixSockets_FindsTheSocketOfRancherDesktopAndOfAPodmanMachine(string socket, string runtime)
    {
        using var engines = new EngineFolders();
        // Left behind by an engine that does not run, which only counts when no engine does.
        engines.LeaveBehind(".orbstack/run/docker.sock");
        engines.Serve(socket);

        Assert.Equal((engines.PathOf(socket), runtime), await engines.ProbeAsync());
    }

    [Theory]
    [InlineData(".rd/docker.sock")]
    [InlineData(PodmanMachineSocket)]
    public async Task ProbeUnixSockets_LeavesOutTheSocketOfAnotherUser(string socket)
    {
        using var engines = new EngineFolders();
        engines.LeaveBehind(".colima/default/docker.sock");
        engines.Serve(socket);

        var (path, _) = await engines.ProbeAsync(uid: "4294967294");

        // Neither socket belongs to that user, so what is left is the folder of an engine, searched backwards as well.
        Assert.Equal(engines.PathOf(".colima/default/docker.sock"), path);
    }

    // Without a running engine, the socket or else the folder of a stopped one names the engine to start.
    [Theory]
    [InlineData(".orbstack/run/docker.sock", "orbstack")]
    [InlineData(".colima/default/docker.sock", "colima")]
    [InlineData(".docker/run/docker.sock", "docker (user)")]
    public async Task ProbeUnixSockets_WithoutARunningEngine_NamesTheOneItNamedBefore(string socket, string runtime)
    {
        using var engines = new EngineFolders();
        engines.LeaveBehind(".rd/docker.sock");
        engines.LeaveBehind(PodmanMachineSocket);
        engines.LeaveBehind(socket);

        Assert.Equal((engines.PathOf(socket), runtime), await engines.ProbeAsync());

        File.Delete(engines.PathOf(".rd/docker.sock"));
        File.Delete(engines.PathOf(PodmanMachineSocket));
        File.Delete(engines.PathOf(socket));
        Assert.Equal((engines.PathOf(socket), runtime), await engines.ProbeAsync());
    }

    [Fact]
    public async Task ProbeUnixSockets_WithRancherDesktopAloneButStopped_NamesIt()
    {
        using var engines = new EngineFolders();
        engines.LeaveBehind(".rd/docker.sock");

        Assert.Equal((engines.PathOf(".rd/docker.sock"), "rancher desktop"), await engines.ProbeAsync());
    }

    // With administrative access, Docker's own socket is a link to that of Rancher Desktop.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProbeUnixSockets_NamesRancherDesktopBehindTheSocketOfDocker(bool runs)
    {
        using var engines = new EngineFolders();
        if (runs)
        {
            engines.Serve(".rd/docker.sock");
        }
        else
        {
            engines.LeaveBehind(".rd/docker.sock");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(engines.PathOf(".docker/run/docker.sock"))!);
        File.CreateSymbolicLink(engines.PathOf(".docker/run/docker.sock"), engines.PathOf(".rd/docker.sock"));

        Assert.Equal((engines.PathOf(".docker/run/docker.sock"), "rancher desktop"), await engines.ProbeAsync());
    }

    private const string PodmanMachineSocket = "tmp/podman/podman-machine-default-api.sock";

    /// <summary>A home folder of its own with the sockets of engines in it, and the probe over them alone.</summary>
    private sealed class EngineFolders : IDisposable
    {
        // Short, since the path of a socket is limited to 104 characters on macOS.
        private readonly string _home = Directory.CreateTempSubdirectory("eng-").FullName;
        private readonly List<Socket> _served = [];

        public EngineFolders()
        {
            if (OperatingSystem.IsWindows())
                Assert.Skip("The probe runs for Unix domain sockets.");
        }

        public string PathOf(string socket) => Path.Combine(_home, socket);

        public void LeaveBehind(string socket)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(socket))!);
            File.WriteAllText(PathOf(socket), "");
        }

        public void Serve(string socket)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(socket))!);
            var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _served.Add(listener);
            listener.Bind(new UnixDomainSocketEndPoint(PathOf(socket)));
            listener.Listen(4);
        }

        public async Task<(string Path, string Runtime)> ProbeAsync(string? uid = null)
        {
            var owner = uid ?? await DaemonEndpointValidator.GetUnixFileOwnerAsync(_home, TestContext.Current.CancellationToken) ?? "";
            // The machine's own engines stay out: every socket outside the folder, and that of the Podman machine is
            // looked for in it.
            var candidates = DaemonEndpointValidator.UnixSocketCandidates(_home, owner, linux: false)
                .Select(c => c.path.EndsWith("podman-machine-default-api.sock", StringComparison.Ordinal) ? (PathOf(PodmanMachineSocket), c.name, c.late) : c)
                .Where(c => c.Item1.StartsWith(_home, StringComparison.Ordinal))
                .ToList();
            var (uri, runtime) = await DaemonEndpointValidator.ProbeUnixSocketsAsync(candidates, _home, owner, TestContext.Current.CancellationToken);
            return (uri.LocalPath, runtime);
        }

        public void Dispose()
        {
            _served.ForEach(listener => listener.Dispose());
            Directory.Delete(_home, true);
        }
    }

    [Fact]
    public async Task IsUnixSocketLiveAndWritableAsync_CancelledByTheCaller_ThrowsInsteadOfReportingAFailure()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            return; // POSIX-only: the probe runs for Unix domain sockets
        }
        var path = Path.Combine(Path.GetTempPath(), $"probe-{Guid.NewGuid():N}.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        try
        {
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => DaemonEndpointValidator.IsUnixSocketLiveAndWritableAsync(path, cancellation.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SecureNamedPipeCredentials_PipeNobodyServes_GivesUpAfterTheConnectTimeout()
    {
        // The request goes through the opener that the credentials install in Docker.DotNet's handler, to a
        // pipe that does not exist, as when Docker Desktop is not running. The cancellation stands in for the
        // request timeout and only ends the wait of an opener without a limit. Off Windows, .NET puts a pipe at
        // the temp folder + "CoreFxPipe_" + its name and refuses a path over 104 characters, so the pipe names of
        // these tests are short enough for a long TMPDIR too.
        var endpoint = new Uri($"npipe://./pipe/missing-{Guid.NewGuid().ToString("N")[..8]}");
        using var configuration = new DockerClientConfiguration(endpoint, new DaemonEndpointValidator.SecureNamedPipeCredentials(endpoint));
        using var client = configuration.CreateClient();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<TimeoutException>(() => client.System.PingAsync(cancellation.Token));
    }

    [Fact]
    public async Task SecureNamedPipeCredentials_PipeNobodyServes_ReadsAsAnOfflineDaemon()
    {
        // The API version negotiation records an error unless a failure reads as an offline daemon. A pipe that
        // nobody serves is the offline daemon of a Windows host, so its failure must read so.
        var endpoint = new Uri($"npipe://./pipe/missing-{Guid.NewGuid().ToString("N")[..8]}");
        using var configuration = new DockerClientConfiguration(endpoint, new DaemonEndpointValidator.SecureNamedPipeCredentials(endpoint));
        using var client = configuration.CreateClient();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(5));

        var failure = await Record.ExceptionAsync(() => client.System.GetVersionAsync(cancellation.Token));

        Assert.NotNull(failure);
        Assert.True(DockerConnectionFactory.IsDaemonOffline(failure), $"{failure.GetType()} should read as an offline daemon");
    }

    [Fact]
    public async Task ProbeNamedPipeServer_PipeNobodyServes_ReadsAsNotServed()
    {
        // As when Docker Desktop is not running: the connect gives up, which says nothing about who would serve the pipe.
        var check = await DaemonEndpointValidator.ProbeNamedPipeServerAsync($"missing-{Guid.NewGuid().ToString("N")[..8]}", 200, TestContext.Current.CancellationToken);

        Assert.Equal(DaemonEndpointValidator.NamedPipeCheck.NotServed, check);
    }

    [Fact]
    public async Task ProbeNamedPipeServer_CancelledByTheCaller_ThrowsInsteadOfReadingAsUntrusted()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => DaemonEndpointValidator.ProbeNamedPipeServerAsync($"missing-{Guid.NewGuid().ToString("N")[..8]}", 200, cancellation.Token));
    }

    [Fact]
    public void NamedPipeCheckFailure_NotServed_PointsToTheRuntimeAndNotToTheBypass()
    {
        var failure = DaemonEndpointValidator.NamedPipeCheckFailure(DaemonEndpointValidator.NamedPipeCheck.NotServed, "docker_engine");

        Assert.NotNull(failure);
        Assert.Contains("'docker_engine'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Start Docker Desktop", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bypass", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NamedPipeCheckFailure_Untrusted_PointsToTheBypass()
    {
        var failure = DaemonEndpointValidator.NamedPipeCheckFailure(DaemonEndpointValidator.NamedPipeCheck.Untrusted, "docker_engine");

        Assert.NotNull(failure);
        Assert.Contains("Insecure named pipe connection detected for 'docker_engine'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("'Bypass Named Pipe Security Check'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NamedPipeCheckFailure_Trusted_StopsNothing()
    {
        Assert.Null(DaemonEndpointValidator.NamedPipeCheckFailure(DaemonEndpointValidator.NamedPipeCheck.Trusted, "docker_engine"));
    }

    // The owner of a socket is read afresh at every probe: a first answer must not stand for a socket that was
    // created, replaced or handed to another owner since. Changing the owner needs root, so the test lets the
    // path appear between two lookups; the first finds nothing, the second must find the owner.
    [Fact]
    public async Task GetUnixFileOwner_ReadsTheOwnerAfreshAtEveryLookup()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Windows has no Unix socket owner; the lookup returns null there.");

        var path = Path.Combine(Path.GetTempPath(), "owner-lookup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Null(await DaemonEndpointValidator.GetUnixFileOwnerAsync(path, TestContext.Current.CancellationToken));

            await File.WriteAllTextAsync(path, "", TestContext.Current.CancellationToken);
            var owner = await DaemonEndpointValidator.GetUnixFileOwnerAsync(path, TestContext.Current.CancellationToken);

            Assert.NotNull(owner);
            Assert.True(owner.All(char.IsAsciiDigit), $"Expected a numeric owner, got '{owner}'.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A cancelled lookup is a cancellation, not a failed stat: it must not be logged as an error or answer "unknown".
    [Fact]
    public async Task GetUnixFileOwner_ThrowsWhenCancelled()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Windows has no Unix socket owner; the lookup returns null there.");

        var path = Path.Combine(Path.GetTempPath(), "owner-cancel-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, "", TestContext.Current.CancellationToken);
        try
        {
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DaemonEndpointValidator.GetUnixFileOwnerAsync(path, cancellation.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
