using System;
using System.IO;
using System.IO.Compression;

namespace WorldOrogenCore.IO
{
    /// <summary>
    /// Pure C# PNG encoder supporting 8-bit Gray, 16-bit Gray (big-endian), RGB8, and RGBA8.
    /// Used by PreviewRenderer, WorldOrogenCli, and unit tests.
    /// </summary>
    public static class PngEncoder
    {
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        public static byte[] EncodeRgba8(int width, int height, byte[] rgba, CompressionLevel level = CompressionLevel.Fastest)
        {
            ValidateBuffer(width, height, rgba, 4);
            return EncodeRaw(width, height, 8, 6, rgba, width * 4, level);
        }

        public static byte[] EncodeRgb8(int width, int height, byte[] rgb, CompressionLevel level = CompressionLevel.Fastest)
        {
            ValidateBuffer(width, height, rgb, 3);
            return EncodeRaw(width, height, 8, 2, rgb, width * 3, level);
        }

        public static byte[] EncodeGray8(int width, int height, byte[] gray, CompressionLevel level = CompressionLevel.Fastest)
        {
            ValidateBuffer(width, height, gray, 1);
            return EncodeRaw(width, height, 8, 0, gray, width, level);
        }

        public static byte[] EncodeGray16(int width, int height, ushort[] gray16, CompressionLevel level = CompressionLevel.Fastest)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (gray16 == null) throw new ArgumentNullException(nameof(gray16));
            if (gray16.Length != width * height)
                throw new ArgumentException($"Expected {width * height} samples, got {gray16.Length}.", nameof(gray16));

            int rowLen = width * 2;
            byte[] raw = new byte[height * (1 + rowLen)];
            int dst = 0;
            int src = 0;
            for (int y = 0; y < height; y++)
            {
                raw[dst++] = 0; // Filter None
                for (int x = 0; x < width; x++)
                {
                    ushort v = gray16[src++];
                    raw[dst++] = (byte)((v >> 8) & 0xFF); // Big-endian
                    raw[dst++] = (byte)(v & 0xFF);
                }
            }

            return WritePng(width, height, 16, 0, raw, level);
        }

        private static void ValidateBuffer(int width, int height, byte[] data, int channels)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (data == null) throw new ArgumentNullException(nameof(data));
            int expected = width * height * channels;
            if (data.Length != expected)
                throw new ArgumentException($"Expected {expected} bytes, got {data.Length}.", nameof(data));
        }

        private static byte[] EncodeRaw(int width, int height, byte bitDepth, byte colorType, byte[] pixels, int rowLen, CompressionLevel level)
        {
            byte[] raw = new byte[height * (1 + rowLen)];
            int dst = 0;
            int src = 0;
            for (int y = 0; y < height; y++)
            {
                raw[dst++] = 0; // Filter None
                Buffer.BlockCopy(pixels, src, raw, dst, rowLen);
                dst += rowLen;
                src += rowLen;
            }

            return WritePng(width, height, bitDepth, colorType, raw, level);
        }

        private static byte[] WritePng(int width, int height, byte bitDepth, byte colorType, byte[] filteredRaw, CompressionLevel level)
        {
            byte[] idatPayload = ZlibCodec.Compress(filteredRaw, level);

            using (var ms = new MemoryStream(idatPayload.Length + 64))
            {
                ms.Write(PngSignature, 0, PngSignature.Length);

                byte[] ihdr = new byte[13];
                WriteUInt32BE(ihdr, 0, (uint)width);
                WriteUInt32BE(ihdr, 4, (uint)height);
                ihdr[8] = bitDepth;
                ihdr[9] = colorType;
                ihdr[10] = 0; // Compression: deflate
                ihdr[11] = 0; // Filter: adaptive 0
                ihdr[12] = 0; // Interlace: none

                WriteChunk(ms, "IHDR", ihdr);
                WriteChunk(ms, "IDAT", idatPayload);
                WriteChunk(ms, "IEND", Array.Empty<byte>());

                return ms.ToArray();
            }
        }

        private static void WriteChunk(Stream stream, string typeAscii, byte[] data)
        {
            byte[] lenBytes = new byte[4];
            WriteUInt32BE(lenBytes, 0, (uint)data.Length);
            stream.Write(lenBytes, 0, 4);

            byte[] typeBytes =
            {
                (byte)typeAscii[0],
                (byte)typeAscii[1],
                (byte)typeAscii[2],
                (byte)typeAscii[3]
            };
            stream.Write(typeBytes, 0, 4);

            if (data.Length > 0)
                stream.Write(data, 0, data.Length);

            uint crc = 0xFFFFFFFFu;
            crc = Crc32.Update(crc, typeBytes, 0, 4);
            if (data.Length > 0)
                crc = Crc32.Update(crc, data, 0, data.Length);
            crc ^= 0xFFFFFFFFu;

            byte[] crcBytes = new byte[4];
            WriteUInt32BE(crcBytes, 0, crc);
            stream.Write(crcBytes, 0, 4);
        }

        private static void WriteUInt32BE(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)((value >> 24) & 0xFF);
            buf[offset + 1] = (byte)((value >> 16) & 0xFF);
            buf[offset + 2] = (byte)((value >> 8) & 0xFF);
            buf[offset + 3] = (byte)(value & 0xFF);
        }
    }
}
