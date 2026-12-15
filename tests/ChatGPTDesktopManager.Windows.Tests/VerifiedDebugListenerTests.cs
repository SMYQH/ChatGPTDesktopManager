using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ChatGPTDesktopManager.Windows.Appearance;

namespace ChatGPTDesktopManager.Windows.Tests;

public sealed class VerifiedDebugListenerTests
{
    public static bool IsolatedNetwork => Environment.GetEnvironmentVariable("DESKTOP_MANAGER_ISOLATED_NETWORK") == "1";

    [Fact]
    public void VerifiesActualListenerOwnershipAndAddress() => CheckListener(IPAddress.Loopback, true);

    [Fact(Skip = "The wildcard listener belongs on an isolated CI runner.", SkipUnless = nameof(IsolatedNetwork))]
    public void RejectsActualWildcardListenerOnAnIsolatedRunner() => CheckListener(IPAddress.Any, false);

    private static void CheckListener(IPAddress address, bool loopback)
    {
        using var socket = new TcpListener(address, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;

        Assert.Equal(loopback, VerifiedDebugListener.IsOwnedLoopbackListener(port, Environment.ProcessId));
        Assert.False(VerifiedDebugListener.IsOwnedLoopbackListener(port, int.MaxValue));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0x7F000001, true)]
    [InlineData(0x7F000002, false)]
    [InlineData(0x0A000001, false)]
    public void VerifiesNativeRowsWithoutOpeningANonLoopbackSocket(int address, bool accepted)
    {
        const int pid = 313, port = 40000;
        int[] rows = [1, 2, IPAddress.HostToNetworkOrder(address),
            (ushort)IPAddress.HostToNetworkOrder(unchecked((short)port)), 0, 0, pid];
        var bytes = rows.Length * sizeof(int);
        var table = Marshal.AllocHGlobal(bytes);
        try
        {
            Marshal.Copy(rows, 0, table, rows.Length);
            Assert.Equal(accepted, VerifiedDebugListener.VerifyRows(table, (uint)bytes, true, port, pid));
            Assert.False(VerifiedDebugListener.VerifyRows(table, (uint)bytes, true, port, pid + 1));
            Assert.False(VerifiedDebugListener.VerifyRows(table, (uint)bytes - 1, true, port, pid));
        }
        finally { Marshal.FreeHGlobal(table); }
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
