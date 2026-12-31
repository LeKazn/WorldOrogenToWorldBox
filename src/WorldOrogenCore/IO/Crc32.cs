using System;

namespace WorldOrogenCore.IO
{
    /// <summary>
    /// Standard IEEE 802.3 CRC-32 checksum used by PNG chunks.
    /// </summary>
    public static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            uint[] table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                {
                    if ((c & 1u) != 0)
                        c = 0xEDB88320u ^ (c >> 1);
                    else
                        c >>= 1;
                }
                table[i] = c;
            }
            return table;
        }

        public static uint Update(uint crc, byte[] buffer, int offset, int count)
        {
            uint c = crc;
            int end = offset + count;
            for (int i = offset; i < end; i++)
            {
                c = Table[(c ^ buffer[i]) & 0xFFu] ^ (c >> 8);
            }
            return c;
        }

        public static uint Compute(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            return Update(0xFFFFFFFFu, buffer, offset, count) ^ 0xFFFFFFFFu;
        }
    }
}
