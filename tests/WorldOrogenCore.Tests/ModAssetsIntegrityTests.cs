using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class ModAssetsIntegrityTests
    {
        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "WorldOrogenToWorldBox.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate repository root (WorldOrogenToWorldBox.sln).");
        }

        [Fact]
        public void ModJson_HasRequiredNmlFields()
        {
            string path = Path.Combine(FindRepoRoot(), "src", "WorldOrogenToWorldBox.Mod", "mod.json");
            Assert.True(File.Exists(path), "mod.json is missing.");

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;

            string[] required = { "name", "author", "version", "description", "iconPath", "RepoUrl" };
            foreach (string key in required)
            {
                Assert.True(root.TryGetProperty(key, out var val), $"mod.json missing '{key}'");
                Assert.False(string.IsNullOrWhiteSpace(val.GetString()), $"mod.json '{key}' is empty");
            }
        }

        [Fact]
        public void ModIcon_IsValid64x64Png()
        {
            string path = Path.Combine(FindRepoRoot(), "src", "WorldOrogenToWorldBox.Mod", "icon.png");
            Assert.True(File.Exists(path), "icon.png is missing.");

            using var fs = File.OpenRead(path);
            PngHeader header = StreamingPngDecoder.ReadHeader(fs);
            Assert.Equal(64, header.Width);
            Assert.Equal(64, header.Height);
            Assert.Equal(8, header.BitDepth);
            Assert.Equal(6, header.ColorType);
        }

        [Fact]
        public void Locales_EnAndEs_HaveIdenticalNonEmptyKeySetsAndRequiredKeys()
        {
            string localesDir = Path.Combine(FindRepoRoot(), "src", "WorldOrogenToWorldBox.Mod", "Locales");
            string enPath = Path.Combine(localesDir, "en.json");
            string esPath = Path.Combine(localesDir, "es.json");
            Assert.True(File.Exists(enPath));
            Assert.True(File.Exists(esPath));

            var en = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(enPath))!;
            var es = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(esPath))!;

            Assert.Equal(en.Keys.OrderBy(k => k), es.Keys.OrderBy(k => k));
            foreach (var kv in en) Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"en.json key '{kv.Key}' is empty");
            foreach (var kv in es) Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"es.json key '{kv.Key}' is empty");

            string[] required =
            {
                "wo_importer_btn",
                "wo_importer_btn Description",
                "world_orogen_importer Title",
                "wo_open_importer"
            };
            foreach (string key in required)
                Assert.Contains(key, en.Keys);
        }

        [Fact]
        public void AllGeneratedTileIds_ExistInVerifiedWorldBox0512Libraries()
        {
            // Verified directly against user's Assembly-CSharp.dll audit (WorldBox 0.51.2)
            var validTiles = new HashSet<string>(StringComparer.Ordinal)
            {
                "deep_ocean",
                "deep_ocean:ice",
                "close_ocean",
                "shallow_waters",
                "sand",
                "sand:snow_sand",
                "hills",
                "hills:snow_hills",
                "mountains",
                "mountains:snow_block",
                "summit",
                "summit:snow_summit",
                "soil_low:grass_low", "soil_high:grass_high",
                "soil_low:jungle_low", "soil_high:jungle_high",
                "soil_low:savanna_low", "soil_high:savanna_high",
                "soil_low:desert_low", "soil_high:desert_high",
                "soil_low:birch_low", "soil_high:birch_high",
                "soil_low:maple_low", "soil_high:maple_high",
                "soil_low:swamp_low", "soil_high:swamp_high",
                "soil_low:permafrost_low", "soil_high:permafrost_high",
                "soil_low:rocklands_low", "soil_high:rocklands_high",
                "soil_low:infernal_low", "soil_high:infernal_high",
                "soil_low:crystal_low", "soil_high:crystal_high",
                "soil_low:flower_low", "soil_high:flower_high",
                "soil_low:clover_low", "soil_high:clover_high",
                "soil_low:enchanted_low", "soil_high:enchanted_high",
                "soil_low:mushroom_low", "soil_high:mushroom_high",
                "soil_low:lemon_low", "soil_high:lemon_high",
                "soil_low:celestial_low", "soil_high:celestial_high",
                "soil_low:garlic_low", "soil_high:garlic_high",
            };

            const int w = 128, h = 64;
            int total = w * h;
            float[] elev = new float[total];
            byte[] koppen = new byte[total];
            float[] precip = new float[total];
            float[] aridity = new float[total];
            float[] seaIce = new float[total];
            byte[] rocks = new byte[total];
            float[] gems = new float[total];

            float[] elevSamples = { -4.0f, -1.0f, -0.1f, 0.03f, 0.4f, 1.5f, 2.7f, 3.8f, 4.3f, 5.5f };
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    // Mix a large monotonous lowland region with relief bands covering every tile class.
                    if (x >= 16 && x < 72 && y >= 14 && y < 48)
                    {
                        elev[i] = 0.5f;
                        koppen[i] = (y < 30) ? (byte)9 /* Cfb */ : (byte)4 /* BWh */;
                        precip[i] = 100f;
                        aridity[i] = (y < 30) ? 1.5f : 0.08f;
                        rocks[i] = 8;
                    }
                    else
                    {
                        elev[i] = elevSamples[x % elevSamples.Length];
                        koppen[i] = (byte)(i % OrogenLayerCatalog.KoppenClasses.Length);
                        precip[i] = (y % 2 == 0) ? 260f : 30f;
                        aridity[i] = (x % 3 == 0) ? 0.08f : 1.5f;
                        rocks[i] = (byte)(x % OrogenLayerCatalog.RockTypes.Length);
                    }
                    seaIce[i] = (y < 4) ? 0.9f : 0f;
                    gems[i] = (x % 17 == 0) ? 0.95f : 0f;
                }
            }

            foreach (bool thematic in new[] { false, true })
            {
                var settings = new ImportSettings { EnableThematicBiomes = thematic, EnableSeaIce = true, Seed = 42 };
                var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, settings);
                var biomes = BiomeClassifier.Classify(terrain, koppen, null, precip, aridity, null, null, null, seaIce, rocks, null, gems, settings);

                foreach (string tileId in biomes.TileIds)
                {
                    Assert.DoesNotContain("mapple", tileId);
                    Assert.True(validTiles.Contains(tileId), $"Unexpected tile ID '{tileId}' (thematic={thematic}) is not in the verified 0.51.2 whitelist.");
                }
            }
        }

        [Fact]
        public void ModProject_CompilesCoreInline_NoExternalCoreDllDependency()
        {
            string repoRoot = FindRepoRoot();
            string csprojPath = Path.Combine(repoRoot, "src", "WorldOrogenToWorldBox.Mod", "WorldOrogenToWorldBox.Mod.csproj");
            string csprojText = File.ReadAllText(csprojPath);

            Assert.DoesNotContain("WorldOrogenCore.csproj", csprojText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(@"..\WorldOrogenCore\**\*.cs", csprojText, StringComparison.Ordinal);

            string libResolverPath = Path.Combine(repoRoot, "src", "WorldOrogenToWorldBox.Mod", "Code", "LibResolver.cs");
            Assert.False(File.Exists(libResolverPath), "LibResolver.cs must remain removed because NML calls GetTypes() before OnModLoad().");
        }

        [Fact]
        public void UiFactory_VerticalLayouts_ControlChildHeight()
        {
            string repoRoot = FindRepoRoot();
            string uiFactoryPath = Path.Combine(repoRoot, "src", "WorldOrogenToWorldBox.Mod", "Code", "UI", "UiFactory.cs");
            string source = File.ReadAllText(uiFactoryPath);

            Assert.Contains("childControlHeight = true;", source, StringComparison.Ordinal);
            Assert.DoesNotContain("childControlHeight = false;", source, StringComparison.Ordinal);
        }

        [Fact]
        public void LoadingSpritesheet_IsValid10FrameRgbaPng()
        {
            string path = Path.Combine(FindRepoRoot(), "src", "WorldOrogenToWorldBox.Mod", "Assets", "orogeny_loading.png");
            Assert.True(File.Exists(path), "Assets/orogeny_loading.png is missing.");

            using var fs = File.OpenRead(path);
            PngHeader header = StreamingPngDecoder.ReadHeader(fs);
            Assert.Equal(1040, header.Width);
            Assert.Equal(108, header.Height);
            Assert.Equal(8, header.BitDepth);
            Assert.Equal(6, header.ColorType);
            Assert.Equal(0, header.Width % 10);
        }

        [Fact]
        public void SpawningIntegration_UsesIgnoresAccessChecksAndFlushesBuildings()
        {
            string repoRoot = FindRepoRoot();
            string accessPath = Path.Combine(repoRoot, "src", "WorldOrogenToWorldBox.Mod", "Code", "AssemblyAccess.cs");
            Assert.True(File.Exists(accessPath), "AssemblyAccess.cs is missing.");
            string accessText = File.ReadAllText(accessPath);
            Assert.Contains("IgnoresAccessChecksTo(\"Assembly-CSharp\")", accessText, StringComparison.Ordinal);

            string popPath = Path.Combine(repoRoot, "src", "WorldOrogenToWorldBox.Mod", "Code", "WorldBoxIntegration", "PostLoadPopulator.cs");
            string popText = File.ReadAllText(popPath);
            Assert.Contains("checkContainer()", popText, StringComparison.Ordinal);
            Assert.Contains("tryGrowVegetation", popText, StringComparison.Ordinal);
            Assert.DoesNotContain("World.world.buildings.addBuilding(asset, tile)", popText, StringComparison.Ordinal);
        }

        [Fact]
        public void SelfUpdaterAndSpawnerOptimizations_FollowContracts()
        {
            string repoRoot = FindRepoRoot();
            string modCodeDir = Path.Combine(repoRoot, "src", "WorldOrogenToWorldBox.Mod", "Code");

            string updaterPath = Path.Combine(modCodeDir, "ModSelfUpdater.cs");
            Assert.True(File.Exists(updaterPath), "ModSelfUpdater.cs is missing.");
            string updaterText = File.ReadAllText(updaterPath);
            Assert.Contains("InformationWindow.ShowWindow", updaterText, StringComparison.Ordinal);
            Assert.Contains("ModReloadService.ReloadLocales", updaterText, StringComparison.Ordinal);
            Assert.Contains("updater_config.json", updaterText, StringComparison.Ordinal);

            string modEntryText = File.ReadAllText(Path.Combine(modCodeDir, "ModEntry.cs"));
            Assert.Contains("wo_update_mod_btn", modEntryText, StringComparison.Ordinal);
            Assert.Contains("wo_update_dir_btn", modEntryText, StringComparison.Ordinal);

            string popText = File.ReadAllText(Path.Combine(modCodeDir, "WorldBoxIntegration", "PostLoadPopulator.cs"));
            Assert.Contains("Delegate.CreateDelegate", popText, StringComparison.Ordinal);

            string catalogText = File.ReadAllText(Path.Combine(modCodeDir, "WorldBoxIntegration", "WorldBoxAssetCatalog.cs"));
            Assert.Contains("\"fruit_bush\"", catalogText, StringComparison.Ordinal);
            Assert.Contains("isOverlaysBiomeTags", catalogText, StringComparison.Ordinal);

            string windowText = File.ReadAllText(Path.Combine(modCodeDir, "UI", "ImporterWindow.cs"));
            Assert.Contains("RefreshLoadingSpritesheet()", windowText, StringComparison.Ordinal);
        }
    }
}
