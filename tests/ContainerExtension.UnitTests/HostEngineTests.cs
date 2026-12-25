using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Which engine runs on this machine, so that it can hand a container what lives in the kernel of this machine: the one
/// behind a Unix socket or a loopback address that also names this kernel and this host, and not one in a virtual machine.
/// </summary>
public sealed class HostEngineTests
{
    private const string Kernel = "6.12.0-test";

    private static HostEngine EngineOn(string kernel, bool isLinux = true) => new() { IsLinux = isLinux, KernelRelease = () => kernel };

    [Fact]
    public void Engine_CountsAsNative_OnlyOnThisMachineAndItsKernel()
    {
        var engine = EngineOn(Kernel);
        var sameKernel = new SystemInfoResponse { KernelVersion = Kernel };

        Assert.Null(engine.ReasonElsewhere(new Uri("unix:///var/run/docker.sock"), sameKernel));
        Assert.Null(engine.ReasonElsewhere(new Uri("unix:///run/user/1000/podman/podman.sock"), sameKernel));
        Assert.Null(engine.ReasonElsewhere(new Uri("tcp://127.0.0.1:2375"), sameKernel));
        Assert.Contains("another machine", engine.ReasonElsewhere(new Uri("tcp://192.0.2.7:2376"), sameKernel), StringComparison.Ordinal);
        Assert.Contains("another machine", engine.ReasonElsewhere(null, sameKernel), StringComparison.Ordinal);
        Assert.Contains("which kernel", engine.ReasonElsewhere(new Uri("unix:///var/run/docker.sock"), null), StringComparison.Ordinal);
        Assert.Contains("virtual machine", engine.ReasonElsewhere(new Uri("unix:///home/me/.docker/desktop/docker.sock"),
            new SystemInfoResponse { KernelVersion = "6.10.14-linuxkit" }), StringComparison.Ordinal);
    }

    // Two servers of one distribution run the same kernel, and a tunnel to the engine of the other has a local address.
    [Theory]
    [InlineData("lab-1.example.org\n", "lab-1.example.org", true)]
    [InlineData("Lab-1\n", "lab-1", true)]
    [InlineData("lab-1\n", null, true)]
    [InlineData("lab-1.example.org\n", "lab-2.example.org", false)]
    [InlineData("lab-1.example.org\n", "lab-1", false)]
    public void EngineWithTheSameKernel_IsElsewhere_WhenItNamesAnotherHost(string host, string? ofTheEngine, bool isTheSame)
    {
        var engine = new HostEngine { IsLinux = true, KernelRelease = () => Kernel, HostName = () => host };

        foreach (var address in new[] { "tcp://127.0.0.1:2375", "unix:///home/me/tunnel.sock" })
        {
            var reason = engine.ReasonElsewhere(new Uri(address), new SystemInfoResponse { KernelVersion = Kernel, Name = ofTheEngine });

            Assert.Equal(isTheSame ? null : $"the container engine runs on another machine, '{ofTheEngine}'", reason);
        }
    }

    // Docker reports a release with two numbers as one with three, Podman as the kernel gives it.
    [Theory]
    [InlineData("6.12-1-amd64\n", "6.12.0-1-amd64", true)]
    [InlineData("6.12-1-amd64\n", "6.12-1-amd64", true)]
    [InlineData("6.12\n", "6.12.0", true)]
    [InlineData("6.12.3-1-amd64\n", "6.12.3-1-amd64", true)]
    [InlineData("6.12.3-1-amd64\n", "6.12.0-1-amd64", false)]
    [InlineData("6.12-1-amd64\n", "6.12.0-2-amd64", false)]
    [InlineData("6.12-1-amd64\n", "6.1.0-1-amd64", false)]
    public void KernelReleaseWithTwoNumbers_IsTheOneDockerReportsWithThree(string ofTheHost, string ofTheEngine, bool isTheSame)
    {
        var reason = EngineOn(ofTheHost).ReasonElsewhere(new Uri("unix:///var/run/docker.sock"), new SystemInfoResponse { KernelVersion = ofTheEngine });

        Assert.Equal(isTheSame, reason == null);
    }

    [Fact]
    public void KernelReleaseAndHostName_ComeFromTheKernel()
    {
        Assert.Equal("/proc/sys/kernel/osrelease", HostEngine.KernelReleaseFile);
        Assert.Equal("/proc/sys/kernel/hostname", HostEngine.HostNameFile);
        if (OperatingSystem.IsLinux())
        {
            var version = Environment.OSVersion.Version;
            Assert.StartsWith($"{version.Major}.{version.Minor}", new HostEngine().KernelRelease(), StringComparison.Ordinal);
            Assert.StartsWith(Environment.MachineName, new HostEngine().HostName(), StringComparison.Ordinal);
        }
    }
}
