using System;
using System.Collections.Generic;
using WorldOrogenCore.Output;

namespace WorldOrogenCore.Processing
{
    /// <summary>
    /// Deterministically plans trees, riverbank berry bushes, cacti, flowers, and capped biome-native wildlife
    /// ready for WorldBox 0.51.2 simulation via native post-load placement.
    /// Pre-checks WorldBox's BuildingFundament(1,1,1,0) footprint and reserves 1-tile canopy spacing so
    /// placed forests and fertile riparian berry bushes succeed cleanly without crowding.
    /// </summary>
    public static class FloraFaunaPlanner
    {
        public const int AbsoluteFloraCap = 60000;
        public const int AbsoluteWildlifeCap = 850;

        // Verified against WorldBox 0.51.2 BuildingLibrary.cs fruit_bush.biome_tags_growth
        private static readonly HashSet<string> BerryBushBiomes = new HashSet<string>(StringComparer.Ordinal)
        {
            "grass", "jungle", "savanna", "birch", "maple", "flower",
            "clover", "enchanted", "mushroom", "lemon", "garlic"
        };

        public static (List<FloraPlacement> Flora, List<WildlifePlacement> Wildlife) Plan(
            TerrainGrid terrain,
            BiomeGrid biomes,
            float[]? precipMm,
            float[]? aridity,
            byte[]? satelliteRgb,
            IReadOnlyList<MineralPlacement> minerals,
            ImportSettings settings,
            float[]? woodCover = null,
            IReadOnlyList<VolcanicFeaturePlacement>? volcanicFeatures = null)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;

            var blocked = new bool[total];
            foreach (var m in minerals)
                blocked[m.Y * w + m.X] = true;

            if (volcanicFeatures != null)
            {
                const int volcanicClearRadius = 3;
                for (int v = 0; v < volcanicFeatures.Count; v++)
                {
                    var vf = volcanicFeatures[v];
                    for (int dy = -volcanicClearRadius; dy <= volcanicClearRadius; dy++)
                    {
                        int ny = vf.Y + dy;
                        if (ny < 0 || ny >= h) continue;
                        for (int dx = -volcanicClearRadius; dx <= volcanicClearRadius; dx++)
                        {
                            int nx = vf.X + dx;
                            if (nx < 0 || nx >= w) continue;
                            if (dx * dx + dy * dy <= volcanicClearRadius * volcanicClearRadius)
                                blocked[ny * w + nx] = true;
                        }
                    }
                }
            }

            var flora = new List<FloraPlacement>();
            var wildlife = new List<WildlifePlacement>();
            float floraDensity = Math.Max(0f, Math.Min(1f, settings.FloraDensity));
            float wildlifeDensity = Math.Max(0f, Math.Min(1f, settings.WildlifeDensity));

            // Pre-count habitable land tiles so ultra-large maps stay uniformly populated under AbsoluteFloraCap.
            int landTiles = 0;
            for (int i = 0; i < total; i++)
            {
                string baseTile = terrain.BaseTiles[i];
                if (baseTile == "soil_low" || baseTile == "soil_high" || baseTile == "sand")
                    landTiles++;
            }

            float landScaleFactor = landTiles > 250000
                ? Math.Min(1f, (250000f / landTiles) * 1.45f)
                : 1f;

