using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace WorldOrogenToWorldBox.Mod
{
    public sealed class RecentPathsStore
    {
        private const int MaxEntries = 8;
        private const string FileName = "recent_paths.json";

        private readonly string _storePath;
        private readonly List<string> _paths = new List<string>();

        public IReadOnlyList<string> Paths => _paths;

        public RecentPathsStore(string modFolderPath)
        {
            _storePath = Path.Combine(modFolderPath ?? string.Empty, FileName);
            Load();
        }

        public void Add(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try
            {
                full = Path.GetFullPath(path.Trim());
            }
            catch
            {
                return;
            }

            _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            _paths.Insert(0, full);
            if (_paths.Count > MaxEntries)
            {
                _paths.RemoveRange(MaxEntries, _paths.Count - MaxEntries);
            }
            Save();
        }

        public static List<string> GetImportsFolderEntries(string importsFolderPath)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(importsFolderPath) || !Directory.Exists(importsFolderPath))
                return results;

            try
            {
                foreach (string dir in Directory.GetDirectories(importsFolderPath))
                {
                    results.Add(dir);
                }

                foreach (string file in Directory.GetFiles(importsFolderPath))
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".zip" || ext == ".png")
                    {
                        results.Add(file);
                    }
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not list Imports folder: " + ex.Message);
            }

            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        private void Load()
        {
            _paths.Clear();
            try
            {
                if (!File.Exists(_storePath)) return;
                string json = File.ReadAllText(_storePath);
                var loaded = JsonConvert.DeserializeObject<List<string>>(json);
                if (loaded == null) return;

                foreach (string item in loaded)
                {
                    if (!string.IsNullOrWhiteSpace(item) && (Directory.Exists(item) || File.Exists(item)))
                    {
                        _paths.Add(item);
                        if (_paths.Count >= MaxEntries) break;
                    }
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not load recent_paths.json: " + ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(_storePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonConvert.SerializeObject(_paths, Formatting.Indented);
                File.WriteAllText(_storePath, json);
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not save recent_paths.json: " + ex.Message);
            }
        }
    }
}
