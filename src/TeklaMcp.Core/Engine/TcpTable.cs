using System;
using System.Collections.Generic;

namespace TeklaMcp.Core.Engine
{
    /// <summary>
    /// Reads the buffer filled by iphlpapi GetExtendedTcpTable(TCP_TABLE_OWNER_PID_LISTENER):
    /// a DWORD row count followed by MIB_TCPROW_OWNER_PID (IPv4) or MIB_TCP6ROW_OWNER_PID (IPv6) rows.
    /// </summary>
    public static class TcpTable
    {
        public const int Ipv4RowSize = 24;
        public const int Ipv4PortOffset = 8;
        public const int Ipv4PidOffset = 20;
        public const int Ipv6RowSize = 56;
        public const int Ipv6PortOffset = 20;
        public const int Ipv6PidOffset = 52;

        /// <summary>Local ports of the rows owned by <paramref name="processId"/>. Rows beyond the buffer are ignored.</summary>
        public static IEnumerable<int> ListeningPorts(byte[] table, int rowSize, int portOffset, int pidOffset, int processId)
        {
            if (table == null || table.Length < 4)
            {
                yield break;
            }

            int rows = BitConverter.ToInt32(table, 0);
            for (int i = 0; i < rows; i++)
            {
                int row = 4 + i * rowSize;
                if (row + rowSize > table.Length)
                {
                    yield break;
                }

                if (BitConverter.ToInt32(table, row + pidOffset) != processId)
                {
                    continue;
                }

                // dwLocalPort holds the port in network byte order in its first two bytes.
                yield return (table[row + portOffset] << 8) | table[row + portOffset + 1];
            }
        }
    }
}