            if (floraDensity > 0.001f && landTiles > 0)
            {
                var canopyOccupied = new bool[total];

                // Pass 1: Prioritize fertile riverbank berry bushes (fruit_bush) along river meadows.
                bool[]? isFertileRiparian = null;
                if (terrain.Rivers != null && settings.RiverBankStyle == RiverBankStyle.FertileSoil)
                {
                    isFertileRiparian = BuildFertileRiparianMask(terrain, w, h);
                    for (int y = 0; y < h; y++)
                    {
                        int rowOff = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int i = rowOff + x;
                            if (!isFertileRiparian[i] || blocked[i] || canopyOccupied[i]) continue;

                            string biome = biomes.BiomeIds[i];
                            if (!BerryBushBiomes.Contains(biome)) continue;

                            float roll = BiomeClassifier.Hash01(x, y, settings.Seed + 27193);
                            if (CanFitFloraFootprint1110(terrain, biomes, blocked, x, y, biome, requireSameBiome: false, BerryBushBiomes))
                            {
                                float bankChance = Math.Min(0.75f, (0.45f + 0.35f * floraDensity) * landScaleFactor);
                                if (roll < bankChance)
                                {
                                    float kindRoll = BiomeClassifier.Hash01(x, y, settings.Seed + 14503);
                                    byte variant = (byte)(Math.Floor(BiomeClassifier.Hash01(x, y, settings.Seed + 4242) * 4f));
                                    if (kindRoll < 0.78f)
                                    {
                                        flora.Add(new FloraPlacement(x, y, FloraKind.Bush, biome, variant));
                                        MarkCanopy(canopyOccupied, w, h, x, y);
                                    }
                                    else if (kindRoll < 0.90f &&
                                             (woodCover == null || woodCover[i] >= 0.15f) &&
                                             CanFitFloraFootprint1110(terrain, biomes, blocked, x, y, biome, requireSameBiome: true, null))
                                    {
                                        flora.Add(new FloraPlacement(x, y, FloraKind.Tree, biome, variant));
                                        MarkCanopy(canopyOccupied, w, h, x, y);
                                    }
                                    else
                                    {
                                        flora.Add(new FloraPlacement(x, y, FloraKind.Flower, biome, variant));
                                    }
                                }
                            }
                            else if (terrain.Rivers.IsBank[i])
                            {
                                // Waterline tiles where 3x2 fruit_bush cannot fit still receive delicate 1x1 flora.
                                float flowerChance = 0.22f * floraDensity * landScaleFactor;
                                if (roll < flowerChance)
                                {
                                    byte variant = (byte)(Math.Floor(BiomeClassifier.Hash01(x, y, settings.Seed + 4242) * 4f));
                                    flora.Add(new FloraPlacement(x, y, FloraKind.Flower, biome, variant));
                                }
                            }
                        }
                    }
                }

