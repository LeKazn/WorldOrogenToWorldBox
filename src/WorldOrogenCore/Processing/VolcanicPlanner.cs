using System;
using System.Collections.Generic;
using WorldOrogenCore.Output;

namespace WorldOrogenCore.Processing
{
    /// <summary>
    /// Locates volcanically and geothermally active zones from World Orogen rock indices
    /// (andesite/rhyolite, basalt, ophiolite), volcanic stone/obsidian masks, infernal sites,
    /// and steep high-relief mountain ridges (fallback), placing spaced WorldBox volcanoes and geysers.
    /// </summary>
    public static class VolcanicPlanner
    {
        private readonly struct Candidate
        {
            public readonly int X;
            public readonly int Y;
            public readonly float Score;
            public readonly float SortKey;

            public Candidate(int x, int y, float score, float sortKey)
            {
                X = x;
                Y = y;
                Score = score;
                SortKey = sortKey;
            }
        }

        public static List<VolcanicFeaturePlacement> Plan(
            TerrainGrid terrain,
            BiomeGrid biomes,
            byte[]? rockIndices,
            float[]? volcanicMask,
            ImportSettings settings)
        {
            var result = new List<VolcanicFeaturePlacement>();
            if (!settings.SpawnVolcanicFeatures)
                return result;

            int w = terrain.Width;
            int h = terrain.Height;
            if (w < 12 || h < 12)
                return result;

            bool hasVolcanicData = rockIndices != null || volcanicMask != null;
            int volcanoSpacing = Math.Max(28, Math.Min(w, h) / 6);
            int geyserSpacing = Math.Max(22, Math.Min(w, h) / 8);
            const int minVolcanoGeyserDist = 16;

            int chunkCount = settings.WidthChunks * settings.HeightChunks;
            int maxVolcanoes = Math.Min(18, Math.Max(1, chunkCount / 18));
            int maxGeysers = Math.Min(28, Math.Max(2, chunkCount / 12));

            var volcanoCandidates = new List<Candidate>();
            var geyserCandidates = new List<Candidate>();

            // Leave a 4-tile border margin so WorldBox BuildingFundament(2,2,2,0) always fits cleanly.
            for (int y = 4; y < h - 4; y++)
            {
                for (int x = 4; x < w - 4; x++)
                {
                    int i = y * w + x;
                    if (!terrain.IsLand[i]) continue;
                    if (terrain.Rivers != null && terrain.Rivers.WaterKind[i] != RiverTileKind.None) continue;

                    string baseTile = terrain.BaseTiles[i];
                    if (baseTile == "sand") continue;

                    float elev = terrain.ElevationKm[i];
                    float elevAboveSea = elev - (float)settings.SeaLevelOffsetKm;
                    float maxSlope = ComputeMaxNeighborSlope(terrain.ElevationKm, w, h, x, y, elev);

                    float score = 0f;
                    if (rockIndices != null)
                    {
                        byte rock = rockIndices[i];
                        if (rock == 7) score += 0.78f;       // Andesite & rhyolite (subduction arcs)
                        else if (rock == 6) score += 0.56f;  // Basalt (shield / flood volcanism)
                        else if (rock == 13) score += 0.28f; // Ophiolite & mélange (rift / suture)
                    }

                    if (volcanicMask != null && volcanicMask[i] > 0f)
                        score += 0.75f * volcanicMask[i];

                    string biomeId = biomes.BiomeIds[i];
                    if (biomeId == "infernal")
                        score += 0.50f;

                    if (hasVolcanicData)
                    {
                        if (elevAboveSea >= settings.HillsMaxKm * 0.85 && maxSlope >= 0.45f)
                            score += 0.26f;
                    }
                    else
                    {
                        // Relief-only fallback: steep peaks become volcanic centers, steep foothills geothermal.
                        if (elevAboveSea >= settings.MountainsMaxKm * 0.80 && maxSlope >= 0.55f)
                        {
                            float s = 0.62f + Math.Min(0.26f,
                                (maxSlope - 0.55f) * 0.25f +
                                (elevAboveSea - (float)(settings.MountainsMaxKm * 0.80)) * 0.08f);
                            if (s > score) score = s;
                        }
                        else if (elevAboveSea >= settings.SoilHighMaxKm * 0.70 && maxSlope >= 0.40f)
                        {
                            float s = 0.55f + Math.Min(0.17f, (maxSlope - 0.40f) * 0.22f);
                            if (s > score) score = s;
                        }
                    }

                    if (score <= 0.1f) continue;

                    // Volcano candidate check
                    bool volcanoTileOk = baseTile == "mountains" || baseTile == "hills" || baseTile == "soil_high" ||
                                         (baseTile == "summit" && (!biomes.FrozenMask[i] || score >= 0.90f));
                    if (volcanoTileOk && elevAboveSea >= settings.SoilHighMaxKm * 0.80 && score >= 0.72f)
                    {
                        float vScore = Math.Min(1f, score);
                        float tie = BiomeClassifier.Hash01(x, y, settings.Seed + 4111) * 0.04f;
                        volcanoCandidates.Add(new Candidate(x, y, vScore, vScore + tie));
                    }

                    // Geyser candidate check
                    bool geyserTileOk = baseTile == "soil_low" || baseTile == "soil_high" || baseTile == "hills";
                    if (geyserTileOk)
                    {
                        float gScore = score;
                        if (HasNearbyWaterOrRiver(terrain, x, y, 3) ||
                            biomeId == "permafrost" || biomeId == "rocklands" || biomes.FrozenMask[i])
                        {
                            gScore += 0.12f;
                        }

                        if (gScore >= 0.55f)
                        {
                            float clamped = Math.Min(1f, gScore);
                            float tie = BiomeClassifier.Hash01(x, y, settings.Seed + 6133) * 0.04f;
                            geyserCandidates.Add(new Candidate(x, y, clamped, clamped + tie));
                        }
                    }
                }
            }

            volcanoCandidates.Sort((a, b) => b.SortKey.CompareTo(a.SortKey));
            geyserCandidates.Sort((a, b) => b.SortKey.CompareTo(a.SortKey));

            var placedVolcanoes = new List<VolcanicFeaturePlacement>(maxVolcanoes);
            int vDist2 = volcanoSpacing * volcanoSpacing;
            for (int i = 0; i < volcanoCandidates.Count && placedVolcanoes.Count < maxVolcanoes; i++)
            {
                Candidate c = volcanoCandidates[i];
                if (IsTooClose(placedVolcanoes, c.X, c.Y, vDist2)) continue;
                var placement = new VolcanicFeaturePlacement(c.X, c.Y, VolcanicFeatureKind.Volcano, c.Score);
                placedVolcanoes.Add(placement);
                result.Add(placement);
            }

            var placedGeysers = new List<VolcanicFeaturePlacement>(maxGeysers);
            int gDist2 = geyserSpacing * geyserSpacing;
            int vgDist2 = minVolcanoGeyserDist * minVolcanoGeyserDist;
            for (int i = 0; i < geyserCandidates.Count && placedGeysers.Count < maxGeysers; i++)
            {
                Candidate c = geyserCandidates[i];
                if (IsTooClose(placedVolcanoes, c.X, c.Y, vgDist2)) continue;
                if (IsTooClose(placedGeysers, c.X, c.Y, gDist2)) continue;
                var placement = new VolcanicFeaturePlacement(c.X, c.Y, VolcanicFeatureKind.Geyser, c.Score);
                placedGeysers.Add(placement);
                result.Add(placement);
            }

            return result;
        }

