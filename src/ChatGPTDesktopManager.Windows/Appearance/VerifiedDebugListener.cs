using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ChatGPTDesktopManager.Windows.Appearance;

internal static class VerifiedDebugListener
{
    private const uint InsufficientBuffer = 122;

    public static bool IsOwnedLoopbackListener(int port, int expectedProcessId)
    {
        try
        {
            var found = false;
            foreach (var family in new[] { 2, 23 })
            {
                var ipv4 = family == 2;
                var table = ReadTable(family);
                var rowLength = ipv4 ? 24 : 56;
                for (var offset = 4; offset < table.Length; offset += rowLength)
                {
                    var row = table.AsSpan(offset, rowLength);
                    var localPort = BinaryPrimitives.ReadUInt16BigEndian(row[(ipv4 ? 8 : 20)..]);
                    if (localPort != port)
                        continue;

                    var owner = BinaryPrimitives.ReadInt32LittleEndian(row[(ipv4 ? 20 : 52)..]);
                    if (owner != expectedProcessId || !ipv4 || !row.Slice(4, 4).SequenceEqual(new byte[] { 127, 0, 0, 1 }))
                        return false;
                    found = true;
                }
            }
            return found;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static byte[] ReadTable(int addressFamily)
    {
        uint size = 0;
        const int ownerPidListener = 3;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, addressFamily, ownerPidListener, 0);
        for (var attempt = 0; attempt < 3 && result == InsufficientBuffer && size is >= 4 and <= 4 * 1024 * 1024; attempt++)
        {
            var capacity = size;
            var buffer = Marshal.AllocHGlobal((int)capacity);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, addressFamily, ownerPidListener, 0);
                if (result != 0)
                    continue;

                var count = Marshal.ReadInt32(buffer);
                var rowLength = addressFamily == 2 ? 24 : 56;
                if (count < 0 || count > (capacity - 4) / rowLength)
                    throw new IOException("Invalid TCP listener table.");

                var bytes = new byte[4 + count * rowLength];
                Marshal.Copy(buffer, bytes, 0, bytes.Length);
                return bytes;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        throw new IOException("Unable to verify the TCP listener table.");
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref uint size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);
}