                // Pass 2: Forests, groves, and general biome flora with organic grove modulation.
                for (int y = 0; y < h; y++)
                {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int i = rowOff + x;
                        string baseTile = terrain.BaseTiles[i];
                        if (baseTile != "soil_low" && baseTile != "soil_high" && baseTile != "sand")
                            continue;

                        if (blocked[i]) continue;
                        if (isFertileRiparian != null && isFertileRiparian[i]) continue;

                        string biome = biomes.BiomeIds[i];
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

                        if (terrain.Rivers != null && terrain.Rivers.IsBank[i])
                            climateMult = Math.Min(1.5f, climateMult + 0.25f);

                        float groveNoise = 0.65f + 0.70f * BiomeClassifier.DeterministicNoise01(x, y, settings.Seed + 5151);

                        float vegChance;
                        bool allowTrees = true;
                        float woodVal = -1f;
                        if (woodCover != null)
                        {
                            woodVal = Math.Max(0f, Math.Min(1f, woodCover[i]));
                            if (woodVal >= 0.08f)
                            {
                                float woodMult = 0.50f + 1.35f * woodVal;
                                float blendedMult = woodMult * (0.75f + 0.25f * climateMult);
                                float woodBase = Math.Max(baseVeg, 0.50f);
                                vegChance = Math.Min(0.72f, woodBase * blendedMult * groveNoise * floraDensity * 0.68f) * landScaleFactor;
                            }
                            else
                            {
                                // Treeless according to World Orogen wood deposit map: keep only sparse low flora.
                                allowTrees = false;
                                vegChance = Math.Min(0.65f, baseVeg * climateMult * floraDensity * 0.55f) * 0.24f * landScaleFactor;
                            }
                        }
                        else
                        {
                            vegChance = Math.Min(0.72f, baseVeg * climateMult * groveNoise * floraDensity * 0.72f) * landScaleFactor;
                        }

                        float roll = BiomeClassifier.Hash01(x, y, settings.Seed + 31337);
                        if (roll >= vegChance) continue;

                        FloraKind kind = PickFloraKind(biome, x, y, settings.Seed, allowTrees, woodVal);
                        byte variant = (byte)(Math.Floor(BiomeClassifier.Hash01(x, y, settings.Seed + 4242) * 4f));

                        if (kind == FloraKind.Tree)
                        {
                            if (!canopyOccupied[i] && CanFitFloraFootprint1110(terrain, biomes, blocked, x, y, biome, requireSameBiome: true, null))
                            {
                                flora.Add(new FloraPlacement(x, y, FloraKind.Tree, biome, variant));
                                MarkCanopy(canopyOccupied, w, h, x, y);
                            }
                            else if (BiomeClassifier.Hash01(x, y, settings.Seed + 1907) < 0.30f)
                            {
                                FloraKind small = (biome == "mushroom" || biome == "swamp") ? FloraKind.Mushroom : FloraKind.Flower;
                                flora.Add(new FloraPlacement(x, y, small, biome, variant));
                            }
                        }
                        else if (kind == FloraKind.Bush)
                        {
                            if (!canopyOccupied[i] && BerryBushBiomes.Contains(biome) &&
                                CanFitFloraFootprint1110(terrain, biomes, blocked, x, y, biome, requireSameBiome: false, BerryBushBiomes))
                            {
                                flora.Add(new FloraPlacement(x, y, FloraKind.Bush, biome, variant));
                                MarkCanopy(canopyOccupied, w, h, x, y);
                            }
                            else if (BiomeClassifier.Hash01(x, y, settings.Seed + 2089) < 0.35f)
                            {
                                flora.Add(new FloraPlacement(x, y, FloraKind.Flower, biome, variant));
                            }
                        }
                        else if (kind == FloraKind.Cactus)
                        {
                            if (!canopyOccupied[i] && CanFitFloraFootprint1110(terrain, biomes, blocked, x, y, biome, requireSameBiome: true, null, allowSand: true))
                            {
                                flora.Add(new FloraPlacement(x, y, FloraKind.Cactus, biome, variant));
                                MarkCanopy(canopyOccupied, w, h, x, y);
                            }
                        }
                        else
                        {
                            flora.Add(new FloraPlacement(x, y, kind, biome, variant));
                        }
                    }
                }

                // Deterministic uniform thinning if a very lush ultra-large map still exceeds AbsoluteFloraCap.
                if (flora.Count > AbsoluteFloraCap)
                {
                    var thinned = new List<FloraPlacement>(AbsoluteFloraCap);
                    double step = (double)flora.Count / AbsoluteFloraCap;
                    for (int k = 0; k < AbsoluteFloraCap; k++)
                    {
                        int srcIdx = (int)(k * step);
                        if (srcIdx >= flora.Count) srcIdx = flora.Count - 1;
                        thinned.Add(flora[srcIdx]);
                    }
                    flora = thinned;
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

        private static bool[] BuildFertileRiparianMask(TerrainGrid terrain, int w, int h)
        {
            int total = w * h;
            var mask = new bool[total];
            bool[] isBank = terrain.Rivers!.IsBank;

            for (int y = 0; y < h; y++)
            {
                int rowOff = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x;
                    string bt = terrain.BaseTiles[i];
                    if (bt != "soil_low" && bt != "soil_high") continue;

                    if (isBank[i] ||
                        (x > 0 && isBank[i - 1]) ||
                        (x < w - 1 && isBank[i + 1]) ||
                        (y > 0 && isBank[i - w]) ||
                        (y < h - 1 && isBank[i + w]))
                    {
                        mask[i] = true;
                    }
                }
            }

            return mask;
        }

        private static bool CanFitFloraFootprint1110(
            TerrainGrid terrain,
            BiomeGrid biomes,
            bool[] blocked,
            int x,
            int y,
            string expectedBiome,
            bool requireSameBiome,
            HashSet<string>? allowedBiomes,
            bool allowSand = false)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            // WorldBox BuildingFundament(1, 1, 1, 0) in PNG top-down coords: x-1..x+1, y-1..y.
            if (x < 1 || x >= w - 1 || y < 1 || y >= h)
                return false;

