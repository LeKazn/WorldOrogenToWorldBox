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

        public static MineralKind? MapResourceToMineral(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            string k = key.ToLowerInvariant().Replace('_', '-');

            if (k.Contains("diamond") || k.Contains("ruby") || k.Contains("sapphire") ||
                k.Contains("emerald") || k.Contains("gem") || k.Contains("opal") ||
                k.Contains("turquoise") || k.Contains("lapis") || k.Contains("amethyst") ||
                k.Contains("jade") || k.Contains("garnet") || k.Contains("pegmatite") ||
                k.Contains("aquamarine") || k.Contains("topaz"))
                return MineralKind.Gems;

            if (k.Contains("gold") || k.Contains("orogenic") || k.Contains("reef") || k.Contains("gossan"))
                return MineralKind.Gold;

            if (k.Contains("silver") || k.Contains("platinum") || k.Contains("chrom"))
                return MineralKind.Silver;

            if (k.Contains("iron") || k.Contains("copper") || k.Contains("tin") ||
                k.Contains("lead") || k.Contains("zinc") || k.Contains("coal") ||
                k.Contains("nickel") || k.Contains("aluminium") || k.Contains("bauxite") ||
                k.Contains("vms") || k.Contains("skarn") || k.Contains("porphyry") ||
                k.Contains("iocg") || k.Contains("sedex") || k.Contains("mvt"))
                return MineralKind.Ore;

            if (k.Contains("stone") || k.Contains("limestone") || k.Contains("sandstone") ||
                k.Contains("granite") || k.Contains("marble") || k.Contains("slate") ||
                k.Contains("basalt") || k.Contains("clay") || k.Contains("building"))
                return MineralKind.Stone;

            return null;
        }

        public static float[] BuildGemHotspots(int total, IReadOnlyDictionary<MineralKind, float[]>? masks)
        {
            var gems = new float[total];
            if (masks != null && masks.TryGetValue(MineralKind.Gems, out float[]? gemMask))
            {
                Array.Copy(gemMask, gems, Math.Min(total, gemMask.Length));
            }
            return gems;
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

            // Build combined richness arrays per mineral kind.
            var scores = new Dictionary<MineralKind, float[]>
            {
                [MineralKind.Stone] = new float[total],
                [MineralKind.Ore] = new float[total],
                [MineralKind.Gold] = new float[total],
                [MineralKind.Silver] = new float[total],
                [MineralKind.Gems] = new float[total],
            };

            bool hasAnyMask = depositMasks != null && depositMasks.Count > 0;
            if (depositMasks != null)
            {
                foreach (var kv in depositMasks)
                {
                    var dst = scores[kv.Key];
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

            // Use rock types to enrich stone/ore/gold when present.
            if (rockIndices != null)
            {
                for (int i = 0; i < total; i++)
                {
                    byte rock = rockIndices[i];
                    if (rock == 0) continue;
                    // Granite(8), Limestone(4), Sandstone(2), Slate(9), Gneiss(10) -> building stone
                    if (rock == 8 || rock == 4 || rock == 2 || rock == 9 || rock == 10)
                        scores[MineralKind.Stone][i] = Math.Max(scores[MineralKind.Stone][i], 0.35f);
                    // Basalt(6), Andesite(7), Greenstone(12), Ophiolite(13) -> metallic ore & gold bias
                    if (rock == 6 || rock == 7 || rock == 12 || rock == 13)
                    {
                        scores[MineralKind.Ore][i] = Math.Max(scores[MineralKind.Ore][i], hasAnyMask ? 0.25f : 0.55f);
                        if (rock == 12 || rock == 7)
                            scores[MineralKind.Gold][i] = Math.Max(scores[MineralKind.Gold][i], hasAnyMask ? 0.15f : 0.35f);
                    }
                }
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
                            scores[MineralKind.Stone][i] = 0.45f + n * 0.35f;
                            if (elev >= settings.SoilHighMaxKm * 0.95)
                                scores[MineralKind.Ore][i] = 0.35f + n * 0.45f;
                        }
                        if (elev >= settings.HillsMaxKm * 0.85 && n > 0.78f)
                            scores[MineralKind.Gold][i] = 0.4f + (n - 0.78f) * 2.5f;
                        if (elev >= settings.HillsMaxKm * 0.9 && n < 0.15f)
                            scores[MineralKind.Silver][i] = 0.4f + (0.15f - n) * 3f;
                        if (elev >= settings.HillsMaxKm && n > 0.93f)
                            scores[MineralKind.Gems][i] = 0.75f;
                    }
                }
            }

            float density = Math.Max(0f, Math.Min(1f, settings.MineralDensity));
            if (density <= 0.001f)
                return new DepositPlanningResult(placements, scores[MineralKind.Gems]);

            // Minimum spacing between mineral nodes scales inversely with density (3..7 tiles) and grows slightly on huge maps.
            int minSpacing = Math.Max(3, (int)Math.Round(7 - density * 4));
            if (total > 4000000) minSpacing += 2;
            else if (total > 1500000) minSpacing += 1;
            var occupied = new bool[total];
            float threshold = 0.58f - density * 0.30f; // 0.58 sparse .. 0.28 dense

            // Order rare minerals first so gems/gold aren't crowded out by stone.
            MineralKind[] order = { MineralKind.Gems, MineralKind.Gold, MineralKind.Silver, MineralKind.Ore, MineralKind.Stone };

            foreach (MineralKind kind in order)
            {
                float[] field = scores[kind];
                float kindThresh = kind switch
                {
                    MineralKind.Gems => Math.Max(0.45f, threshold + 0.18f),
                    MineralKind.Gold => Math.Max(0.38f, threshold + 0.10f),
                    MineralKind.Silver => Math.Max(0.38f, threshold + 0.10f),
                    MineralKind.Ore => threshold,
                    _ => Math.Max(0.28f, threshold - 0.04f)
                };

                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        string baseTile = terrain.BaseTiles[i];
                        if (!IsValidMineralTile(baseTile)) continue;
                        if (field[i] < kindThresh) continue;

                        float roll = BiomeClassifier.Hash01(x, y, settings.Seed + ((int)kind + 1) * 7919);
                        float placeChance = 0.08f + density * 0.22f * field[i];
                        if (kind == MineralKind.Gems) placeChance *= 0.45f;
                        else if (kind == MineralKind.Gold || kind == MineralKind.Silver) placeChance *= 0.65f;

                        if (roll > placeChance) continue;
                        if (IsTooClose(occupied, w, h, x, y, minSpacing)) continue;

                        occupied[i] = true;
                        placements.Add(new MineralPlacement(x, y, kind, field[i]));
                    }
                }
            }

            if (placements.Count > AbsoluteMineralCap)
            {
                var rare = new List<MineralPlacement>();
                var common = new List<MineralPlacement>();
                for (int i = 0; i < placements.Count; i++)
                {
                    var p = placements[i];
                    if (p.Kind == MineralKind.Gems || p.Kind == MineralKind.Gold || p.Kind == MineralKind.Silver)
                        rare.Add(p);
                    else
                        common.Add(p);
                }

                var capped = new List<MineralPlacement>(AbsoluteMineralCap);
                if (rare.Count >= AbsoluteMineralCap)
                {
                    double step = (double)rare.Count / AbsoluteMineralCap;
                    for (int k = 0; k < AbsoluteMineralCap; k++)
                        capped.Add(rare[Math.Min(rare.Count - 1, (int)(k * step))]);
                }
                else
                {
                    capped.AddRange(rare);
                    int remaining = AbsoluteMineralCap - rare.Count;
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

            return new DepositPlanningResult(placements, scores[MineralKind.Gems]);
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
