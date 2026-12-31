using System;

namespace WorldOrogenCore.IO
{
    /// <summary>
    /// Incremental RFC 1950 Adler-32 checksum used by zlib streams.
    /// </summary>
    public sealed class Adler32
    {
        private const uint Mod = 65521u;
        private uint _s1 = 1u;
        private uint _s2 = 0u;

        public uint Value => (_s2 << 16) | _s1;

        public void Reset()
        {
            _s1 = 1u;
            _s2 = 0u;
        }

        public void Update(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            int i = offset;
            int end = offset + count;
            uint s1 = _s1;
            uint s2 = _s2;

            // Process in chunks of 5552 bytes to avoid uint32 overflow before modulo.
            while (i < end)
            {
                int chunkEnd = end;
                if (chunkEnd - i > 5552)
                    chunkEnd = i + 5552;

                while (i < chunkEnd)
                {
                    s1 += buffer[i++];
                    s2 += s1;
                }

                s1 %= Mod;
                s2 %= Mod;
            }

            _s1 = s1;
            _s2 = s2;
        }

        public static uint Compute(byte[] buffer, int offset, int count)
        {
            var adler = new Adler32();
            adler.Update(buffer, offset, count);
            return adler.Value;
        }
    }
}
