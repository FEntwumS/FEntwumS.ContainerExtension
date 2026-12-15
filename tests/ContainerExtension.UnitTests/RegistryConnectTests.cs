using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using ContainerExtension.Registry;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The registry connection tries each vetted address a host resolves to, in order, as the default handler of .NET
/// does, so one unreachable address does not fail a host that another of its addresses serves.
/// </summary>
public sealed class RegistryConnectTests
{
    [Fact]
    public async Task Connect_GoesOnToTheNextAddress_WhenTheFirstRefuses()
    {
        // A listener on IPv4 only: the IPv6 loopback address refuses the port, the IPv4 one accepts it.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accept = listener.AcceptSocketAsync(TestContext.Current.CancellationToken);

            await using var stream = await RegistryClient.ConnectToVettedAddressAsync(
                "localhost", [IPAddress.IPv6Loopback, IPAddress.Loopback], port, allowLoopback: true, TestContext.Current.CancellationToken);

            using var accepted = await accept;
            Assert.True(accepted.Connected);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Connect_SkipsADisallowedAddress_AndRefusesWhenNoneIsLeft()
    {
        var error = await Assert.ThrowsAsync<IOException>(() => RegistryClient.ConnectToVettedAddressAsync(
            "registry.example", [IPAddress.Parse("10.0.0.1"), IPAddress.Parse("169.254.169.254")], 443, allowLoopback: false,
            TestContext.Current.CancellationToken).AsTask());
        Assert.Contains("disallowed internal addresses", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connect_ReportsTheLastFailure_WhenEveryAddressRefuses()
    {
        // Bind and release a port, so that nothing listens on it on either loopback address.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        await Assert.ThrowsAsync<SocketException>(() => RegistryClient.ConnectToVettedAddressAsync(
            "localhost", [IPAddress.IPv6Loopback, IPAddress.Loopback], port, allowLoopback: true,
            TestContext.Current.CancellationToken).AsTask());
    }
}
