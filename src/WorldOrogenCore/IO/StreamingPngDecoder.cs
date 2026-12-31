using System;
using System.IO;
using System.Threading;

namespace WorldOrogenCore.IO
{
    public readonly struct PngHeader
    {
        public PngHeader(int width, int height, byte bitDepth, byte colorType, byte interlaceMethod)
        {
            Width = width;
            Height = height;
            BitDepth = bitDepth;
            ColorType = colorType;
            InterlaceMethod = interlaceMethod;
        }

        public int Width { get; }
        public int Height { get; }
        public byte BitDepth { get; }
        public byte ColorType { get; }
        public byte InterlaceMethod { get; }

        public bool IsGrayscale => ColorType == 0;
        public bool IsRgb => ColorType == 2;
        public bool IsIndexed => ColorType == 3;
        public bool IsGrayAlpha => ColorType == 4;
        public bool IsRgba => ColorType == 6;

        public int Channels => ColorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new InvalidDataException($"Invalid PNG color type: {ColorType}.")
        };

        public int BitsPerPixel => Channels * BitDepth;
        public int BytesPerPixelCeil => Math.Max(1, (BitsPerPixel + 7) / 8);
        public int ScanlineByteLength => (int)(((long)Width * BitsPerPixel + 7) / 8);
    }

    /// <summary>
    /// View over a single unfiltered PNG scanline. Reused across rows; do not retain references after the callback returns.
    /// </summary>
    public readonly struct PngScanline
    {
        private readonly byte[] _row;
        private readonly PngHeader _header;
        private readonly byte[]? _palette;
        private readonly byte[]? _trns;

        internal PngScanline(byte[] row, PngHeader header, byte[]? palette, byte[]? trns)
        {
            _row = row;
            _header = header;
            _palette = palette;
            _trns = trns;
        }

        public int Width => _header.Width;
        public PngHeader Header => _header;

        /// <summary>
        /// Reads a 16-bit grayscale sample (big-endian for 16-bit PNG; scaled up for 8/4/2/1-bit gray or luminance for colour).
        /// </summary>
        public ushort GetGray16(int x)
        {
            if (_header.ColorType == 0 || _header.ColorType == 4)
            {
                if (_header.BitDepth == 16)
                {
                    int stride = _header.ColorType == 0 ? 2 : 4;
                    int o = x * stride;
                    return (ushort)((_row[o] << 8) | _row[o + 1]);
                }

                if (_header.BitDepth == 8)
                {
                    int stride = _header.ColorType == 0 ? 1 : 2;
                    return (ushort)(_row[x * stride] * 257);
                }

                int sub = ReadSubByteSample(_row, x, _header.BitDepth);
                int max = (1 << _header.BitDepth) - 1;
                return (ushort)Math.Round(sub * 65535.0 / max);
            }

            GetRgba8(x, out byte r, out byte g, out byte b, out _);
            double lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            int clamped = (int)Math.Round(lum * 257.0);
            return (ushort)(clamped < 0 ? 0 : clamped > 65535 ? 65535 : clamped);
        }

        /// <summary>
        /// Reads an 8-bit sample or palette index (for 16-bit PNGs returns the high byte).
        /// </summary>
        public byte GetGray8(int x)
        {
            if (_header.ColorType == 3)
            {
                return _header.BitDepth == 8 ? _row[x] : (byte)ReadSubByteSample(_row, x, _header.BitDepth);
            }

            if (_header.ColorType == 0 || _header.ColorType == 4)
            {
                if (_header.BitDepth == 16)
                {
                    int stride = _header.ColorType == 0 ? 2 : 4;
                    return _row[x * stride];
                }

                if (_header.BitDepth == 8)
                {
                    int stride = _header.ColorType == 0 ? 1 : 2;
                    return _row[x * stride];
                }

                int sub = ReadSubByteSample(_row, x, _header.BitDepth);
                int max = (1 << _header.BitDepth) - 1;
                return (byte)Math.Round(sub * 255.0 / max);
            }

            GetRgba8(x, out byte r, out byte g, out byte b, out _);
            return (byte)Math.Round(0.2126 * r + 0.7152 * g + 0.0722 * b);
        }

        /// <summary>
        /// Reads an 8-bit RGBA tuple from any supported PNG color type.
        /// </summary>
        public void GetRgba8(int x, out byte r, out byte g, out byte b, out byte a)
        {
            int depth = _header.BitDepth;
            switch (_header.ColorType)
            {
                case 6: // RGBA
                    if (depth == 16)
                    {
                        int o = x * 8;
                        r = _row[o];
                        g = _row[o + 2];
                        b = _row[o + 4];
                        a = _row[o + 6];
                    }
                    else
                    {
                        int o = x * 4;
                        r = _row[o];
                        g = _row[o + 1];
                        b = _row[o + 2];
                        a = _row[o + 3];
                    }
                    return;

                case 2: // RGB
                    if (depth == 16)
                    {
                        int o = x * 6;
                        r = _row[o];
                        g = _row[o + 2];
                        b = _row[o + 4];
                    }
                    else
                    {
                        int o = x * 3;
                        r = _row[o];
                        g = _row[o + 1];
                        b = _row[o + 2];
                    }
                    a = 255;
                    if (_trns != null && _trns.Length >= 6 && depth == 8)
                    {
                        if (r == _trns[1] && g == _trns[3] && b == _trns[5])
                            a = 0;
                    }
                    return;

                case 0: // Grayscale
                {
                    byte v = GetGray8(x);
                    r = g = b = v;
                    a = 255;
                    if (_trns != null && _trns.Length >= 2)
                    {
                        int key = (_trns[0] << 8) | _trns[1];
                        int raw = depth == 16
                            ? (_row[x * 2] << 8) | _row[x * 2 + 1]
                            : (depth == 8 ? _row[x] : ReadSubByteSample(_row, x, depth));
                        if (raw == key) a = 0;
                    }
                    return;
                }

                case 4: // GrayAlpha
                    if (depth == 16)
                    {
                        int o = x * 4;
                        r = g = b = _row[o];
                        a = _row[o + 2];
                    }
                    else
                    {
                        int o = x * 2;
                        r = g = b = _row[o];
                        a = _row[o + 1];
                    }
                    return;

                case 3: // Indexed
                {
                    int idx = depth == 8 ? _row[x] : ReadSubByteSample(_row, x, depth);
                    if (_palette != null && idx * 3 + 2 < _palette.Length)
                    {
                        r = _palette[idx * 3];
                        g = _palette[idx * 3 + 1];
                        b = _palette[idx * 3 + 2];
                    }
                    else
                    {
                        r = g = b = 0;
                    }
                    a = (_trns != null && idx < _trns.Length) ? _trns[idx] : (byte)255;
                    return;
                }

                default:
                    throw new InvalidDataException($"Unsupported PNG color type: {_header.ColorType}.");
            }
        }

        private static int ReadSubByteSample(byte[] row, int x, int bitDepth)
        {
            int bitIndex = x * bitDepth;
            int byteIndex = bitIndex >> 3;
            int shift = 8 - bitDepth - (bitIndex & 7);
            int mask = (1 << bitDepth) - 1;
            return (row[byteIndex] >> shift) & mask;
        }
    }

    /// <summary>
    /// Streaming PNG decoder supporting 1/2/4/8/16-bit Grayscale, RGB, RGBA, GrayAlpha, and Indexed PNGs.
    /// Keeps only two scanlines in memory so even 16384x8192 16-bit World Orogen exports decode with minimal RAM.
    /// </summary>
    public static class StreamingPngDecoder
    {
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        public static PngHeader ReadHeader(Stream stream)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            ValidateSignature(stream);

            byte[] chunkHeader = new byte[8];
            while (true)
            {
                if (ReadExactOrEof(stream, chunkHeader, 0, 8) == 0)
                    throw new InvalidDataException("PNG stream ended before IHDR chunk.");

                uint length = ReadUInt32BE(chunkHeader, 0);
                uint type = ReadUInt32BE(chunkHeader, 4);

                if (type == ChunkType('I', 'H', 'D', 'R'))
                {
                    if (length != 13)
                        throw new InvalidDataException($"Invalid IHDR length: {length}.");

                    byte[] ihdr = new byte[13];
                    ReadExact(stream, ihdr, 0, 13);
                    SkipBytes(stream, 4); // CRC
                    return ParseIhdr(ihdr);
                }

                // Skip non-IHDR chunk (should not occur in valid PNGs, handle safely).
                SkipBytes(stream, (long)length + 4);
            }
        }

        public static PngHeader DecodeRows(Stream stream, Action<int, PngScanline> onRow, CancellationToken ct = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            if (onRow == null) throw new ArgumentNullException(nameof(onRow));

            ValidateSignature(stream);

            PngHeader? headerOpt = null;
            byte[]? palette = null;
            byte[]? trns = null;
            byte[] chunkHeader = new byte[8];

            // Scan metadata chunks until the first IDAT chunk.
            uint firstIdatLength = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = ReadExactOrEof(stream, chunkHeader, 0, 8);
                if (read == 0)
                    throw new InvalidDataException("PNG stream ended before IDAT chunk.");

                uint length = ReadUInt32BE(chunkHeader, 0);
                uint type = ReadUInt32BE(chunkHeader, 4);

                if (type == ChunkType('I', 'H', 'D', 'R'))
                {
                    if (length != 13)
                        throw new InvalidDataException($"Invalid IHDR length: {length}.");

                    byte[] ihdr = new byte[13];
                    ReadExact(stream, ihdr, 0, 13);
                    SkipBytes(stream, 4);
                    headerOpt = ParseIhdr(ihdr);
                }
                else if (type == ChunkType('P', 'L', 'T', 'E'))
                {
                    palette = new byte[length];
                    ReadExact(stream, palette, 0, (int)length);
                    SkipBytes(stream, 4);
                }
                else if (type == ChunkType('t', 'R', 'N', 'S'))
                {
                    trns = new byte[length];
                    ReadExact(stream, trns, 0, (int)length);
                    SkipBytes(stream, 4);
                }
                else if (type == ChunkType('I', 'D', 'A', 'T'))
                {
                    firstIdatLength = length;
                    break;
                }
                else if (type == ChunkType('I', 'E', 'N', 'D'))
                {
                    throw new InvalidDataException("PNG stream contains no IDAT chunks.");
                }
                else
                {
                    SkipBytes(stream, (long)length + 4);
                }
            }

            if (!headerOpt.HasValue)
                throw new InvalidDataException("PNG missing IHDR chunk before IDAT.");

            PngHeader header = headerOpt.Value;
            if (header.InterlaceMethod != 0)
                throw new NotSupportedException($"Interlaced PNGs (Adam7, method={header.InterlaceMethod}) are not supported.");

            int rowLen = header.ScanlineByteLength;
            int bpp = header.BytesPerPixelCeil;

            byte[] prevRow = new byte[rowLen];
            byte[] currRow = new byte[rowLen];
            byte[] filterByte = new byte[1];

            using (var idatStream = new IdatChunkStream(stream, firstIdatLength))
            using (var zlibStream = new ZlibCodec.ZlibDecompressStream(idatStream, leaveOpen: true))
            {
                for (int y = 0; y < header.Height; y++)
                {
                    ct.ThrowIfCancellationRequested();

                    int fRead = zlibStream.Read(filterByte, 0, 1);
                    if (fRead == 0)
                        throw new InvalidDataException($"Unexpected end of PNG image data at row {y}/{header.Height}.");

                    ReadExact(zlibStream, currRow, 0, rowLen);
                    UnfilterRow(filterByte[0], currRow, prevRow, rowLen, bpp);

                    onRow(y, new PngScanline(currRow, header, palette, trns));

                    // Swap buffers so previous row is available for Up/Average/Paeth filters.
                    byte[] tmp = prevRow;
                    prevRow = currRow;
                    currRow = tmp;
                }
            }

            return header;
        }

        private static PngHeader ParseIhdr(byte[] ihdr)
        {
            int width = (int)ReadUInt32BE(ihdr, 0);
            int height = (int)ReadUInt32BE(ihdr, 4);
            byte bitDepth = ihdr[8];
            byte colorType = ihdr[9];
            byte compression = ihdr[10];
            byte filter = ihdr[11];
            byte interlace = ihdr[12];

            if (width <= 0 || height <= 0)
                throw new InvalidDataException($"Invalid PNG dimensions: {width}x{height}.");
            if (compression != 0)
                throw new InvalidDataException($"Unsupported PNG compression method: {compression}.");
            if (filter != 0)
                throw new InvalidDataException($"Unsupported PNG filter method: {filter}.");

            bool validBitDepth = colorType switch
            {
                0 => bitDepth == 1 || bitDepth == 2 || bitDepth == 4 || bitDepth == 8 || bitDepth == 16,
                2 => bitDepth == 8 || bitDepth == 16,
                3 => bitDepth == 1 || bitDepth == 2 || bitDepth == 4 || bitDepth == 8,
                4 => bitDepth == 8 || bitDepth == 16,
                6 => bitDepth == 8 || bitDepth == 16,
                _ => false
            };

            if (!validBitDepth)
                throw new InvalidDataException($"Invalid PNG colorType/bitDepth combination: {colorType}/{bitDepth}.");

            return new PngHeader(width, height, bitDepth, colorType, interlace);
        }

        private static void UnfilterRow(byte filter, byte[] curr, byte[] prev, int rowLen, int bpp)
        {
            switch (filter)
            {
                case 0: // None
                    return;

                case 1: // Sub
                    for (int i = bpp; i < rowLen; i++)
                        curr[i] = (byte)(curr[i] + curr[i - bpp]);
                    return;

                case 2: // Up
                    for (int i = 0; i < rowLen; i++)
                        curr[i] = (byte)(curr[i] + prev[i]);
                    return;

                case 3: // Average
                    for (int i = 0; i < rowLen; i++)
                    {
                        int left = i >= bpp ? curr[i - bpp] : 0;
                        int up = prev[i];
                        curr[i] = (byte)(curr[i] + ((left + up) >> 1));
                    }
                    return;

                case 4: // Paeth
                    for (int i = 0; i < rowLen; i++)
                    {
                        int a = i >= bpp ? curr[i - bpp] : 0;
                        int b = prev[i];
                        int c = i >= bpp ? prev[i - bpp] : 0;
                        curr[i] = (byte)(curr[i] + PaethPredictor(a, b, c));
                    }
                    return;

                default:
                    throw new InvalidDataException($"Invalid PNG scanline filter type: {filter}.");
            }
        }

        private static int PaethPredictor(int a, int b, int c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a);
            int pb = Math.Abs(p - b);
            int pc = Math.Abs(p - c);
            if (pa <= pb && pa <= pc) return a;
            if (pb <= pc) return b;
            return c;
        }

        private static void ValidateSignature(Stream stream)
        {
            byte[] sig = new byte[8];
            ReadExact(stream, sig, 0, 8);
            for (int i = 0; i < 8; i++)
            {
                if (sig[i] != PngSignature[i])
                    throw new InvalidDataException("Stream is not a valid PNG file (bad signature).");
            }
        }

        internal static uint ChunkType(char a, char b, char c, char d)
            => ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | (uint)d;

        internal static uint ReadUInt32BE(byte[] buf, int offset)
            => ((uint)buf[offset] << 24) |
               ((uint)buf[offset + 1] << 16) |
               ((uint)buf[offset + 2] << 8) |
               buf[offset + 3];

        private static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n == 0)
                    throw new EndOfStreamException($"Unexpected end of PNG stream (needed {count} bytes, got {total}).");
                total += n;
            }
        }

        private static int ReadExactOrEof(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n == 0)
                {
                    if (total == 0) return 0;
                    throw new EndOfStreamException($"Truncated PNG chunk header (got {total}/{count} bytes).");
                }
                total += n;
            }
            return total;
        }

        private static void SkipBytes(Stream stream, long count)
        {
            if (count <= 0) return;
            if (stream.CanSeek)
            {
                stream.Seek(count, SeekOrigin.Current);
                return;
            }

            byte[] scratch = new byte[(int)Math.Min(count, 4096)];
            long remaining = count;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(remaining, scratch.Length);
                int n = stream.Read(scratch, 0, toRead);
                if (n == 0) throw new EndOfStreamException("Unexpected end of PNG stream while skipping chunk.");
                remaining -= n;
            }
        }

        /// <summary>
        /// Concatenates consecutive IDAT chunk payloads seamlessly for streaming zlib decompression.
        /// </summary>
        private sealed class IdatChunkStream : Stream
        {
            private readonly Stream _source;
            private readonly byte[] _chunkHeader = new byte[8];
            private long _remainingInChunk;
            private bool _finished;

            public IdatChunkStream(Stream source, uint firstIdatLength)
            {
                _source = source;
                _remainingInChunk = firstIdatLength;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_finished || count == 0) return 0;

                int total = 0;
                while (total < count)
                {
                    if (_remainingInChunk == 0)
                    {
                        if (!AdvanceToNextIdat())
                            break;
                    }

                    int toRead = (int)Math.Min(count - total, _remainingInChunk);
                    int n = _source.Read(buffer, offset + total, toRead);
                    if (n == 0)
                        throw new EndOfStreamException("Unexpected end of stream inside PNG IDAT chunk.");

                    _remainingInChunk -= n;
                    total += n;
                }

                return total;
            }

            private bool AdvanceToNextIdat()
            {
                // Skip CRC of the just-finished IDAT chunk.
                SkipBytes(_source, 4);

                while (true)
                {
                    int read = ReadExactOrEof(_source, _chunkHeader, 0, 8);
                    if (read == 0)
                    {
                        _finished = true;
                        return false;
                    }

                    uint length = ReadUInt32BE(_chunkHeader, 0);
                    uint type = ReadUInt32BE(_chunkHeader, 4);

                    if (type == ChunkType('I', 'D', 'A', 'T'))
                    {
                        _remainingInChunk = length;
                        if (length == 0)
                        {
                            SkipBytes(_source, 4);
                            continue;
                        }
                        return true;
                    }

                    if (type == ChunkType('I', 'E', 'N', 'D'))
                    {
                        _finished = true;
                        return false;
                    }

                    // Ignore ancillary chunks interleaved after IDAT.
                    SkipBytes(_source, (long)length + 4);
                }
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
