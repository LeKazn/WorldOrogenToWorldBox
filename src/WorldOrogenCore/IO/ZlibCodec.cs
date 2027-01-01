using System;
using System.IO;
using System.IO.Compression;

namespace WorldOrogenCore.IO
{
    /// <summary>
    /// RFC 1950 zlib framing over System.IO.Compression.DeflateStream for netstandard2.0 compatibility.
    /// </summary>
    public static class ZlibCodec
    {
        public static byte[] Compress(byte[] data, CompressionLevel level = CompressionLevel.Fastest)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            using (var ms = new MemoryStream(Math.Max(64, data.Length / 2)))
            {
                // RFC 1950 header: CMF=0x78 (deflate, 32K window). FLG chosen so (CMF*256 + FLG) % 31 == 0.
                byte cmf = 0x78;
                byte flg = level == CompressionLevel.Optimal ? (byte)0x9C : (byte)0x01;
                ms.WriteByte(cmf);
                ms.WriteByte(flg);

                using (var deflate = new DeflateStream(ms, level, leaveOpen: true))
                {
                    deflate.Write(data, 0, data.Length);
                }

                uint adler = Adler32.Compute(data, 0, data.Length);
                ms.WriteByte((byte)((adler >> 24) & 0xFF));
                ms.WriteByte((byte)((adler >> 16) & 0xFF));
                ms.WriteByte((byte)((adler >> 8) & 0xFF));
                ms.WriteByte((byte)(adler & 0xFF));

                return ms.ToArray();
            }
        }

        public static byte[] Decompress(byte[] zlibData)
        {
            if (zlibData == null) throw new ArgumentNullException(nameof(zlibData));
            if (zlibData.Length < 6)
                throw new InvalidDataException("Zlib stream is too short.");

            int headerLen = ValidateAndSkipHeader(zlibData, 0, zlibData.Length);
            int deflateLen = zlibData.Length - headerLen - 4;
            if (deflateLen < 0)
                throw new InvalidDataException("Zlib stream missing trailing Adler-32 checksum.");

            byte[] result;
            using (var input = new MemoryStream(zlibData, headerLen, deflateLen, writable: false))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: false))
            using (var output = new MemoryStream())
            {
                deflate.CopyTo(output);
                result = output.ToArray();
            }

            uint expectedAdler =
                ((uint)zlibData[zlibData.Length - 4] << 24) |
                ((uint)zlibData[zlibData.Length - 3] << 16) |
                ((uint)zlibData[zlibData.Length - 2] << 8) |
                zlibData[zlibData.Length - 1];

            uint actualAdler = Adler32.Compute(result, 0, result.Length);
            if (actualAdler != expectedAdler)
                throw new InvalidDataException($"Zlib Adler-32 mismatch: expected 0x{expectedAdler:X8}, got 0x{actualAdler:X8}.");

            return result;
        }

        private static int ValidateAndSkipHeader(byte[] data, int offset, int length)
        {
            if (length < 2)
                throw new InvalidDataException("Incomplete zlib header.");

            byte cmf = data[offset];
            byte flg = data[offset + 1];

            if ((cmf & 0x0F) != 8)
                throw new InvalidDataException($"Unsupported zlib compression method: {cmf & 0x0F}.");

            if (((cmf << 8) | flg) % 31 != 0)
                throw new InvalidDataException("Invalid zlib header check bits.");

            bool hasDict = (flg & 0x20) != 0;
            if (hasDict)
                throw new NotSupportedException("Zlib preset dictionaries (FDICT) are not supported.");

            return 2;
        }

        /// <summary>
        /// Streaming RFC 1950 zlib decompressor wrapper over an underlying stream (e.g. concatenated PNG IDAT chunks).
        /// Skips the 2-byte zlib header and streams decoded bytes without buffering the full payload in RAM.
        /// Note: DeflateStream stops cleanly at end-of-deflate; the caller may rely on PNG CRC-32 per chunk for integrity.
        /// </summary>
        public sealed class ZlibDecompressStream : Stream
        {
            private readonly Stream _source;
            private readonly bool _leaveOpen;
            private DeflateStream? _deflate;
            private bool _headerConsumed;
            private bool _disposed;

            public ZlibDecompressStream(Stream source, bool leaveOpen = true)
            {
                _source = source ?? throw new ArgumentNullException(nameof(source));
                _leaveOpen = leaveOpen;
            }

            private void EnsureInitialized()
            {
                if (_headerConsumed) return;
                byte[] header = new byte[2];
                int read = ReadFully(_source, header, 0, 2);
                if (read < 2)
                    throw new InvalidDataException("Unexpected end of stream while reading zlib header.");

                ValidateAndSkipHeader(header, 0, 2);
                _deflate = new DeflateStream(_source, CompressionMode.Decompress, leaveOpen: true);
                _headerConsumed = true;
            }

            private static int ReadFully(Stream stream, byte[] buffer, int offset, int count)
            {
                int total = 0;
                while (total < count)
                {
                    int n = stream.Read(buffer, offset + total, count - total);
                    if (n == 0) break;
                    total += n;
                }
                return total;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(ZlibDecompressStream));
                EnsureInitialized();
                return _deflate!.Read(buffer, offset, count);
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

            protected override void Dispose(bool disposing)
            {
                if (!_disposed && disposing)
                {
                    _disposed = true;
                    _deflate?.Dispose();
                    if (!_leaveOpen)
                        _source.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        /// <summary>
        /// Streaming RFC 1950 zlib compressor wrapping DeflateStream and tracking Adler-32 incrementally.
        /// Disposes DeflateStream before appending the big-endian Adler-32 trailer.
        /// </summary>
        public sealed class ZlibCompressStream : Stream
        {
            private readonly Stream _target;
            private readonly bool _leaveOpen;
            private readonly DeflateStream _deflate;
            private readonly Adler32 _adler;
            private bool _disposed;

            public ZlibCompressStream(Stream target, CompressionLevel level = CompressionLevel.Fastest, bool leaveOpen = true)
            {
                _target = target ?? throw new ArgumentNullException(nameof(target));
                _leaveOpen = leaveOpen;

                // RFC 1950 header: CMF=0x78 (deflate, 32K window). FLG chosen so (CMF*256 + FLG) % 31 == 0.
                byte cmf = 0x78;
                byte flg = level == CompressionLevel.Optimal ? (byte)0x9C : (byte)0x01;
                _target.WriteByte(cmf);
                _target.WriteByte(flg);

                _deflate = new DeflateStream(_target, level, leaveOpen: true);
                _adler = new Adler32();
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
                if (_disposed) throw new ObjectDisposedException(nameof(ZlibCompressStream));
                _deflate.Flush();
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(ZlibCompressStream));
                if (buffer == null) throw new ArgumentNullException(nameof(buffer));
                if (count <= 0) return;
                _adler.Update(buffer, offset, count);
                _deflate.Write(buffer, offset, count);
            }

            protected override void Dispose(bool disposing)
            {
                if (!_disposed && disposing)
                {
                    _disposed = true;
                    // Flush and finalize the deflate stream BEFORE writing the Adler-32 trailer.
                    _deflate.Dispose();

                    uint adler = _adler.Value;
                    _target.WriteByte((byte)((adler >> 24) & 0xFF));
                    _target.WriteByte((byte)((adler >> 16) & 0xFF));
                    _target.WriteByte((byte)((adler >> 8) & 0xFF));
                    _target.WriteByte((byte)(adler & 0xFF));
                    _target.Flush();

                    if (!_leaveOpen)
                        _target.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
