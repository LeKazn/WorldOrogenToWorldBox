using System;
using System.Collections.Generic;
using WorldOrogenCore.Output;

namespace WorldOrogenCore.Processing
{
    /// <summary>
    /// Deterministically plans trees, bushes, cacti, flowers, and capped biome-native wildlife
    /// ready for WorldBox 0.51.2 simulation via native post-load placement.
    /// </summary>
    public static class FloraFaunaPlanner
    {
        private const int AbsoluteWildlifeCap = 650;

        public static (List<FloraPlacement> Flora, List<WildlifePlacement> Wildlife) Plan(
            TerrainGrid terrain,
            BiomeGrid biomes,
            float[]? precipMm,
            float[]? aridity,
            byte[]? satelliteRgb,
            IReadOnlyList<MineralPlacement> minerals,
            ImportSettings settings)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;

            var mineralOccupied = new bool[total];
            foreach (var m in minerals)
                mineralOccupied[m.Y * w + m.X] = true;

            var flora = new List<FloraPlacement>();
            var wildlife = new List<WildlifePlacement>();
            float floraDensity = Math.Max(0f, Math.Min(1f, settings.FloraDensity));
            float wildlifeDensity = Math.Max(0f, Math.Min(1f, settings.WildlifeDensity));

            int landTiles = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    string baseTile = terrain.BaseTiles[i];
                    if (baseTile != "soil_low" && baseTile != "soil_high" && baseTile != "sand")
                        continue;

                    landTiles++;
                    if (mineralOccupied[i]) continue;

                    string biome = biomes.BiomeIds[i];
                    if (floraDensity <= 0.001f) continue;

                    float baseVeg = GetBiomeVegetationBaseline(biome);
                    if (baseVeg <= 0f) continue;

                    // Modulate by precipitation, aridity, and satellite greenness when available.
                    float climateMult = 1f;
                    if (aridity != null)
                        climateMult = Math.Max(0.2f, Math.Min(1.4f, 0.3f + aridity[i] * 0.65f));
                    else if (precipMm != null)
                        climateMult = Math.Max(0.2f, Math.Min(1.4f, 0.25f + precipMm[i] / 140f));

                    if (satelliteRgb != null)
                    {
                        int o = i * 3;
                        var (_, greenness, arid, snow) = ColourLayerDecoders.DecodeSatellitePixel(
                            satelliteRgb[o], satelliteRgb[o + 1], satelliteRgb[o + 2]);
                        float satMult = snow > 0.5f ? 0.1f : Math.Max(0.15f, Math.Min(1.35f, 0.35f + greenness * 0.9f - arid * 0.4f));
                        climateMult = 0.5f * climateMult + 0.5f * satMult;
                    }

                    // Keep a slight riparian lushness bonus along riverbanks.
                    if (terrain.Rivers != null && terrain.Rivers.IsBank[i])
                        climateMult = Math.Min(1.5f, climateMult + 0.25f);

                    float vegChance = Math.Min(0.65f, baseVeg * climateMult * floraDensity * 0.55f);
                    float roll = BiomeClassifier.Hash01(x, y, settings.Seed + 31337);
                    if (roll < vegChance)
                    {
                        FloraKind kind = PickFloraKind(biome, x, y, settings.Seed);
                        byte variant = (byte)(Math.Floor(BiomeClassifier.Hash01(x, y, settings.Seed + 4242) * 4f));
                        flora.Add(new FloraPlacement(x, y, kind, biome, variant));
                    }
                }
            }

            if (settings.SpawnWildlife && wildlifeDensity > 0.001f && landTiles > 0)
            {
                int targetCount = (int)Math.Min(AbsoluteWildlifeCap, Math.Max(12, landTiles / 220.0 * wildlifeDensity * 2.0));
                int placed = 0;

                // Deterministic stride sampling across land tiles to distribute animals evenly.
                int stride = Math.Max(1, total / Math.Max(1, targetCount * 3));
                int start = Math.Abs(settings.Seed) % Math.Max(1, total);

                for (int step = 0; step < total && placed < targetCount; step++)
                {
                    int i = (start + step * stride) % total;
                    string baseTile = terrain.BaseTiles[i];
                    if (baseTile != "soil_low" && baseTile != "soil_high" && baseTile != "sand")
                        continue;

                    string biome = biomes.BiomeIds[i];
                    string? animal = PickNativeAnimal(biome, i, settings.Seed);
                    if (animal == null) continue;

                    int x = i % w;
                    int y = i / w;
                    wildlife.Add(new WildlifePlacement(x, y, animal, biome));
                    placed++;
                }
            }

            return (flora, wildlife);
        }

        private static float GetBiomeVegetationBaseline(string biome) => biome switch
        {
            "jungle" => 0.95f,
            "grass" => 0.55f,
            "birch" => 0.65f,
            "mapple" => 0.65f,
            "swamp" => 0.55f,
            "flower" => 0.60f,
            "clover" => 0.60f,
            "savanna" => 0.28f,
            "rocklands" => 0.16f,
            "permafrost" => 0.12f,
            "sand" => 0.04f,
            "desert" => 0.08f,
            "infernal" => 0.10f,
            "crystal" => 0.22f,
            _ => 0f
        };

        private static FloraKind PickFloraKind(string biome, int x, int y, int seed)
        {
            float r = BiomeClassifier.Hash01(x, y, seed + 8887);
            return biome switch
            {
                "sand" or "desert" => FloraKind.Cactus,
                "flower" or "clover" => r < 0.45f ? FloraKind.Flower : FloraKind.Tree,
                "swamp" => r < 0.35f ? FloraKind.Bush : r < 0.55f ? FloraKind.Mushroom : FloraKind.Tree,
                "savanna" => r < 0.55f ? FloraKind.Bush : FloraKind.Tree,
                "rocklands" => r < 0.7f ? FloraKind.Bush : FloraKind.Tree,
                _ => r < 0.78f ? FloraKind.Tree : FloraKind.Bush
            };
        }

        private static string? PickNativeAnimal(string biome, int index, int seed)
        {
            string[] pool = biome switch
            {
                "jungle" => new[] { "monkey", "frog", "snake" },
                "savanna" => new[] { "rhino", "buffalo", "hyena" },
                "sand" => new[] { "scorpion", "snake", "crab" },
                "desert" => new[] { "scorpion", "snake", "cat" },
                "permafrost" => new[] { "penguin", "wolf", "bear" },
                "swamp" => new[] { "frog", "turtle", "snake" },
                "birch" or "mapple" => new[] { "rabbit", "fox", "wolf", "sheep" },
                "rocklands" => new[] { "wolf", "sheep", "bear" },
                "grass" or "flower" or "clover" => new[] { "sheep", "rabbit", "cow", "chicken" },
                _ => Array.Empty<string>()
            };

            if (pool.Length == 0) return null;
            int idx = (int)(BiomeClassifier.Hash01(index, 17, seed + 555) * pool.Length);
            if (idx >= pool.Length) idx = pool.Length - 1;
            return pool[idx];
        }
    }
}
