using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NeoModLoader.api;
using NeoModLoader.General;
using UnityEngine;
using WorldOrogenToWorldBox.Mod.UI;
using WorldOrogenToWorldBox.Mod.WorldBoxIntegration;

namespace WorldOrogenToWorldBox.Mod
{
    /// <summary>
    /// Initializes WorldOrogenToWorldBox runtime services, locales, UI window, and main-tab button.
    /// </summary>
    public static class ModBootstrap
    {
        public static string ModFolderPath { get; private set; }
        public static string ImportsFolderPath { get; private set; }
        public static Sprite ModIconSprite { get; private set; }

        private static bool _tabButtonAdded;

        public static void Initialize(ModEntry modEntry, ModDeclare declare)
        {
            ModFolderPath = declare.FolderPath;
            ImportsFolderPath = Path.Combine(ModFolderPath, "Imports");
            EnsureDirectory(ImportsFolderPath);

            EnsureFallbackLocales();
            ModIconSprite = CreateSpriteFromPng(Path.Combine(ModFolderPath, "icon.png"));

            if (WorldBoxWorldBuilder.Instance == null)
            {
                modEntry.gameObject.AddComponent<WorldBoxWorldBuilder>();
            }

            try
            {
                ImporterWindow.CreateAndInit(ImporterWindow.WindowIdConst, new Vector2(640f, 360f));
            }
            catch (Exception ex)
            {
                ModEntry.LogError("Failed to initialize ImporterWindow: " + ex);
            }

            AttachMainTabButton();

            ModEntry.LogInfo("Initialized v" + declare.Version + " (Imports: " + ImportsFolderPath + ")");
        }

        public static void EnsureMainTabButton(ModEntry modEntry)
        {
            if (_tabButtonAdded || modEntry == null) return;
            if (!AttachMainTabButton() && modEntry.gameObject.activeInHierarchy)
            {
                modEntry.StartCoroutine(DeferredAttachButton());
            }
        }

        public static void OpenImporterWindow()
        {
            try
            {
                if (ImporterWindow.Instance == null)
                {
                    ImporterWindow.CreateAndInit(ImporterWindow.WindowIdConst, new Vector2(640f, 360f));
                }
                ScrollWindow.showWindow(ImporterWindow.WindowIdConst);
            }
            catch (Exception ex)
            {
                ModEntry.LogError("Could not open ImporterWindow: " + ex);
            }
        }

        public static void ReloadAssets()
        {
            try
            {
                if (!string.IsNullOrEmpty(ModFolderPath))
                {
                    ModIconSprite = CreateSpriteFromPng(Path.Combine(ModFolderPath, "icon.png"));
                }
                ImporterWindow.Instance?.RefreshLoadingSpritesheet();
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("ReloadAssets warning: " + ex.Message);
            }
        }

        private static void EnsureDirectory(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not create directory '" + path + "': " + ex.Message);
            }
        }

        private static bool AttachMainTabButton()
        {
            if (_tabButtonAdded) return true;

            try
            {
                PowersTab tab = PowerButtonCreator.GetTab(PowerTabNames.Main);
                if (tab == null) return false;

                PowerButton btn = PowerButtonCreator.CreateWindowButton(
                    "wo_importer_btn",
                    ImporterWindow.WindowIdConst,
                    ModIconSprite);
                PowerButtonCreator.AddButtonToTab(btn, tab);
                _tabButtonAdded = true;
                return true;
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Main tab button retry pending: " + ex.Message);
                return false;
            }
        }

        private static IEnumerator DeferredAttachButton()
        {
            for (int i = 0; i < 30 && !_tabButtonAdded; i++)
            {
                yield return new WaitForSeconds(0.5f);
                AttachMainTabButton();
            }

            if (!_tabButtonAdded)
            {
                ModEntry.LogWarning("Main tab unavailable; use Mod Hub -> Open Importer.");
            }
        }

        private static Sprite CreateSpriteFromPng(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    byte[] raw = File.ReadAllBytes(filePath);
                    Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    tex.filterMode = FilterMode.Point;
                    if (ImageConversion.LoadImage(tex, raw))
                    {
                        return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                    }
                    UnityEngine.Object.Destroy(tex);
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Icon load failed, falling back to vanilla sprite: " + ex.Message);
            }

            return SpriteTextureLoader.getSprite("ui/Icons/iconWorldInfo");
        }

        private static void EnsureFallbackLocales()
        {
            var keys = new Dictionary<string, string>
            {
                { "wo_importer_btn", "World Orogen" },
                { "wo_importer_btn Description", "Import equirectangular World Orogen exports into a custom-sized WorldBox world." },
                { "world_orogen_importer Title", "World Orogen Importer" },
                { "wo_open_importer", "Open Importer" },
                { "wo_update_mod", "Update Mod" },
                { "wo_update_dir", "Update Folder" }
            };

            foreach (var pair in keys)
            {
                try
                {
                    if (!LM.Has(pair.Key))
                    {
                        LM.AddToCurrentLocale(pair.Key, pair.Value);
                    }
                }
                catch
                {
                    // Locale manager may not be ready yet; Locales/*.json will load through NML.
                }
            }
        }
    }
}