            for (int ny = y - 1; ny <= y; ny++)
            {
                int rowOff = ny * w;
                for (int nx = x - 1; nx <= x + 1; nx++)
                {
                    int ni = rowOff + nx;
                    if (blocked[ni]) return false;

                    string bt = terrain.BaseTiles[ni];
                    if (allowSand)
                    {
                        if (bt != "sand" && bt != "soil_low" && bt != "soil_high")
                            return false;
                    }
                    else
                    {
                        if (bt != "soil_low" && bt != "soil_high")
                            return false;
                    }

                    if (requireSameBiome)
                    {
                        if (!string.Equals(biomes.BiomeIds[ni], expectedBiome, StringComparison.Ordinal))
                            return false;
                    }
                    else if (allowedBiomes != null && !allowedBiomes.Contains(biomes.BiomeIds[ni]))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void MarkCanopy(bool[] canopyOccupied, int w, int h, int cx, int cy)
        {
            int y0 = Math.Max(0, cy - 1);
            int y1 = Math.Min(h - 1, cy + 1);
            int x0 = Math.Max(0, cx - 1);
            int x1 = Math.Min(w - 1, cx + 1);
            for (int y = y0; y <= y1; y++)
            {
                int rowOff = y * w;
                for (int x = x0; x <= x1; x++)
                    canopyOccupied[rowOff + x] = true;
            }
        }

        private static float GetBiomeVegetationBaseline(string biome) => biome switch
        {
            "jungle" => 0.95f,
            "grass" => 0.55f,
            "birch" => 0.65f,
            "maple" => 0.65f,
            "swamp" => 0.55f,
            "flower" => 0.60f,
            "clover" => 0.60f,
            "enchanted" => 0.65f,
            "mushroom" => 0.62f,
            "lemon" => 0.50f,
            "celestial" => 0.48f,
            "garlic" => 0.45f,
            "savanna" => 0.28f,
            "rocklands" => 0.16f,
            "permafrost" => 0.12f,
            "sand" => 0.04f,
            "desert" => 0.08f,
            "infernal" => 0.10f,
            "crystal" => 0.22f,
            _ => 0f
        };

        private static FloraKind PickFloraKind(string biome, int x, int y, int seed, bool allowTrees, float woodVal)
        {
            float r = BiomeClassifier.Hash01(x, y, seed + 8887);

            if (!allowTrees)
            {
                return biome switch
                {
                    "sand" or "desert" => FloraKind.Cactus,
                    "flower" or "clover" or "enchanted" or "celestial" => r < 0.72f ? FloraKind.Flower : FloraKind.Bush,
                    "mushroom" => r < 0.70f ? FloraKind.Mushroom : FloraKind.Bush,
                    "swamp" => r < 0.55f ? FloraKind.Mushroom : FloraKind.Bush,
                    _ => r < 0.68f ? FloraKind.Bush : FloraKind.Flower
                };
            }

            // Strong World Orogen wood signal favors forest trees over understory.
            if (woodVal >= 0.25f && biome != "sand" && biome != "desert")
            {
                return r < 0.85f ? FloraKind.Tree : FloraKind.Bush;
            }

            return biome switch
            {
                "sand" or "desert" => FloraKind.Cactus,
                "flower" or "clover" or "enchanted" or "celestial" => r < 0.45f ? FloraKind.Flower : FloraKind.Tree,
                "mushroom" => r < 0.55f ? FloraKind.Mushroom : r < 0.80f ? FloraKind.Bush : FloraKind.Tree,
                "lemon" or "garlic" => r < 0.40f ? FloraKind.Bush : FloraKind.Tree,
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
                "birch" or "maple" => new[] { "rabbit", "fox", "wolf", "sheep" },
                "rocklands" => new[] { "wolf", "sheep", "bear" },
                "enchanted" or "celestial" => new[] { "sheep", "rabbit", "fox", "cat" },
                "mushroom" => new[] { "frog", "rabbit", "cat" },
                "lemon" or "garlic" => new[] { "sheep", "rabbit", "cow", "chicken" },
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
