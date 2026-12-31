using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace WorldOrogenCore.IO
{
    public sealed class ZipArchiveEntryInfo
    {
        public ZipArchiveEntryInfo(string fullName, ushort compressionMethod, long compressedSize, long uncompressedSize, long localHeaderOffset)
        {
            FullName = fullName;
            CompressionMethod = compressionMethod;
            CompressedSize = compressedSize;
            UncompressedSize = uncompressedSize;
            LocalHeaderOffset = localHeaderOffset;
        }

        public string FullName { get; }
        public ushort CompressionMethod { get; }
        public long CompressedSize { get; }
        public long UncompressedSize { get; }
        public long LocalHeaderOffset { get; }
    }

    /// <summary>
    /// Minimal pure-C# ZIP archive reader over DeflateStream (no System.IO.Compression.ZipFile dependency).
    /// Supports Stored (0) and Deflate (8), UTF-8 filenames, and ZIP64-safe boundary checks for standard exports.
    /// </summary>
    public sealed class ZipArchiveReader : IDisposable
    {
        private const uint EocdSignature = 0x06054B50u;
        private const uint CentralDirSignature = 0x02014B50u;
        private const uint LocalHeaderSignature = 0x04034B50u;

        private readonly Stream _stream;
        private readonly bool _leaveOpen;
        private readonly List<ZipArchiveEntryInfo> _entries = new List<ZipArchiveEntryInfo>();
        private readonly Dictionary<string, ZipArchiveEntryInfo> _byNormalizedPath = new Dictionary<string, ZipArchiveEntryInfo>(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        public IReadOnlyList<ZipArchiveEntryInfo> Entries => _entries;

        public ZipArchiveReader(Stream stream, bool leaveOpen = false)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (!_stream.CanSeek || !_stream.CanRead)
                throw new ArgumentException("ZIP stream must be readable and seekable.", nameof(stream));
            _leaveOpen = leaveOpen;

            ParseCentralDirectory();
        }

        public static string NormalizePath(string path)
        {
            string normalized = path.Replace('\\', '/').Trim();
            while (normalized.StartsWith("./", StringComparison.Ordinal))
                normalized = normalized.Substring(2);
            return normalized.TrimStart('/');
        }

        private void ParseCentralDirectory()
        {
            long length = _stream.Length;
            if (length < 22)
                throw new InvalidDataException("Stream is too small to be a valid ZIP archive.");

            int maxSearch = (int)Math.Min(length, 65557); // 65535 comment + 22 EOCD
            byte[] tail = new byte[maxSearch];
            _stream.Seek(length - maxSearch, SeekOrigin.Begin);
            ReadExact(_stream, tail, 0, maxSearch);

            int eocdOffset = -1;
            for (int i = maxSearch - 22; i >= 0; i--)
            {
                if (ReadUInt32LE(tail, i) == EocdSignature)
                {
                    ushort commentLen = ReadUInt16LE(tail, i + 20);
                    if (i + 22 + commentLen == maxSearch)
                    {
                        eocdOffset = i;
                        break;
                    }
                }
            }

            if (eocdOffset < 0)
                throw new InvalidDataException("Could not find ZIP End of Central Directory record.");

            ushort entryCount = ReadUInt16LE(tail, eocdOffset + 10);
            uint cdSize = ReadUInt32LE(tail, eocdOffset + 12);
            uint cdOffset = ReadUInt32LE(tail, eocdOffset + 16);

            if (cdOffset == 0xFFFFFFFFu || entryCount == 0xFFFF)
                throw new NotSupportedException("ZIP64 archives are not currently supported.");

            if ((long)cdOffset + cdSize > length)
                throw new InvalidDataException("ZIP Central Directory extends past end of stream.");

            _stream.Seek(cdOffset, SeekOrigin.Begin);
            byte[] cdBuffer = new byte[cdSize];
            ReadExact(_stream, cdBuffer, 0, (int)cdSize);

            int pos = 0;
            for (int i = 0; i < entryCount; i++)
            {
                if (pos + 46 > cdBuffer.Length)
                    throw new InvalidDataException("Truncated ZIP Central Directory entry.");

                uint sig = ReadUInt32LE(cdBuffer, pos);
                if (sig != CentralDirSignature)
                    throw new InvalidDataException($"Invalid ZIP Central Directory signature at offset {cdOffset + pos}.");

                ushort flags = ReadUInt16LE(cdBuffer, pos + 8);
                ushort method = ReadUInt16LE(cdBuffer, pos + 10);
                uint compSize = ReadUInt32LE(cdBuffer, pos + 20);
                uint uncompSize = ReadUInt32LE(cdBuffer, pos + 24);
                ushort nameLen = ReadUInt16LE(cdBuffer, pos + 28);
                ushort extraLen = ReadUInt16LE(cdBuffer, pos + 30);
                ushort commentLen = ReadUInt16LE(cdBuffer, pos + 32);
                uint localHeaderOffset = ReadUInt32LE(cdBuffer, pos + 42);

                int nameStart = pos + 46;
                if (nameStart + nameLen + extraLen + commentLen > cdBuffer.Length)
                    throw new InvalidDataException("Truncated ZIP entry metadata.");

                bool isUtf8 = (flags & 0x0800) != 0;
                Encoding enc = isUtf8 ? Encoding.UTF8 : Encoding.UTF8;
                string rawName = enc.GetString(cdBuffer, nameStart, nameLen);
                string normName = NormalizePath(rawName);

                pos = nameStart + nameLen + extraLen + commentLen;

                // Skip directories and macOS junk metadata entries.
                if (string.IsNullOrEmpty(normName) ||
                    rawName.EndsWith("/", StringComparison.Ordinal) ||
                    rawName.EndsWith("\\", StringComparison.Ordinal) ||
                    normName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
                    normName.EndsWith("/.DS_Store", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normName, ".DS_Store", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var info = new ZipArchiveEntryInfo(normName, method, compSize, uncompSize, localHeaderOffset);
                _entries.Add(info);
                _byNormalizedPath[normName] = info;
            }
        }

        public Stream OpenEntry(string relativePath)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ZipArchiveReader));
            string norm = NormalizePath(relativePath);
            if (!_byNormalizedPath.TryGetValue(norm, out ZipArchiveEntryInfo? entry))
                throw new FileNotFoundException($"Entry not found in ZIP archive: {relativePath}");

            _stream.Seek(entry.LocalHeaderOffset, SeekOrigin.Begin);
            byte[] localHeader = new byte[30];
            ReadExact(_stream, localHeader, 0, 30);

            if (ReadUInt32LE(localHeader, 0) != LocalHeaderSignature)
                throw new InvalidDataException($"Invalid local file header for ZIP entry: {entry.FullName}");

            ushort nameLen = ReadUInt16LE(localHeader, 26);
            ushort extraLen = ReadUInt16LE(localHeader, 28);
            long dataStart = entry.LocalHeaderOffset + 30L + nameLen + extraLen;

            if (dataStart + entry.CompressedSize > _stream.Length)
                throw new InvalidDataException($"ZIP entry data extends past end of stream: {entry.FullName}");

            _stream.Seek(dataStart, SeekOrigin.Begin);
            var bounded = new BoundedReadStream(_stream, entry.CompressedSize);

            if (entry.CompressionMethod == 0)
                return bounded;

            if (entry.CompressionMethod == 8)
                return new DeflateStream(bounded, CompressionMode.Decompress, leaveOpen: false);

            throw new NotSupportedException($"Unsupported ZIP compression method {entry.CompressionMethod} for entry: {entry.FullName}");
        }

        private static ushort ReadUInt16LE(byte[] buf, int offset)
            => (ushort)(buf[offset] | (buf[offset + 1] << 8));

        private static uint ReadUInt32LE(byte[] buf, int offset)
            => (uint)(buf[offset] |
                      (buf[offset + 1] << 8) |
                      (buf[offset + 2] << 16) |
                      (buf[offset + 3] << 24));

        private static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n == 0)
                    throw new EndOfStreamException($"Unexpected end of ZIP stream (needed {count} bytes, got {total}).");
                total += n;
            }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                if (!_leaveOpen)
                    _stream.Dispose();
            }
        }

        private sealed class BoundedReadStream : Stream
        {
            private readonly Stream _inner;
            private long _remaining;

            public BoundedReadStream(Stream inner, long length)
            {
                _inner = inner;
                _remaining = length;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0 || count == 0) return 0;
                int toRead = (int)Math.Min(count, _remaining);
                int n = _inner.Read(buffer, offset, toRead);
                _remaining -= n;
                return n;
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
