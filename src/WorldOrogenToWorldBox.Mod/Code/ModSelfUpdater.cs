using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NeoModLoader.services;
using NeoModLoader.ui;
using Newtonsoft.Json;
using UnityEngine;
using WorldOrogenToWorldBox.Mod.UI;

namespace WorldOrogenToWorldBox.Mod
{
    /// <summary>
    /// Updates WorldOrogenToWorldBox directly from a configured source repository or prebuilt mod folder
    /// via the NeoModLoader mod-info toolbar. Applies locale/asset updates live and notifies the user
    /// whenever a DLL change requires restarting WorldBox.
    /// </summary>
    public static class ModSelfUpdater
    {
        private const string ConfigFileName = "updater_config.json";
        private const string DefaultRepoCandidate = @"C:\dev\WorldOrogenToWorldBox";

        private static bool _isUpdating;

        private sealed class UpdaterConfig
        {
            [JsonProperty("sourceDirectory")]
            public string SourceDirectory { get; set; }
        }

        private sealed class UpdateResult
        {
            public bool Success { get; set; }
            public bool DllChanged { get; set; }
            public bool AssetsChanged { get; set; }
            public string Version { get; set; } = string.Empty;
            public string SourceDirectory { get; set; } = string.Empty;
            public string ErrorMessage { get; set; } = string.Empty;
            public string WarningMessage { get; set; } = string.Empty;
        }

        public static string GetConfigPath()
        {
            return Path.Combine(ModBootstrap.ModFolderPath ?? string.Empty, ConfigFileName);
        }

        public static string GetConfiguredDirectory()
        {
            try
            {
                string path = GetConfigPath();
                if (!File.Exists(path)) return null;
                var cfg = JsonConvert.DeserializeObject<UpdaterConfig>(File.ReadAllText(path));
                return string.IsNullOrWhiteSpace(cfg?.SourceDirectory) ? null : cfg.SourceDirectory.Trim();
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not read updater_config.json: " + ex.Message);
                return null;
            }
        }

        public static void SetConfiguredDirectory(string dir)
        {
            try
            {
                string path = GetConfigPath();
                string parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);

                var cfg = new UpdaterConfig { SourceDirectory = dir };
                File.WriteAllText(path, JsonConvert.SerializeObject(cfg, Formatting.Indented));
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not write updater_config.json: " + ex.Message);
            }
        }