        private static float ComputeMaxNeighborSlope(float[] elevKm, int w, int h, int x, int y, float center)
        {
            float maxSlope = 0f;
            if (x > 0) maxSlope = Math.Max(maxSlope, Math.Abs(center - elevKm[y * w + (x - 1)]));
            if (x < w - 1) maxSlope = Math.Max(maxSlope, Math.Abs(center - elevKm[y * w + (x + 1)]));
            if (y > 0) maxSlope = Math.Max(maxSlope, Math.Abs(center - elevKm[(y - 1) * w + x]));
            if (y < h - 1) maxSlope = Math.Max(maxSlope, Math.Abs(center - elevKm[(y + 1) * w + x]));
            return maxSlope;
        }

        private static bool HasNearbyWaterOrRiver(TerrainGrid terrain, int cx, int cy, int radius)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int ny = cy + dy;
                if (ny < 0 || ny >= h) continue;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int nx = cx + dx;
                    if (nx < 0 || nx >= w) continue;
                    int idx = ny * w + nx;
                    if (!terrain.IsLand[idx]) return true;
                    if (terrain.Rivers != null && terrain.Rivers.WaterKind[idx] != RiverTileKind.None) return true;
                }
            }
            return false;
        }

        private static bool IsTooClose(List<VolcanicFeaturePlacement> existing, int x, int y, int minDistSq)
        {
            for (int i = 0; i < existing.Count; i++)
            {
                int dx = existing[i].X - x;
                int dy = existing[i].Y - y;
                if (dx * dx + dy * dy < minDistSq)
                    return true;
            }
            return false;
        }
    }
}
