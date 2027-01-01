using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using WorldOrogenCore.Output;

namespace WorldOrogenCore.Processing
{
    public sealed class DistrictPoint
    {
        public DistrictPoint(string resource, double longitudeDeg, double latitudeDeg, float richness01)
        {
            Resource = resource;
            LongitudeDeg = longitudeDeg;
            LatitudeDeg = latitudeDeg;
            Richness = richness01;
        }

        public string Resource { get; }
        public double LongitudeDeg { get; }
        public double LatitudeDeg { get; }
        public float Richness { get; }
    }

    public sealed class DepositPlanningResult
    {
        public DepositPlanningResult(List<MineralPlacement> placements, float[] gemHotspots)
        {
            Placements = placements;
            GemHotspots = gemHotspots;
        }

        public List<MineralPlacement> Placements { get; }
        public float[] GemHotspots { get; }
    }

    /// <summary>
    /// Plans WorldBox mineral deposits (stone, ore, gold, silver, gems) from World Orogen deposit masks,
    /// districts GeoJSON/CSV, rock indices, combined colour deposit layers, or elevation/slope fallback.
    /// </summary>
    public static class DepositClassifier
    {
        public const int AbsoluteMineralCap = 18000;

        private static readonly Regex GeoFeatureRegex = new Regex(
            @"\{[^{}]*?""coordinates""\s*:\s*\[\s*([−\-+]?\d+(?:\.\d+)?)\s*,\s*([−\-+]?\d+(?:\.\d+)?)\s*\][^{}]*?\}",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private static readonly Regex ResourcePropRegex = new Regex(
            @"""(?:resource|metal|kind|deposit)""\s*:\s*""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex GradePropRegex = new Regex(
            @"""grade""\s*:\s*""([^""]+)""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RichnessPropRegex = new Regex(
            @"""richness""\s*:\s*([0-9.]+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<DistrictPoint> ParseDistrictsGeoJson(string json)
        {
            var points = new List<DistrictPoint>();
            if (string.IsNullOrWhiteSpace(json)) return points;

            // Match each feature block containing geometry coordinates and properties separately by splitting on "Feature".
            string[] chunks = json.Split(new[] { "\"Feature\"" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string chunk in chunks)
            {
                var coordMatch = Regex.Match(chunk, @"""coordinates""\s*:\s*\[\s*([−\-+]?\d+(?:\.\d+)?)\s*,\s*([−\-+]?\d+(?:\.\d+)?)\s*\]", RegexOptions.CultureInvariant);
                if (!coordMatch.Success) continue;

                string lonStr = coordMatch.Groups[1].Value.Replace('\u2212', '-');
                string latStr = coordMatch.Groups[2].Value.Replace('\u2212', '-');
                if (!double.TryParse(lonStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) ||
                    !double.TryParse(latStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                    continue;

                string resource = "iron";
                var resMatch = ResourcePropRegex.Match(chunk);
                if (resMatch.Success) resource = resMatch.Groups[1].Value;

                float richness = 0.7f;
                var richMatch = RichnessPropRegex.Match(chunk);
                if (richMatch.Success && float.TryParse(richMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float rVal))
                {
                    richness = rVal > 1f ? Math.Min(1f, rVal / 255f) : Math.Max(0.1f, rVal);
                }
                else
                {
                    var gradeMatch = GradePropRegex.Match(chunk);
                    if (gradeMatch.Success)
                        richness = GradeToRichness(gradeMatch.Groups[1].Value);
                }

                points.Add(new DistrictPoint(resource, lon, lat, richness));
            }

            // Fallback regex if GeoJSON wasn't split by "Feature"
            if (points.Count == 0)
            {
                foreach (Match m in GeoFeatureRegex.Matches(json))
                {
                    if (double.TryParse(m.Groups[1].Value.Replace('\u2212', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) &&
                        double.TryParse(m.Groups[2].Value.Replace('\u2212', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                    {
                        points.Add(new DistrictPoint("iron", lon, lat, 0.7f));
                    }
                }
            }

            return points;
        }

        public static List<DistrictPoint> ParseDistrictsCsv(string csv)
        {
            var points = new List<DistrictPoint>();
            if (string.IsNullOrWhiteSpace(csv)) return points;

            string[] lines = csv.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Length < 2) return points;

            string[] headers = SplitCsvLine(lines[0]);
            int colRes = FindColumn(headers, "resource", "metal", "kind", "deposit");
            int colGrade = FindColumn(headers, "grade");
            int colRich = FindColumn(headers, "richness");
            int colLat = FindColumn(headers, "latitude", "lat");
            int colLon = FindColumn(headers, "longitude", "lon", "lng");

            if (colLat < 0 || colLon < 0) return points;

            for (int r = 1; r < lines.Length; r++)
            {
                string line = lines[r].Trim();
                if (line.Length == 0) continue;
                string[] cols = SplitCsvLine(line);
                if (colLat >= cols.Length || colLon >= cols.Length) continue;

                if (!double.TryParse(cols[colLon].Replace('\u2212', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) ||
                    !double.TryParse(cols[colLat].Replace('\u2212', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                    continue;

                string res = colRes >= 0 && colRes < cols.Length ? cols[colRes] : "iron";
                float richness = 0.7f;
                if (colRich >= 0 && colRich < cols.Length &&
                    float.TryParse(cols[colRich], NumberStyles.Float, CultureInfo.InvariantCulture, out float rv))
                {
                    richness = rv > 1f ? Math.Min(1f, rv / 255f) : Math.Max(0.1f, rv);
                }
                else if (colGrade >= 0 && colGrade < cols.Length)
                {
                    richness = GradeToRichness(cols[colGrade]);
                }

                points.Add(new DistrictPoint(res, lon, lat, richness));
            }

            return points;
        }

        public static bool IsVolcanicResource(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            string k = key.ToLowerInvariant().Replace('_', '-');
            return k.Contains("obsidian") || k.Contains("stonevolcanic") ||
                   k.Contains("volcanic") || k.Contains("ophiolite");
        }

        public static MineralKind? MapResourceToMineral(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            string k = key.ToLowerInvariant().Replace('_', '-');

            // Explicitly exclude non-WorldBox deposits (including wood, which drives flora instead).
            if (k.Contains("wood") || k.Contains("timber") || k.Contains("salt") ||
                k.Contains("oil") || k.Contains("gas") || k.Contains("bitumen") ||
                k.Contains("peat") || k.Contains("coal") || k.Contains("clay") ||
                k.Contains("arsenic") || k.Contains("flint") || k.Contains("agate"))
                return null;

            // Adamantine (fictional ultra-hard volcanic / mantle metal) — checked before "stone"/"building".
            if (k.Contains("adamantine") || k.Contains("obsidian") || k.Contains("volcanic") ||
                k.Contains("ophiolite"))
                return MineralKind.Adamantine;

            // Mythril (fictional rare silvery / crystalline metal).
            if (k.Contains("mythril") || k.Contains("mithril") || k.Contains("platinum") ||
                k.Contains("chrom") || k.Contains("nickel") || k.Contains("nilaterite") ||
                k.Contains("layered") || k.Contains("magmatic") || k.Contains("diamond") ||
                k.Contains("kimberlite"))
                return MineralKind.Mythril;

            // Gold (real).
            if (k.Contains("gold") || k.Contains("orogenic") || k.Contains("reef") || k.Contains("gossan"))
                return MineralKind.Gold;

            // Silver (real) — check lead-silver before lead/ore.
            if (k.Contains("leadsilver") || k.Contains("lead-silver") ||
                k.Contains("silver") || k.Contains("sedex") || k.Contains("epithermal"))
                return MineralKind.Silver;

            // Ore / common metals (real).
            if (k.Contains("iron") || k.Contains("copper") || k.Contains("tin") ||
                k.Contains("lead-zinc") || k.Contains("leadzinc") || k.Contains("lead") ||
                k.Contains("zinc") || k.Contains("aluminium") || k.Contains("bauxite") ||
                k.Contains("vms") || k.Contains("skarn") || k.Contains("porphyry") ||
                k.Contains("iocg") || k.Contains("mvt") || k.Contains("bif") ||
                k.Contains("supergene"))
                return MineralKind.Ore;

            // Building stone (real) — clay and volcanic already handled above.
            if (k.Contains("stone") || k.Contains("limestone") || k.Contains("sandstone") ||
                k.Contains("granite") || k.Contains("marble") || k.Contains("slate") ||
                k.Contains("building"))
                return MineralKind.Stone;

            return null;
        }

        public static float[]? BuildGemHotspots(int total, IReadOnlyDictionary<MineralKind, float[]>? masks)
        {
            if (masks == null || !masks.TryGetValue(MineralKind.Mythril, out float[]? mythrilMask))
                return null;

            bool anyPositive = false;
            int len = Math.Min(total, mythrilMask.Length);
            for (int i = 0; i < len; i++)
            {
                if (mythrilMask[i] > 0f)
                {
                    anyPositive = true;
                    break;
                }
            }

            if (!anyPositive) return null;

            var hotspots = new float[total];
            Array.Copy(mythrilMask, hotspots, len);
            return hotspots;
        }

        public static DepositPlanningResult Plan(
            TerrainGrid terrain,
            BiomeGrid biomes,
            Dictionary<MineralKind, float[]>? depositMasks,
            IReadOnlyList<DistrictPoint>? districts,
            byte[]? rockIndices,
            ImportSettings settings)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;
            var placements = new List<MineralPlacement>();

            // Build combined richness arrays for the 6 spawnable WorldBox minerals.
            var scores = new Dictionary<MineralKind, float[]>
            {
                [MineralKind.Stone] = new float[total],
                [MineralKind.Ore] = new float[total],
                [MineralKind.Gold] = new float[total],
                [MineralKind.Silver] = new float[total],
                [MineralKind.Mythril] = new float[total],
                [MineralKind.Adamantine] = new float[total],
            };

            bool hasAnyMask = depositMasks != null && depositMasks.Count > 0;
            bool hasStoneMask = depositMasks != null && depositMasks.ContainsKey(MineralKind.Stone);
            if (depositMasks != null)
            {
                foreach (var kv in depositMasks)
                {
                    if (!scores.TryGetValue(kv.Key, out float[]? dst)) continue;
                    var src = kv.Value;
                    for (int i = 0; i < total; i++)
                        if (src[i] > dst[i]) dst[i] = src[i];
                }
            }

            // Stamp districts GeoJSON/CSV points onto score fields (taking longitude wrap & crop into account).
            bool hasDistricts = districts != null && districts.Count > 0;
            if (hasDistricts)
            {
                double cropSpanU = settings.CropMaxU - settings.CropMinU;
                double cropSpanV = settings.CropMaxV - settings.CropMinV;
                double lonShift = settings.CenterLongitudeDeg / 360.0;

                foreach (var d in districts!)
                {
                    MineralKind? kind = MapResourceToMineral(d.Resource);
                    if (!kind.HasValue) continue;

                    double uOrig = (d.LongitudeDeg + 180.0) / 360.0;
                    double vOrig = (90.0 - d.LatitudeDeg) / 180.0;
                    double shiftedU = Wrap01(uOrig - lonShift);

                    if (shiftedU < settings.CropMinU || shiftedU > settings.CropMaxU ||
                        vOrig < settings.CropMinV || vOrig > settings.CropMaxV)
                        continue;

                    int cx = Math.Min(w - 1, Math.Max(0, (int)((shiftedU - settings.CropMinU) / cropSpanU * w)));
                    int cy = Math.Min(h - 1, Math.Max(0, (int)((vOrig - settings.CropMinV) / cropSpanV * h)));
                    int radius = d.Richness >= 0.8f ? 3 : d.Richness >= 0.5f ? 2 : 1;

                    var field = scores[kind.Value];
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < 0 || ny >= h) continue;
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int nx = cx + dx;
                            if (nx < 0 || nx >= w) continue;
                            float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                            if (dist > radius + 0.1f) continue;
                            float falloff = 1f - dist / (radius + 1f);
                            float val = d.Richness * falloff;
                            int idx = ny * w + nx;
                            if (val > field[idx]) field[idx] = val;
                        }
                    }
                }
            }

            // Use rock types to enrich stone/ore/gold/adamantine/mythril when present.
            if (rockIndices != null)
            {
                for (int i = 0; i < total; i++)
                {
                    byte rock = rockIndices[i];
                    if (rock == 0) continue;
                    string bt = terrain.BaseTiles[i];

                    // Granite(8), Limestone(4), Sandstone(2), Slate(9), Gneiss(10), Shield(11) -> strong building stone baseline
                    if (rock == 8 || rock == 4 || rock == 2 || rock == 9 || rock == 10 || rock == 11)
                    {
                        float stBias = 0.58f;
                        if (bt == "hills") stBias += 0.18f;
                        else if (bt == "soil_high") stBias += 0.08f;
                        scores[MineralKind.Stone][i] = Math.Max(scores[MineralKind.Stone][i], Math.Min(1f, stBias));
                    }

                    // Basalt(6), Andesite(7), Greenstone(12), Ophiolite(13) -> metallic ore & gold bias
                    if (rock == 6 || rock == 7 || rock == 12 || rock == 13)
                    {
                        scores[MineralKind.Ore][i] = Math.Max(scores[MineralKind.Ore][i], hasAnyMask ? 0.25f : 0.55f);
                        if (rock == 12 || rock == 7)
                            scores[MineralKind.Gold][i] = Math.Max(scores[MineralKind.Gold][i], hasAnyMask ? 0.15f : 0.35f);
                    }

                    // Basalt(6), Andesite(7), Ophiolite(13) -> rare adamantine bias (higher in uplands)
                    if (rock == 6 || rock == 7 || rock == 13)
                    {
                        float adamBias = hasAnyMask ? 0.14f : 0.34f;
                        float elev = terrain.ElevationKm[i] - (float)settings.SeaLevelOffsetKm;
                        if (elev >= settings.HillsMaxKm * 0.75) adamBias = Math.Min(1f, adamBias + 0.18f);
                        scores[MineralKind.Adamantine][i] = Math.Max(scores[MineralKind.Adamantine][i], adamBias);
                    }

                    // Gneiss(10), Shield(11), Greenstone(12) -> rare mythril bias
                    if (rock == 10 || rock == 11 || rock == 12)
                    {
                        float mythBias = hasAnyMask ? 0.14f : 0.34f;
                        scores[MineralKind.Mythril][i] = Math.Max(scores[MineralKind.Mythril][i], mythBias);
                    }
                }
            }

            // Guarantee natural stone outcrops even when metal deposit masks exist without explicit stone masks.
            if (!hasStoneMask)
            {
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        string bt = terrain.BaseTiles[i];
                        if (!IsValidMineralTile(bt)) continue;

                        float naturalStone = 0f;
                        if (bt == "hills") naturalStone = 0.78f;
                        else if (bt == "soil_high") naturalStone = 0.56f;
                        else if (bt == "soil_low")
                        {
                            float n = BiomeClassifier.Hash01(x, y, settings.Seed + 3701);
                            if (n > 0.72f)
                                naturalStone = 0.38f + (n - 0.72f) * 0.50f;
                        }

                        if (biomes.BiomeIds[i] == "rocklands")
                            naturalStone = Math.Max(naturalStone, 0.72f);

                        if (naturalStone > scores[MineralKind.Stone][i])
                            scores[MineralKind.Stone][i] = naturalStone;
                    }
                }
            }

            // Subtle biome affinity boost for fictional WorldBox metals.
            for (int i = 0; i < total; i++)
            {
                string bid = biomes.BiomeIds[i];
                if (bid == "infernal")
                    scores[MineralKind.Adamantine][i] = Math.Min(1f, scores[MineralKind.Adamantine][i] + 0.25f);
                else if (bid == "crystal" || bid == "enchanted" || bid == "celestial")
                    scores[MineralKind.Mythril][i] = Math.Min(1f, scores[MineralKind.Mythril][i] + 0.25f);
            }

            // Relief fallback when no geology layers at all exist.
            if (!hasAnyMask && !hasDistricts && rockIndices == null)
            {
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        float elev = terrain.ElevationKm[i] - (float)settings.SeaLevelOffsetKm;
                        float n = BiomeClassifier.Hash01(x, y, settings.Seed + 901);

                        if (elev >= settings.SoilHighMaxKm * 0.7 && elev < settings.MountainsMaxKm)
                        {
                            scores[MineralKind.Stone][i] = Math.Max(scores[MineralKind.Stone][i], 0.45f + n * 0.35f);
                            if (elev >= settings.SoilHighMaxKm * 0.95)
                                scores[MineralKind.Ore][i] = 0.35f + n * 0.45f;
                        }
                        if (elev >= settings.HillsMaxKm * 0.85 && n > 0.78f)
                            scores[MineralKind.Gold][i] = 0.4f + (n - 0.78f) * 2.5f;
                        if (elev >= settings.HillsMaxKm * 0.9 && n < 0.15f)
                            scores[MineralKind.Silver][i] = 0.4f + (0.15f - n) * 3f;
                        if (elev >= settings.HillsMaxKm && n > 0.92f)
                            scores[MineralKind.Mythril][i] = 0.75f;
                        if (elev >= settings.HillsMaxKm * 0.95 && n < 0.08f)
                            scores[MineralKind.Adamantine][i] = 0.75f;
                    }
                }
            }

            float density = Math.Max(0f, Math.Min(1f, settings.MineralDensity));
            if (density <= 0.001f)
                return new DepositPlanningResult(placements, scores[MineralKind.Mythril]);

            int habitableLandTiles = 0;
            for (int i = 0; i < total; i++)
            {
                if (IsValidMineralTile(terrain.BaseTiles[i]))
                    habitableLandTiles++;
            }

            int targetMaxMinerals = Math.Min(
                AbsoluteMineralCap,
                Math.Max(24, (int)(habitableLandTiles / 110.0 * (0.45 + density * 1.1))));

            // Keep realistic spacing so minerals never choke out forests.
            int baseSpacing = Math.Max(5, (int)Math.Round(11 - density * 6)); // 8 at default 0.5
            if (total > 4000000) baseSpacing += 2;
            else if (total > 1500000) baseSpacing += 1;

            var occupied = new bool[total];
            float threshold = 0.58f - density * 0.30f; // 0.58 sparse .. 0.28 dense

            // Stage A: Rare veins first (rarest priority, stricter thresholds, wider spacing).
            MineralKind[] rareOrder = { MineralKind.Adamantine, MineralKind.Mythril, MineralKind.Gold, MineralKind.Silver };
            int rareSpacing = baseSpacing + 3;

            foreach (MineralKind kind in rareOrder)
            {
                float[] field = scores[kind];
                float kindThresh = (kind == MineralKind.Adamantine || kind == MineralKind.Mythril)
                    ? Math.Max(0.56f, threshold + 0.20f)
                    : Math.Max(0.48f, threshold + 0.12f);

                for (int y = 0; y < h && placements.Count < targetMaxMinerals; y++)
                {
                    for (int x = 0; x < w && placements.Count < targetMaxMinerals; x++)
                    {
                        int i = y * w + x;
                        string baseTile = terrain.BaseTiles[i];
                        if (!IsValidMineralTile(baseTile)) continue;
                        if (IsFertileRiverBank(terrain, i, settings)) continue;
                        if (field[i] < kindThresh) continue;
                        if (!CanFitFootprint1110(terrain, x, y)) continue;

                        float terrainMult = GetRareTerrainMultiplier(baseTile);
                        float roll = BiomeClassifier.Hash01(x, y, settings.Seed + ((int)kind + 1) * 7919);
                        float placeChance = (0.09f + density * 0.28f * field[i]) * terrainMult;
                        if (kind == MineralKind.Adamantine || kind == MineralKind.Mythril) placeChance *= 0.50f;
                        else placeChance *= 0.72f;

                        if (roll > placeChance) continue;
                        if (IsTooClose(occupied, w, h, x, y, rareSpacing)) continue;

                        occupied[i] = true;
                        placements.Add(new MineralPlacement(x, y, kind, field[i]));
                    }
                }
            }

            // Stage B: Competitive Stone vs Ore selection so Ore never floods the world or starves Stone.
            float[] stoneField = scores[MineralKind.Stone];
            float[] oreField = scores[MineralKind.Ore];
            float stoneThresh = Math.Max(0.32f, threshold - 0.05f);
            float oreThresh = Math.Max(0.48f, threshold + 0.12f);
            int stonePlaced = 0;
            int orePlaced = 0;

            for (int y = 0; y < h && placements.Count < targetMaxMinerals; y++)
            {
                for (int x = 0; x < w && placements.Count < targetMaxMinerals; x++)
                {
                    int i = y * w + x;
                    string baseTile = terrain.BaseTiles[i];
                    if (!IsValidMineralTile(baseTile)) continue;
                    if (IsFertileRiverBank(terrain, i, settings)) continue;

                    float stoneScore = stoneField[i];
                    float oreScore = oreField[i];
                    bool stoneOk = stoneScore >= stoneThresh;
                    bool oreOk = oreScore >= oreThresh;
                    if (!stoneOk && !oreOk) continue;

                    float tieRoll = BiomeClassifier.Hash01(x, y, settings.Seed + 12347);
                    MineralKind chosen;
                    float chosenScore;
                    if (stoneOk && oreOk)
                    {
                        if (oreScore > stoneScore + 0.14f || (Math.Abs(oreScore - stoneScore) <= 0.14f && tieRoll > 0.58f))
                        {
                            chosen = MineralKind.Ore;
                            chosenScore = oreScore;
                        }
                        else
                        {
                            chosen = MineralKind.Stone;
                            chosenScore = stoneScore;
                        }
                    }
                    else if (oreOk)
                    {
                        chosen = MineralKind.Ore;
                        chosenScore = oreScore;
                    }
                    else
                    {
                        chosen = MineralKind.Stone;
                        chosenScore = stoneScore;
                    }

                    // Keep Stone healthy and prevent Ore from dominating total common minerals.
                    if (chosen == MineralKind.Ore && (stonePlaced + orePlaced >= 12) && orePlaced >= Math.Max(4, (int)(stonePlaced * 0.90) + 6))
                    {
                        if (!stoneOk) continue;
                        chosen = MineralKind.Stone;
                        chosenScore = stoneScore;
                    }

                    float terrainMult = GetCommonTerrainMultiplier(baseTile);
                    float roll = BiomeClassifier.Hash01(x, y, settings.Seed + ((int)chosen + 1) * 7919);
                    float placeChance = (0.08f + density * 0.24f * chosenScore) * terrainMult;
                    if (roll > placeChance) continue;

                    if (!CanFitFootprint1110(terrain, x, y)) continue;
                    int localSpacing = (baseTile == "hills" || baseTile == "soil_high")
                        ? Math.Max(4, baseSpacing - 2)
                        : baseSpacing + 2;
                    if (IsTooClose(occupied, w, h, x, y, localSpacing)) continue;

                    occupied[i] = true;
                    placements.Add(new MineralPlacement(x, y, chosen, chosenScore));
                    if (chosen == MineralKind.Stone) stonePlaced++;
                    else orePlaced++;
                }
            }

            if (placements.Count > targetMaxMinerals)
            {
                var rare = new List<MineralPlacement>();
                var common = new List<MineralPlacement>();
                for (int i = 0; i < placements.Count; i++)
                {
                    var p = placements[i];
                    if (p.Kind == MineralKind.Adamantine || p.Kind == MineralKind.Mythril ||
                        p.Kind == MineralKind.Gold || p.Kind == MineralKind.Silver)
                        rare.Add(p);
                    else
                        common.Add(p);
                }

                var capped = new List<MineralPlacement>(targetMaxMinerals);
                if (rare.Count >= targetMaxMinerals)
                {
                    double step = (double)rare.Count / targetMaxMinerals;
                    for (int k = 0; k < targetMaxMinerals; k++)
                        capped.Add(rare[Math.Min(rare.Count - 1, (int)(k * step))]);
                }
                else
                {
                    capped.AddRange(rare);
                    int remaining = targetMaxMinerals - rare.Count;
                    if (common.Count <= remaining)
                    {
                        capped.AddRange(common);
                    }
                    else
                    {
                        double step = (double)common.Count / remaining;
                        for (int k = 0; k < remaining; k++)
                            capped.Add(common[Math.Min(common.Count - 1, (int)(k * step))]);
                    }
                }
                placements = capped;
            }

            return new DepositPlanningResult(placements, scores[MineralKind.Mythril]);
        }

        private static bool IsFertileRiverBank(TerrainGrid terrain, int index, ImportSettings settings)
            => terrain.Rivers != null && terrain.Rivers.IsBank[index] && settings.RiverBankStyle == RiverBankStyle.FertileSoil;

        private static float GetCommonTerrainMultiplier(string baseTile) => baseTile switch
        {
            "hills" => 1.35f,
            "soil_high" => 0.90f,
            "soil_low" => 0.30f,
            _ => 0.25f
        };

        private static float GetRareTerrainMultiplier(string baseTile) => baseTile switch
        {
            "hills" => 1.35f,
            "soil_high" => 0.95f,
            "soil_low" => 0.45f,
            _ => 0.35f
        };

        private static bool CanFitFootprint1110(TerrainGrid terrain, int x, int y)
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
                    if (!IsValidMineralTile(terrain.BaseTiles[rowOff + nx]))
                        return false;
                }
            }
            return true;
        }