        public static string ResolveDefaultSourceDirectory()
        {
            string saved = GetConfiguredDirectory();
            if (!string.IsNullOrEmpty(saved) && Directory.Exists(saved))
                return saved;

            if (Directory.Exists(DefaultRepoCandidate) && IsValidSourceDirectory(DefaultRepoCandidate, out _, out _))
                return DefaultRepoCandidate;

            if (!string.IsNullOrEmpty(ModBootstrap.ModFolderPath))
            {
                try
                {
                    DirectoryInfo cur = new DirectoryInfo(ModBootstrap.ModFolderPath);
                    for (int i = 0; i < 4 && cur.Parent != null; i++)
                    {
                        cur = cur.Parent;
                        if (IsValidSourceDirectory(cur.FullName, out bool isRepo, out _) && isRepo)
                            return cur.FullName;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        public static void PickSourceDirectory()
        {
            string startDir = ResolveDefaultSourceDirectory() ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string picked = NativeWindowsDialogs.PickFolder(
                UiFactory.SafeLoc("wo_update_dir", "Select WorldOrogenToWorldBox Folder"),
                startDir);
            if (string.IsNullOrEmpty(picked)) return;

            if (!IsValidSourceDirectory(picked, out _, out _))
            {
                string msg = string.Format(
                    UiFactory.SafeLoc(
                        "wo_update_dir_invalid",
                        "Selected folder is neither a WorldOrogenToWorldBox repository nor a prebuilt mod folder:\n{0}"),
                    picked);
                ShowNotice(msg);
                return;
            }

            SetConfiguredDirectory(picked);
            ShowNotice(string.Format(
                UiFactory.SafeLoc("wo_update_dir_saved", "Update source directory saved:\n{0}"),
                picked));
        }

        public static void TriggerUpdate(ModEntry modEntry)
        {
            if (modEntry == null) return;
            if (_isUpdating)
            {
                ShowNotice(UiFactory.SafeLoc("wo_update_already_running", "An update is already in progress."));
                return;
            }

            string sourceDir = ResolveDefaultSourceDirectory();
            if (string.IsNullOrEmpty(sourceDir) || !Directory.Exists(sourceDir))
            {
                string picked = NativeWindowsDialogs.PickFolder(
                    UiFactory.SafeLoc("wo_update_dir", "Select WorldOrogenToWorldBox Folder"),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                if (string.IsNullOrEmpty(picked)) return;

                if (!IsValidSourceDirectory(picked, out _, out _))
                {
                    ShowNotice(string.Format(
                        UiFactory.SafeLoc(
                            "wo_update_dir_invalid",
                            "Selected folder is neither a WorldOrogenToWorldBox repository nor a prebuilt mod folder:\n{0}"),
                        picked));
                    return;
                }

                sourceDir = picked;
                SetConfiguredDirectory(sourceDir);
            }

            string modFolder = ModBootstrap.ModFolderPath;
            string gameDir = ResolveGameDir(modFolder);

            _isUpdating = true;
            ShowNotice(UiFactory.SafeLoc(
                "wo_update_running",
                "Updating WorldOrogenToWorldBox...\nPlease wait a moment."));

            modEntry.StartCoroutine(RunUpdateCoroutine(modEntry, sourceDir, modFolder, gameDir));
        }

        private static IEnumerator RunUpdateCoroutine(ModEntry modEntry, string sourceDir, string modFolder, string gameDir)
        {
            Task<UpdateResult> task = Task.Run(() => ExecuteUpdate(sourceDir, modFolder, gameDir));
            while (!task.IsCompleted)
            {
                yield return null;
            }

            _isUpdating = false;

            UpdateResult result;
            if (task.IsFaulted)
            {
                Exception ex = task.Exception != null ? task.Exception.GetBaseException() : new Exception("Unknown update error");
                result = new UpdateResult
                {
                    Success = false,
                    SourceDirectory = sourceDir,
                    ErrorMessage = ex.Message
                };
                ModEntry.LogError("Mod self-update failed: " + ex);
            }
            else
            {
                result = task.Result;
            }

            if (!result.Success)
            {
                ModEntry.LogError("Mod self-update error: " + result.ErrorMessage);
                ShowNotice(string.Format(
                    UiFactory.SafeLoc(
                        "wo_update_failed",
                        "Update failed:\n{0}\n\nSee NeoModLoader console for full details."),
                    result.ErrorMessage));
                yield break;
            }

            if (!string.IsNullOrEmpty(result.WarningMessage))
            {
                ModEntry.LogWarning("Mod self-update note: " + result.WarningMessage);
            }

            if (result.DllChanged || result.AssetsChanged)
            {
                try
                {
                    ModReloadService.ReloadLocales(modEntry);
                }
                catch (Exception ex)
                {
                    ModEntry.LogWarning("Locale reload warning: " + ex.Message);
                }

                try
                {
                    LocalizedTextManager.updateTexts();
                }
                catch
                {
                }

                ModBootstrap.ReloadAssets();
            }

            string versionText = string.IsNullOrEmpty(result.Version) ? "?" : result.Version;
            if (result.DllChanged)
            {
                ModEntry.LogInfo("Mod updated to v" + versionText + " (DLL changed — restart WorldBox required).");
                ShowNotice(string.Format(
                    UiFactory.SafeLoc(
                        "wo_update_restart_required",
                        "Mod updated to v{0} from:\n{1}\n\nCode (DLL) changed.\nIMPORTANT: Restart WorldBox to apply the update."),
                    versionText, result.SourceDirectory));
            }
            else if (result.AssetsChanged)
            {
                ModEntry.LogInfo("Mod updated to v" + versionText + " (assets/locales applied live — no restart needed).");
                ShowNotice(string.Format(
                    UiFactory.SafeLoc(
                        "wo_update_live_applied",
                        "Mod updated to v{0} from:\n{1}\n\nOnly locales/assets changed and were applied live.\nNo restart required."),
                    versionText, result.SourceDirectory));
            }
            else
            {
                ModEntry.LogInfo("Mod is already up to date (v" + versionText + ").");
                ShowNotice(string.Format(
                    UiFactory.SafeLoc(
                        "wo_update_up_to_date",
                        "Mod is already up to date (v{0}).\nSource: {1}\nNo restart required."),
                    versionText, result.SourceDirectory));
            }
        }

        private static UpdateResult ExecuteUpdate(string sourceDir, string modFolder, string gameDir)
        {
            var result = new UpdateResult { SourceDirectory = sourceDir };
            if (!IsValidSourceDirectory(sourceDir, out bool isRepo, out string csprojPath))
            {
                result.ErrorMessage = "Directory is not a valid WorldOrogenToWorldBox repository or compiled mod folder.";
                return result;
            }

            if (string.IsNullOrEmpty(modFolder) || !Directory.Exists(modFolder))
            {
                result.ErrorMessage = "Installed mod folder does not exist: " + modFolder;
                return result;
            }

            string beforeDllHash = ComputeFileHash(Path.Combine(modFolder, "WorldOrogenToWorldBox.dll"));
            Dictionary<string, string> beforeAssets = SnapshotAssetHashes(modFolder);

            string payloadDir = sourceDir;
            string modProjDir = null;

            if (isRepo)
            {
                modProjDir = Path.GetDirectoryName(csprojPath);
                if (Directory.Exists(Path.Combine(sourceDir, ".git")))
                {
                    if (!RunProcess("git", "pull --ff-only", sourceDir, 25000, out int gitExit, out string gitOut, out string gitErr))
                    {
                        result.WarningMessage = "git pull skipped: " + FirstNonEmptyLine(gitErr, gitOut);
                    }
                    else if (gitExit != 0)
                    {
                        result.WarningMessage = "git pull returned exit code " + gitExit + ": " + FirstNonEmptyLine(gitErr, gitOut);
                    }
                }

                if (string.IsNullOrEmpty(gameDir) || !File.Exists(Path.Combine(gameDir, "worldbox.exe")))
                {
                    result.ErrorMessage = "Could not locate worldbox.exe directory to compile the mod.";
                    return result;
                }

                string buildArgs = $"build \"{csprojPath}\" -c Release \"-p:GameDir={gameDir}\"";
                if (!RunProcess("dotnet", buildArgs, sourceDir, 120000, out int buildExit, out string buildOut, out string buildErr))
                {
                    result.ErrorMessage = "Failed to invoke dotnet: " + FirstNonEmptyLine(buildErr, buildOut);
                    return result;
                }

                if (buildExit != 0)
                {
                    result.ErrorMessage = "dotnet build failed (exit " + buildExit + "): " + FirstNonEmptyLine(buildErr, buildOut);
                    return result;
                }

                payloadDir = Path.Combine(modProjDir, "bin", "Release");
                if (!Directory.Exists(payloadDir) || !File.Exists(Path.Combine(payloadDir, "WorldOrogenToWorldBox.dll")))
                {
                    result.ErrorMessage = "Built WorldOrogenToWorldBox.dll not found in " + payloadDir;
                    return result;
                }
            }

            // Copy DLL + optional PDB (safe under NML COMPILED_NEOMOD since Assembly.Load reads bytes).
            string srcDll = Path.Combine(payloadDir, "WorldOrogenToWorldBox.dll");
            if (File.Exists(srcDll))
            {
                File.Copy(srcDll, Path.Combine(modFolder, "WorldOrogenToWorldBox.dll"), overwrite: true);
            }

            string srcPdb = Path.Combine(payloadDir, "WorldOrogenToWorldBox.pdb");
            if (File.Exists(srcPdb))
            {
                File.Copy(srcPdb, Path.Combine(modFolder, "WorldOrogenToWorldBox.pdb"), overwrite: true);
            }

            string metaRoot = isRepo ? modProjDir : payloadDir;
            CopyIfExists(Path.Combine(metaRoot, "mod.json"), Path.Combine(modFolder, "mod.json"));
            CopyIfExists(Path.Combine(metaRoot, "icon.png"), Path.Combine(modFolder, "icon.png"));
            CopyIfExists(
                Path.Combine(metaRoot, "Assets", "orogeny_loading.png"),
                Path.Combine(modFolder, "Assets", "orogeny_loading.png"));

            string srcLocales = Path.Combine(metaRoot, "Locales");
            if (Directory.Exists(srcLocales))
            {
                string dstLocales = Path.Combine(modFolder, "Locales");
                Directory.CreateDirectory(dstLocales);
                foreach (string file in Directory.GetFiles(srcLocales, "*.json"))
                {
                    File.Copy(file, Path.Combine(dstLocales, Path.GetFileName(file)), overwrite: true);
                }
            }

            // Clear stale NML compiled cache if present.
            if (!string.IsNullOrEmpty(gameDir))
            {
                try
                {
                    string compiledModsDir = Path.Combine(gameDir, "worldbox_Data", "StreamingAssets", "mods", "NML", "CompiledMods");
                    if (Directory.Exists(compiledModsDir))
                    {
                        foreach (string stale in Directory.GetFiles(compiledModsDir, "*WorldOrogenToWorldBox*"))
                        {
                            File.Delete(stale);
                        }
                    }
                }
                catch
                {
                }
            }

            string afterDllHash = ComputeFileHash(Path.Combine(modFolder, "WorldOrogenToWorldBox.dll"));
            Dictionary<string, string> afterAssets = SnapshotAssetHashes(modFolder);

            result.DllChanged = !string.Equals(beforeDllHash, afterDllHash, StringComparison.Ordinal);
            result.AssetsChanged = !AreDictionariesEqual(beforeAssets, afterAssets);
            result.Version = ReadModVersion(Path.Combine(modFolder, "mod.json"));
            result.Success = true;
            return result;
        }

        private static bool IsValidSourceDirectory(string dir, out bool isRepo, out string csprojPath)
        {
            isRepo = false;
            csprojPath = null;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return false;

            string repoProj = Path.Combine(dir, "src", "WorldOrogenToWorldBox.Mod", "WorldOrogenToWorldBox.Mod.csproj");
            if (File.Exists(repoProj))
            {
                isRepo = true;
                csprojPath = repoProj;
                return true;
            }

            string directProj = Path.Combine(dir, "WorldOrogenToWorldBox.Mod.csproj");
            if (File.Exists(directProj))
            {
                isRepo = true;
                csprojPath = directProj;
                return true;
            }

            if (File.Exists(Path.Combine(dir, "WorldOrogenToWorldBox.dll")) ||
                (File.Exists(Path.Combine(dir, "mod.json")) && Directory.Exists(Path.Combine(dir, "Locales"))))
            {
                return true;
            }

            return false;
        }

        private static string ResolveGameDir(string modFolder)
        {
            if (!string.IsNullOrEmpty(modFolder))
            {
                try
                {
                    DirectoryInfo di = new DirectoryInfo(modFolder);
                    if (di.Parent?.Parent != null && File.Exists(Path.Combine(di.Parent.Parent.FullName, "worldbox.exe")))
                        return di.Parent.Parent.FullName;
                }
                catch
                {
                }
            }

            try
            {
                string dataParent = Path.GetDirectoryName(Application.dataPath);
                if (!string.IsNullOrEmpty(dataParent) && File.Exists(Path.Combine(dataParent, "worldbox.exe")))
                    return dataParent;
            }
            catch
            {
            }

            string envDir = Environment.GetEnvironmentVariable("WORLDBOX_DIR");
            if (!string.IsNullOrEmpty(envDir) && File.Exists(Path.Combine(envDir, "worldbox.exe")))
                return envDir;

            return null;
        }

        private static bool RunProcess(
            string fileName,
            string arguments,
            string workingDir,
            int timeoutMs,
            out int exitCode,
            out string stdout,
            out string stderr)
        {
            exitCode = -1;
            stdout = string.Empty;
            stderr = string.Empty;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using (var proc = new Process { StartInfo = psi })
                {
                    if (!proc.Start())
                    {
                        stderr = "Process failed to start.";
                        return false;
                    }

                    Task<string> outTask = Task.Run(() => proc.StandardOutput.ReadToEnd());
                    Task<string> errTask = Task.Run(() => proc.StandardError.ReadToEnd());

                    if (!proc.WaitForExit(timeoutMs))
                    {
                        try { proc.Kill(); } catch { }
                        stderr = fileName + " timed out after " + (timeoutMs / 1000) + "s.";
                        return false;
                    }

                    Task.WaitAll(new Task[] { outTask, errTask }, 3000);
                    stdout = outTask.IsCompleted ? outTask.Result : string.Empty;
                    stderr = errTask.IsCompleted ? errTask.Result : string.Empty;
                    exitCode = proc.ExitCode;
                    return true;
                }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return false;
            }
        }

        private static void CopyIfExists(string src, string dst)
        {
            if (!File.Exists(src)) return;
            string parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                Directory.CreateDirectory(parent);
            File.Copy(src, dst, overwrite: true);
        }

        private static Dictionary<string, string> SnapshotAssetHashes(string modFolder)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] relFiles = { "mod.json", "icon.png", Path.Combine("Assets", "orogeny_loading.png") };
            foreach (string rel in relFiles)
            {
                string full = Path.Combine(modFolder, rel);
                if (File.Exists(full))
                    dict[rel] = ComputeFileHash(full);
            }

            string localesDir = Path.Combine(modFolder, "Locales");
            if (Directory.Exists(localesDir))
            {
                foreach (string file in Directory.GetFiles(localesDir, "*.json"))
                {
                    dict[Path.Combine("Locales", Path.GetFileName(file))] = ComputeFileHash(file);
                }
            }

            return dict;
        }

        private static string ComputeFileHash(string path)
        {
            try
            {
                if (!File.Exists(path)) return string.Empty;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    byte[] hash = sha.ComputeHash(fs);
                    return BitConverter.ToString(hash).Replace("-", string.Empty);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool AreDictionariesEqual(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
            {
                if (!b.TryGetValue(kv.Key, out string val) || !string.Equals(kv.Value, val, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static string ReadModVersion(string modJsonPath)
        {
            try
            {
                if (!File.Exists(modJsonPath)) return string.Empty;
                var obj = JsonConvert.DeserializeObject<Dictionary<string, object>>(File.ReadAllText(modJsonPath));
                if (obj != null && obj.TryGetValue("version", out object v) && v != null)
                    return v.ToString();
            }
            catch
            {
            }
            return string.Empty;
        }

        private static string FirstNonEmptyLine(string primary, string fallback)
        {
            string combined = string.IsNullOrWhiteSpace(primary) ? fallback : primary;
            if (string.IsNullOrWhiteSpace(combined)) return "Unknown error.";
            string[] lines = combined.Replace("\r\n", "\n").Split('\n');
            foreach (string line in lines)
            {
                string t = line.Trim();
                if (t.Length > 0) return t.Length > 220 ? t.Substring(0, 220) + "..." : t;
            }
            return "Unknown error.";
        }

        private static void ShowNotice(string message)
        {
            try
            {
                InformationWindow.ShowWindow(message);
            }
            catch
            {
                ModEntry.LogInfo(message);
            }
        }
    }
}
