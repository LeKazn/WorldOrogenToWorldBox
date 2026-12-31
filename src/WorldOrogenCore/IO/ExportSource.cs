using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WorldOrogenCore.IO
{
    public sealed class ExportEntry
    {
        public ExportEntry(string relativePath, long sizeBytes)
        {
            RelativePath = ZipArchiveReader.NormalizePath(relativePath);
            FileName = Path.GetFileName(RelativePath);
            Extension = Path.GetExtension(FileName).ToLowerInvariant();
            SizeBytes = sizeBytes;
        }

        public string RelativePath { get; }
        public string FileName { get; }
        public string Extension { get; }
        public long SizeBytes { get; }
    }

    public interface IExportSource : IDisposable
    {
        string SourcePath { get; }
        string DisplayName { get; }
        IReadOnlyList<ExportEntry> Entries { get; }
        Stream OpenEntry(string relativePath);
    }

    public sealed class FolderExportSource : IExportSource
    {
        private readonly string _rootPath;
        private readonly Dictionary<string, string> _fullPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<ExportEntry> _entries = new List<ExportEntry>();

        public string SourcePath => _rootPath;
        public string DisplayName { get; }
        public IReadOnlyList<ExportEntry> Entries => _entries;

        public FolderExportSource(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                throw new ArgumentException("Folder path cannot be empty.", nameof(folderPath));
            if (!Directory.Exists(folderPath))
                throw new DirectoryNotFoundException($"Export folder not found: {folderPath}");

            _rootPath = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            DisplayName = Path.GetFileName(_rootPath);
            if (string.IsNullOrEmpty(DisplayName))
                DisplayName = _rootPath;

            foreach (string file in Directory.GetFiles(_rootPath, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string rel = file.Substring(_rootPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string norm = ZipArchiveReader.NormalizePath(rel);
                if (norm.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                    continue;

                var info = new FileInfo(file);
                _entries.Add(new ExportEntry(norm, info.Length));
                _fullPaths[norm] = file;
            }
        }

        public Stream OpenEntry(string relativePath)
        {
            string norm = ZipArchiveReader.NormalizePath(relativePath);
            if (!_fullPaths.TryGetValue(norm, out string? fullPath))
                throw new FileNotFoundException($"Entry not found in folder: {relativePath}");
            return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        public void Dispose() { }
    }

    public sealed class ZipExportSource : IExportSource
    {
        private readonly ZipArchiveReader _zip;
        private readonly List<ExportEntry> _entries = new List<ExportEntry>();

        public string SourcePath { get; }
        public string DisplayName { get; }
        public IReadOnlyList<ExportEntry> Entries => _entries;

        public ZipExportSource(string zipPath)
        {
            if (string.IsNullOrWhiteSpace(zipPath))
                throw new ArgumentException("ZIP path cannot be empty.", nameof(zipPath));
            if (!File.Exists(zipPath))
                throw new FileNotFoundException($"ZIP export not found: {zipPath}", zipPath);

            SourcePath = Path.GetFullPath(zipPath);
            DisplayName = Path.GetFileNameWithoutExtension(SourcePath);

            var fs = new FileStream(SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                _zip = new ZipArchiveReader(fs, leaveOpen: false);
            }
            catch
            {
                fs.Dispose();
                throw;
            }

            foreach (var entry in _zip.Entries.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
            {
                _entries.Add(new ExportEntry(entry.FullName, entry.UncompressedSize));
            }
        }

        public Stream OpenEntry(string relativePath) => _zip.OpenEntry(relativePath);

        public void Dispose() => _zip.Dispose();
    }

    public sealed class SingleFileExportSource : IExportSource
    {
        private readonly string _fullPath;
        private readonly List<ExportEntry> _entries = new List<ExportEntry>();

        public string SourcePath => _fullPath;
        public string DisplayName { get; }
        public IReadOnlyList<ExportEntry> Entries => _entries;

        public SingleFileExportSource(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path cannot be empty.", nameof(filePath));
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Export file not found: {filePath}", filePath);

            _fullPath = Path.GetFullPath(filePath);
            var info = new FileInfo(_fullPath);
            DisplayName = Path.GetFileNameWithoutExtension(_fullPath);
            _entries.Add(new ExportEntry(info.Name, info.Length));
        }

        public Stream OpenEntry(string relativePath)
        {
            string norm = ZipArchiveReader.NormalizePath(relativePath);
            if (!string.Equals(norm, _entries[0].RelativePath, StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException($"Entry not found in single-file source: {relativePath}");
            return new FileStream(_fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        public void Dispose() { }
    }

    public static class ExportSourceFactory
    {
        public static IExportSource Open(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Source path cannot be empty.", nameof(path));

            if (Directory.Exists(path))
                return new FolderExportSource(path);

            if (!File.Exists(path))
                throw new FileNotFoundException($"World Orogen export path does not exist: {path}", path);

            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".zip")
                return new ZipExportSource(path);

            return new SingleFileExportSource(path);
        }
    }
}