        private static bool IsValidMineralTile(string baseTile)
            => baseTile == "soil_low" || baseTile == "soil_high" || baseTile == "hills" || baseTile == "sand";

        private static bool IsTooClose(bool[] occupied, int w, int h, int cx, int cy, int minDist)
        {
            int r2 = minDist * minDist;
            for (int dy = -minDist; dy <= minDist; dy++)
            {
                int ny = cy + dy;
                if (ny < 0 || ny >= h) continue;
                for (int dx = -minDist; dx <= minDist; dx++)
                {
                    if (dx * dx + dy * dy >= r2) continue;
                    int nx = cx + dx;
                    if (nx < 0 || nx >= w) continue;
                    if (occupied[ny * w + nx]) return true;
                }
            }
            return false;
        }

        private static double Wrap01(double value)
        {
            double m = value % 1.0;
            return m < 0.0 ? m + 1.0 : m;
        }

        private static float GradeToRichness(string grade)
        {
            string g = grade.ToLowerInvariant();
            if (g.Contains("rich") || g.Contains("major") || g.Contains("world")) return 0.92f;
            if (g.Contains("mod")) return 0.65f;
            return 0.4f;
        }

        private static int FindColumn(string[] headers, params string[] names)
        {
            for (int i = 0; i < headers.Length; i++)
            {
                string h = headers[i].Trim().Trim('"').ToLowerInvariant();
                foreach (string n in names)
                {
                    if (h == n) return i;
                }
            }
            return -1;
        }

        private static string[] SplitCsvLine(string line)
        {
            var fields = new List<string>();
            bool inQuotes = false;
            int start = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') inQuotes = !inQuotes;
                else if (c == ',' && !inQuotes)
                {
                    fields.Add(line.Substring(start, i - start).Trim().Trim('"'));
                    start = i + 1;
                }
            }
            fields.Add(line.Substring(start).Trim().Trim('"'));
            return fields.ToArray();
        }
    }
}
