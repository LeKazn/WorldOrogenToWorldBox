using System;
using System.IO;
using System.IO.Compression;
using WorldOrogenCore.IO;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class StreamingPngDecoderTests
    {
        [Fact]
        public void Gray16_RoundTrip_PreservesExactBigEndianValues()
        {
            ushort[] samples =
            {
                0, 1, 36044, 65535,
                1234, 56789, 32768, 257,
                100, 20000, 40000, 60000
            };
            byte[] png = PngEncoder.EncodeGray16(4, 3, samples);

            using var headerStream = new MemoryStream(png);
            PngHeader hdr = StreamingPngDecoder.ReadHeader(headerStream);
            Assert.Equal(4, hdr.Width);
            Assert.Equal(3, hdr.Height);
            Assert.Equal(16, hdr.BitDepth);
            Assert.Equal(0, hdr.ColorType);

            ushort[] decoded = new ushort[samples.Length];
            using var ms = new MemoryStream(png);
            StreamingPngDecoder.DecodeRows(ms, (y, line) =>
            {
                for (int x = 0; x < line.Width; x++)
                    decoded[y * line.Width + x] = line.GetGray16(x);
            });

            Assert.Equal(samples, decoded);
        }

        [Fact]
        public void Gray8_Rgb8_Rgba8_RoundTrip_Exact()
        {
            byte[] gray = { 0, 17, 128, 255 };
            byte[] grayPng = PngEncoder.EncodeGray8(2, 2, gray);
            byte[] grayOut = new byte[4];
            using (var ms = new MemoryStream(grayPng))
            {
                StreamingPngDecoder.DecodeRows(ms, (y, line) =>
                {
                    for (int x = 0; x < 2; x++)
                        grayOut[y * 2 + x] = line.GetGray8(x);
                });
            }
            Assert.Equal(gray, grayOut);

            byte[] rgba =
            {
                30, 90, 210, 255,
                0, 200, 225, 180,
                0, 0, 0, 0,
                255, 128, 64, 99
            };
            byte[] rgbaPng = PngEncoder.EncodeRgba8(2, 2, rgba);
            byte[] rgbaOut = new byte[rgba.Length];
            using (var ms = new MemoryStream(rgbaPng))
            {
                StreamingPngDecoder.DecodeRows(ms, (y, line) =>
                {
                    for (int x = 0; x < 2; x++)
                    {
                        line.GetRgba8(x, out byte r, out byte g, out byte b, out byte a);
                        int o = (y * 2 + x) * 4;
                        rgbaOut[o] = r;
                        rgbaOut[o + 1] = g;
                        rgbaOut[o + 2] = b;
                        rgbaOut[o + 3] = a;
                    }
                });
            }
            Assert.Equal(rgba, rgbaOut);
        }

        [Fact]
        public void AllFivePngFilters_AndIndexedPalette_DecodeCorrectly()
        {
            // Build a 4x5 RGB PNG where each row uses a different filter: None(0), Sub(1), Up(2), Average(3), Paeth(4).
            const int w = 4, h = 5, bpp = 3;
            byte[,,] expected = new byte[h, w, 3];
            var rng = new Random(123);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    for (int c = 0; c < 3; c++)
                        expected[y, x, c] = (byte)rng.Next(256);

            int rowLen = w * bpp;
            byte[] raw = new byte[h * (1 + rowLen)];
            byte[] prev = new byte[rowLen];
            for (int y = 0; y < h; y++)
            {
                byte filter = (byte)y; // 0,1,2,3,4
                byte[] curr = new byte[rowLen];
                for (int x = 0; x < w; x++)
                    for (int c = 0; c < 3; c++)
                        curr[x * 3 + c] = expected[y, x, c];

                int dst = y * (1 + rowLen);
                raw[dst] = filter;
                for (int i = 0; i < rowLen; i++)
                {
                    int left = i >= bpp ? curr[i - bpp] : 0;
                    int up = prev[i];
                    int upLeft = i >= bpp ? prev[i - bpp] : 0;
                    byte pred = filter switch
                    {
                        0 => 0,
                        1 => (byte)left,
                        2 => (byte)up,
                        3 => (byte)((left + up) >> 1),
                        4 => Paeth(left, up, upLeft),
                        _ => 0
                    };
                    raw[dst + 1 + i] = (byte)(curr[i] - pred);
                }
                prev = curr;
            }

            byte[] filteredPng = BuildRawPng(w, h, 8, 2, raw, null, null);
            using (var ms = new MemoryStream(filteredPng))
            {
                StreamingPngDecoder.DecodeRows(ms, (y, line) =>
                {
                    for (int x = 0; x < w; x++)
                    {
                        line.GetRgba8(x, out byte r, out byte g, out byte b, out byte a);
                        Assert.Equal(expected[y, x, 0], r);
                        Assert.Equal(expected[y, x, 1], g);
                        Assert.Equal(expected[y, x, 2], b);
                        Assert.Equal(255, a);
                    }
                });
            }

            // Indexed + PLTE + tRNS test
            byte[] plte = { 10, 20, 30, 200, 100, 50 };
            byte[] trns = { 0, 255 };
            byte[] idxRaw = { 0, 0, 1, 0, 1, 0 }; // 2x2: (0,1) / (1,0)
            byte[] idxPng = BuildRawPng(2, 2, 8, 3, idxRaw, plte, trns);
            using (var ms = new MemoryStream(idxPng))
            {
                StreamingPngDecoder.DecodeRows(ms, (y, line) =>
                {
                    for (int x = 0; x < 2; x++)
                    {
                        byte idx = line.GetGray8(x);
                        line.GetRgba8(x, out byte r, out byte g, out byte b, out byte a);
                        if (x == y)
                        {
                            Assert.Equal(0, idx);
                            Assert.Equal((byte)10, r);
                            Assert.Equal((byte)0, a);
                        }
                        else
                        {
                            Assert.Equal(1, idx);
                            Assert.Equal((byte)200, r);
                            Assert.Equal((byte)255, a);
                        }
                    }
                });
            }
        }

        [Fact]
        public void Streaming8K16Bit_DecodesWithoutBufferingFullRaster()
        {
            // Smoke test streaming memory & speed on a synthetic 8192x4096 16-bit PNG (~67 MB uncompressed).
            const int w = 8192, h = 4096;
            string tmpPath = Path.Combine(Path.GetTempPath(), $"wo_8k_test_{Guid.NewGuid():N}.png");
            try
            {
                // Write valid PNG directly via streaming zlib to avoid huge test setup allocations.
                ushort[] row = new ushort[w];
                for (int x = 0; x < w; x++) row[x] = (ushort)(x * 8);
                byte[] scanline = new byte[1 + w * 2];
                for (int x = 0; x < w; x++)
                {
                    scanline[1 + x * 2] = (byte)(row[x] >> 8);
                    scanline[1 + x * 2 + 1] = (byte)(row[x] & 0xFF);
                }

                using (var rawMs = new MemoryStream())
                {
                    // Build compressed IDAT payload row-by-row with Adler-32.
                    var adler = new Adler32();
                    rawMs.WriteByte(0x78);
                    rawMs.WriteByte(0x01);
                    using (var def = new DeflateStream(rawMs, CompressionLevel.Fastest, leaveOpen: true))
                    {
                        for (int y = 0; y < h; y++)
                        {
                            def.Write(scanline, 0, scanline.Length);
                            adler.Update(scanline, 0, scanline.Length);
                        }
                    }
                    uint a = adler.Value;
                    rawMs.WriteByte((byte)(a >> 24));
                    rawMs.WriteByte((byte)(a >> 16));
                    rawMs.WriteByte((byte)(a >> 8));
                    rawMs.WriteByte((byte)a);

                    byte[] ihdr = new byte[13];
                    WriteBE(ihdr, 0, w);
                    WriteBE(ihdr, 4, h);
                    ihdr[8] = 16;
                    ihdr[9] = 0;

                    using var fs = File.Create(tmpPath);
                    fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                    WriteChunk(fs, "IHDR", ihdr);
                    WriteChunk(fs, "IDAT", rawMs.ToArray());
                    WriteChunk(fs, "IEND", Array.Empty<byte>());
                }

                long rowsSeen = 0;
                ushort checkMid = 0;
                var before = GC.GetTotalMemory(forceFullCollection: true);
                using (var fs = File.OpenRead(tmpPath))
                {
                    StreamingPngDecoder.DecodeRows(fs, (y, line) =>
                    {
                        rowsSeen++;
                        if (y == 2048) checkMid = line.GetGray16(100);
                    });
                }
                var after = GC.GetTotalMemory(forceFullCollection: false);

                Assert.Equal(h, rowsSeen);
                Assert.Equal((ushort)(100 * 8), checkMid);
                // Sanity check: streaming decoder must not hold the 67MB full uncompressed image in managed heap.
                Assert.True(after - before < 25L * 1024 * 1024, $"Unexpected heap growth: {(after - before) / (1024 * 1024)} MB");
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        private static byte Paeth(int a, int b, int c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a);
            int pb = Math.Abs(p - b);
            int pc = Math.Abs(p - c);
            if (pa <= pb && pa <= pc) return (byte)a;
            if (pb <= pc) return (byte)b;
            return (byte)c;
        }

        private static byte[] BuildRawPng(int w, int h, byte bitDepth, byte colorType, byte[] raw, byte[]? plte, byte[]? trns)
        {
            using var ms = new MemoryStream();
            ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
            byte[] ihdr = new byte[13];
            WriteBE(ihdr, 0, (uint)w);
            WriteBE(ihdr, 4, (uint)h);
            ihdr[8] = bitDepth;
            ihdr[9] = colorType;
            WriteChunk(ms, "IHDR", ihdr);
            if (plte != null) WriteChunk(ms, "PLTE", plte);
            if (trns != null) WriteChunk(ms, "tRNS", trns);
            WriteChunk(ms, "IDAT", ZlibCodec.Compress(raw));
            WriteChunk(ms, "IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void WriteChunk(Stream s, string type, byte[] data)
        {
            byte[] len = new byte[4];
            WriteBE(len, 0, (uint)data.Length);
            s.Write(len, 0, 4);
            byte[] t = { (byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3] };
            s.Write(t, 0, 4);
            if (data.Length > 0) s.Write(data, 0, data.Length);
            uint crc = 0xFFFFFFFFu;
            crc = Crc32.Update(crc, t, 0, 4);
            if (data.Length > 0) crc = Crc32.Update(crc, data, 0, data.Length);
            crc ^= 0xFFFFFFFFu;
            byte[] cb = new byte[4];
            WriteBE(cb, 0, crc);
            s.Write(cb, 0, 4);
        }

        private static void WriteBE(byte[] buf, int off, uint val)
        {
            buf[off] = (byte)(val >> 24);
            buf[off + 1] = (byte)(val >> 16);
            buf[off + 2] = (byte)(val >> 8);
            buf[off + 3] = (byte)val;
        }
    }
}
