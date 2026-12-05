using System.Net;
using System.Net.Sockets;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class VerifiedDebugListenerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VerifiesActualListenerOwnershipAndAddress(bool loopback)
    {
        using var socket = new TcpListener(loopback ? IPAddress.Loopback : IPAddress.Any, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;

        Assert.Equal(loopback, VerifiedDebugListener.IsOwnedLoopbackListener(port, Environment.ProcessId));
        Assert.False(VerifiedDebugListener.IsOwnedLoopbackListener(port, int.MaxValue));
    }

    [Fact]
    public void RejectsAnAdditionalIpv6ListenerOnTheSamePort()
    {
        if (!Socket.OSSupportsIPv6)
            return;

        using var ipv4 = new TcpListener(IPAddress.Loopback, 0);
        ipv4.Start();
        var port = ((IPEndPoint)ipv4.LocalEndpoint).Port;

        using (var ipv6 = new TcpListener(IPAddress.IPv6Loopback, port))
        {
            ipv6.Server.DualMode = false;
            ipv6.Start();
            Assert.False(VerifiedDebugListener.IsOwnedLoopbackListener(port, Environment.ProcessId));
        }

        Assert.True(VerifiedDebugListener.IsOwnedLoopbackListener(port, Environment.ProcessId));
    }
}
