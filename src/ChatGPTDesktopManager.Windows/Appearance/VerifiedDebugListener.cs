using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class VerifiedDebugListener
{
    private const uint InsufficientBuffer = 122;
    private const int Ipv4LoopbackAddress = 0x7F000001;

    public static bool IsOwnedLoopbackListener(int port, int expectedProcessId) =>
        VerifyListeners(AddressFamily.InterNetwork, port, expectedProcessId)
        && VerifyListeners(AddressFamily.InterNetworkV6, port, expectedProcessId);

    private static bool VerifyListeners(AddressFamily addressFamily, int port, int expectedProcessId)
    {
        uint size = 0;
        const int ownerPidListener = 3;
        var family = (int)addressFamily;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, ownerPidListener, 0);
        for (var attempt = 0; attempt < 3 && result == InsufficientBuffer && size is >= sizeof(int) and <= 4 * 1024 * 1024; attempt++)
        {
            var capacity = size;
            var buffer = Marshal.AllocHGlobal((int)capacity);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, family, ownerPidListener, 0);
                if (result == 0)
                    return VerifyRows(buffer, capacity, addressFamily == AddressFamily.InterNetwork, port, expectedProcessId);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        return false;
    }

    internal static bool VerifyRows(IntPtr buffer, uint capacity, bool ipv4, int port, int expectedProcessId)
    {
        if (buffer == IntPtr.Zero || capacity < sizeof(int))
            return false;
        var rowLength = ipv4 ? 24 : 56;
        var count = Marshal.ReadInt32(buffer);
        if (count < 0 || count > (capacity - sizeof(int)) / rowLength)
            return false;

        var found = false;
        var portOffset = ipv4 ? 8 : 20;
        for (var index = 0; index < count; index++)
        {
            var offset = sizeof(int) + index * rowLength;
            var networkPort = Marshal.ReadInt16(buffer, offset + portOffset);
            var localPort = unchecked((ushort)IPAddress.NetworkToHostOrder(networkPort));
            if (localPort != port)
                continue;

            if (!ipv4 || Marshal.ReadInt32(buffer, offset + 20) != expectedProcessId
                || IPAddress.NetworkToHostOrder(Marshal.ReadInt32(buffer, offset + 4)) != Ipv4LoopbackAddress)
                return false;
            found = true;
        }

        return !ipv4 || found;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref uint size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);
}
