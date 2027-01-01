using System;
using System.Collections.Generic;
using WorldOrogenCore.Discovery;

namespace WorldOrogenCore.Processing
{
    public sealed class BiomeGrid
    {
        public BiomeGrid(string[] tileIds, string[] biomeIds, bool[] frozenMask)
        {
            TileIds = tileIds;
            BiomeIds = biomeIds;
            FrozenMask = frozenMask;
        }

        public string[] TileIds { get; }
        public string[] BiomeIds { get; }
        public bool[] FrozenMask { get; }
    }

    /// <summary>
    /// Maps World Orogen climate/biome/ice/geology layers into authentic WorldBox 0.51.2 tiles &amp; top tiles.
    /// Includes lapse-rate temperature de-spilling across steep relief edges, alpine vs polar separation,
    /// and a curated second pass for rare, organic special/thematic sites prioritizing striking geography
    /// and monotonous expanses of a single natural biome.
    /// Note: Verified against WorldBox 0.51.2 TopTileLibrary/BiomeLibrary: Maple uses single 'p' ("maple_low" / "maple_high").
    /// </summary>
    public static class BiomeClassifier
    {
        private const float EnvironmentalLapseCPerKm = 6.5f;
        private const double SpecialSiteMaxLandShare = 0.072;

        private static readonly string[] WarmNaturalBiomes =
        {
            "jungle", "savanna", "sand", "grass", "swamp", "maple", "birch", "rocklands"
        };

        private static readonly HashSet<string> WarmNaturalBiomeSet = new HashSet<string>(WarmNaturalBiomes, StringComparer.Ordinal);

        public static BiomeGrid Classify(
            TerrainGrid terrain,
            byte[]? koppenIndices,
            float[]? tempC,
            float[]? precipMm,
            float[]? aridity,
            float[]? growingMonths,
            float[]? iceSheet,
            float[]? snowCover,
            float[]? seaIce,
            byte[]? rockIndices,
            byte[]? satelliteRgb,
            float[]? gemHotspots,
            ImportSettings settings)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;
            bool wrapX = (settings.CropMaxU - settings.CropMinU) >= 0.999;

            var tileIds = new string[total];
            var biomeIds = new string[total];
            var frozen = new bool[total];
            var alpineKopCleared = new bool[total];

            // Pre-Pass A: Lapse-rate temperature de-spilling across steep relief edges so mountain cold
            // cannot drag adjacent equatorial lowlands into permafrost/snow.
            float[]? effTempC = tempC != null ? ComputeEffectiveTemperature(terrain, tempC, settings, wrapX) : null;

            // Pass 1: Pure natural biomes with temperature/latitude-gated ice, snow, and polar Köppen classes.
            for (int y = 0; y < h; y++)
            {
                double absLatDeg = GetAbsoluteLatitudeDeg(y, h, settings);

                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    string baseTile = terrain.BaseTiles[i];
                    bool isWater = IsWaterTile(baseTile);
                    bool isRiverOrLake = terrain.Rivers != null && terrain.Rivers.WaterKind[i] != RiverTileKind.None;

                    float elev = terrain.ElevationKm[i];
                    float elevAboveSea = Math.Max(0f, elev - (float)settings.SeaLevelOffsetKm);
                    float? t = effTempC != null ? effTempC[i] : (float?)null;
                    float? p = precipMm != null ? precipMm[i] : (float?)null;
                    float? ar = aridity != null ? aridity[i] : (float?)null;
                    float? gs = growingMonths != null ? growingMonths[i] : (float?)null;
                    float iceSh = iceSheet != null ? iceSheet[i] : 0f;
                    float snow = snowCover != null ? snowCover[i] : 0f;
                    float sIce = seaIce != null ? seaIce[i] : 0f;
                    byte rock = rockIndices != null ? rockIndices[i] : (byte)0;
                    byte kop = koppenIndices != null ? koppenIndices[i] : (byte)0;

                    if (isWater)
                    {
                        bool waterWarm = t.HasValue && t.Value > 1.5f;
                        bool freezeSea = settings.EnableSeaIce && !isRiverOrLake && !waterWarm &&
                                         (sIce >= 0.5f || (seaIce == null && t.HasValue && t.Value <= -12f));
                        if (freezeSea && baseTile == "deep_ocean")
                        {
                            tileIds[i] = "deep_ocean:ice";
                            frozen[i] = true;
                        }
                        else if (freezeSea)
                        {
                            tileIds[i] = baseTile;
                            frozen[i] = true;
                        }
                        else
                        {
                            tileIds[i] = baseTile;
                        }
                        biomeIds[i] = "water";
                        continue;
                    }

                    bool isLowland = baseTile == "soil_low" || baseTile == "sand";
                    bool isUplandSoil = baseTile == "soil_high";

                    // Separate polar permafrost from alpine mountain cold and coarse 1-degree snow/ice-sheet blur.
                    bool isKoppenPolar = kop == 29 /* ET */ || kop == 30 /* EF */ ||
                                         kop == 20 /* Dfd */ || kop == 24 /* Dsd */ || kop == 28 /* Dwd */;
                    bool isKoppenIceCap = kop == 30 /* EF */ || kop == 20 /* Dfd */ ||
                                          kop == 24 /* Dsd */ || kop == 28 /* Dwd */;

                    bool validIceSheet = iceSh >= settings.PolarPermafrostSnowThreshold &&
                                         (t.HasValue ? t.Value <= 2.0f : (!isLowland || absLatDeg >= 42.0));
                    bool validSnow = snow >= 0.50f &&
                                     (t.HasValue ? t.Value <= 3.0f : (!isLowland || absLatDeg >= 42.0));
                    bool validKoppenPolar = isKoppenPolar &&
                                            (!t.HasValue || (isLowland ? t.Value <= 2.5f : isUplandSoil ? t.Value <= 2.0f : t.Value <= 4.0f));

                    byte effectiveKop = kop;
                    if (isKoppenPolar && !validKoppenPolar)
                    {
                        alpineKopCleared[i] = true;
                        effectiveKop = 0;
                    }

                    bool isPolarIce = validKoppenPolar || validIceSheet || (t.HasValue && t.Value <= -6.0f);

                    // High relief tiles (hills, mountains, summit)
                    if (baseTile == "summit")
                    {
                        bool summitSnow = isPolarIce || validSnow || elevAboveSea >= settings.SnowLineKm ||
                                          (t.HasValue && t.Value <= 1.0f);
                        tileIds[i] = summitSnow ? "summit:snow_summit" : "summit";
                        biomeIds[i] = summitSnow ? "snow" : "mountain";
                        frozen[i] = summitSnow;
                        continue;
                    }

                    if (baseTile == "mountains")
                    {
                        bool mtnSnow = isPolarIce || (validSnow && snow >= 0.55f) ||
                                       elevAboveSea >= settings.SnowLineKm || (t.HasValue && t.Value <= -1.0f);
                        tileIds[i] = mtnSnow ? "mountains:snow_block" : "mountains";
                        biomeIds[i] = mtnSnow ? "snow" : "mountain";
                        frozen[i] = mtnSnow;
                        continue;
                    }

                    if (baseTile == "hills")
                    {
                        bool hillSnow = isPolarIce ||
                                        (validSnow && snow >= 0.60f && (!t.HasValue || t.Value <= 1.0f)) ||
                                        elevAboveSea >= settings.SnowLineKm - 0.6 ||
                                        (t.HasValue && t.Value <= -3.0f);
                        tileIds[i] = hillSnow ? "hills:snow_hills" : "hills";
                        biomeIds[i] = hillSnow ? "snow" : "hills";
                        frozen[i] = hillSnow;
                        continue;
                    }

                    // Coastal sand beaches
                    if (baseTile == "sand" && terrain.IsCoastalSand[i])
                    {
                        bool freezeBeach = isPolarIce && (!t.HasValue || t.Value <= 0.0f || validIceSheet || isKoppenIceCap);
                        if (freezeBeach)
                        {
                            tileIds[i] = "sand:snow_sand";
                            biomeIds[i] = "permafrost";
                            frozen[i] = true;
                        }
                        else
                        {
                            tileIds[i] = "sand";
                            biomeIds[i] = "sand";
                        }
                        continue;
                    }

                    // Pure natural biome classification for soil_low / soil_high (and inland sand deserts)
                    string biomeKey = ResolveLandBiome(
                        x, y, w, h,
                        effectiveKop, t, p, ar, gs, elevAboveSea, rock,
                        satelliteRgb,
                        terrain.Rivers != null && terrain.Rivers.IsBank[i],
                        isPolarIce, settings);

                    if (biomeKey == "sand")
                    {
                        bool freezeSand = isPolarIce && (!t.HasValue || t.Value <= 0.0f || validIceSheet || isKoppenIceCap);
                        tileIds[i] = freezeSand ? "sand:snow_sand" : "sand";
                        biomeIds[i] = freezeSand ? "permafrost" : "sand";
                        frozen[i] = freezeSand;
                    }
                    else
                    {
                        bool isHigh = baseTile == "soil_high";
                        string suffix = isHigh ? "_high" : "_low";
                        string soilBase = isHigh ? "soil_high" : "soil_low";
                        tileIds[i] = $"{soilBase}:{biomeKey}{suffix}";
                        biomeIds[i] = biomeKey;

                        if (biomeKey == "permafrost")
                        {
                            frozen[i] = isKoppenIceCap || validIceSheet || validSnow ||
                                        (t.HasValue && t.Value <= -4.0f) ||
                                        (!t.HasValue && kop == 29 && absLatDeg >= 62.0);
                        }
                        else if (isPolarIce)
                        {
                            frozen[i] = true;
                        }
                    }
                }
            }

            // Pass 1b: Clean up residual alpine ET/EF/ice spill onto warm-latitude lowlands
            // adjacent to mountains when temperature data is missing or alpine Köppen was cleared.
            if (koppenIndices != null || iceSheet != null || snowCover != null)
            {
                CleanupAlpineSpill(
                    terrain, tileIds, biomeIds, frozen, alpineKopCleared,
                    hasTempC: effTempC != null,
                    hasFallbackClimate: precipMm != null || aridity != null || satelliteRgb != null,
                    settings, wrapX);
            }

            // Pass 2: Optional curated special/thematic sites ("sitios especiales").
            // Natural biomes stay primary protagonists; special sites occupy <= 6.5% of habitable land.
            if (settings.EnableThematicBiomes)
            {
                ApplySpecialBiomeSites(
                    terrain, tileIds, biomeIds, frozen,
                    effTempC, aridity, rockIndices, gemHotspots, settings, wrapX);
            }

            return new BiomeGrid(tileIds, biomeIds, frozen);
        }

        public static double GetAbsoluteLatitudeDeg(int y, int h, ImportSettings settings)
        {
            double vGlobal = settings.CropMinV + ((y + 0.5) / Math.Max(1, h)) * (settings.CropMaxV - settings.CropMinV);
            return Math.Abs(vGlobal - 0.5) * 180.0;
        }

        private static float[] ComputeEffectiveTemperature(TerrainGrid terrain, float[] tempC, ImportSettings settings, bool wrapX)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;
            float seaLevel = (float)settings.SeaLevelOffsetKm;
            float soilLowMaxAboveSea = (float)settings.SoilLowMaxKm;

            var rawSlT = new float[total];
            for (int i = 0; i < total; i++)
            {
                if (terrain.IsLand[i])
                {
                    float elevAbove = Math.Max(0f, terrain.ElevationKm[i] - seaLevel);
                    rawSlT[i] = tempC[i] + EnvironmentalLapseCPerKm * elevAbove;
                }
                else
                {
                    rawSlT[i] = tempC[i];
                }
            }

            var effTemp = new float[total];
            var preferredSamples = new float[9];
            var allSamples = new float[9];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (!terrain.IsLand[i])
                    {
                        effTemp[i] = tempC[i];
                        continue;
                    }

                    float minNbElev = float.MaxValue;
                    float maxNbElev = float.MinValue;
                    int prefCount = 0;
                    int allCount = 0;

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= h) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            if (wrapX)
                            {
                                nx = (nx + w) % w;
                            }
                            else if (nx < 0 || nx >= w)
                            {
                                continue;
                            }

                            int ni = ny * w + nx;
                            float nbElev = terrain.ElevationKm[ni];
                            if (nbElev < minNbElev) minNbElev = nbElev;
                            if (nbElev > maxNbElev) maxNbElev = nbElev;

                            float sl = rawSlT[ni];
                            allSamples[allCount++] = sl;
                            if (!terrain.IsLand[ni] || (nbElev - seaLevel) < soilLowMaxAboveSea)
                                preferredSamples[prefCount++] = sl;
                        }
                    }

                    if (maxNbElev - minNbElev < 0.8f || allCount == 0)
                    {
                        effTemp[i] = tempC[i];
                        continue;
                    }

                    float medSlT = prefCount >= 3
                        ? ComputeMedian(preferredSamples, prefCount)
                        : ComputeMedian(allSamples, allCount);

                    float elevAbove = Math.Max(0f, terrain.ElevationKm[i] - seaLevel);
                    float lapseT = medSlT - EnvironmentalLapseCPerKm * elevAbove;
                    string bt = terrain.BaseTiles[i];

                    if (bt == "soil_low" || bt == "sand")
                        effTemp[i] = Math.Max(tempC[i], lapseT - 2.0f);
                    else if (bt == "soil_high")
                        effTemp[i] = Math.Max(tempC[i], lapseT - 3.0f);
                    else
                        effTemp[i] = Math.Min(tempC[i], lapseT + 2.5f);
                }
            }

            return effTemp;
        }

        private static float ComputeMedian(float[] buf, int count)
        {
            Array.Sort(buf, 0, count);
            int mid = count / 2;
            return (count & 1) == 1 ? buf[mid] : 0.5f * (buf[mid - 1] + buf[mid]);
        }

        private static void CleanupAlpineSpill(
            TerrainGrid terrain,
            string[] tileIds,
            string[] biomeIds,
            bool[] frozen,
            bool[] alpineKopCleared,
            bool hasTempC,
            bool hasFallbackClimate,
            ImportSettings settings,
            bool wrapX)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;

            // Snapshot original biomes so replacements don't cascade within the same pass.
            var origBiomes = (string[])biomeIds.Clone();
            var counts = new Dictionary<string, int>(8, StringComparer.Ordinal);

            for (int y = 0; y < h; y++)
            {
                double absLatDeg = GetAbsoluteLatitudeDeg(y, h, settings);

                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    string bt = terrain.BaseTiles[i];
                    bool isLowland = bt == "soil_low" || bt == "sand";
                    bool isUplandSoil = bt == "soil_high";
                    if (!isLowland && !isUplandSoil) continue;

                    bool caseNoTempAlpineSpill = !hasTempC &&
                        origBiomes[i] == "permafrost" &&
                        ((isLowland && absLatDeg < 40.0) || (isUplandSoil && absLatDeg < 30.0)) &&
                        HasHighReliefWithinRadius(terrain, x, y, w, h, 2, wrapX);

                    bool caseClearedKop = alpineKopCleared[i] && !hasFallbackClimate;

                    if (!caseNoTempAlpineSpill && !caseClearedKop)
                        continue;

                    counts.Clear();
                    int foundWarm = 0;
                    for (int dy = -4; dy <= 4; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= h) continue;
                        for (int dx = -4; dx <= 4; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx;
                            if (wrapX)
                            {
                                nx = (nx + w) % w;
                            }
                            else if (nx < 0 || nx >= w)
                            {
                                continue;
                            }

                            int ni = ny * w + nx;
                            string nbt = terrain.BaseTiles[ni];
                            if (nbt != "soil_low" && nbt != "soil_high" && nbt != "sand") continue;
                            string nb = origBiomes[ni];
                            if (!WarmNaturalBiomeSet.Contains(nb)) continue;

                            foundWarm++;
                            counts[nb] = counts.TryGetValue(nb, out int c) ? c + 1 : 1;
                        }
                    }

                    int minRequired = caseNoTempAlpineSpill ? 2 : 1;
                    if (foundWarm < minRequired) continue;

                    string bestBiome = "grass";
                    int bestCount = -1;
                    foreach (string candidate in WarmNaturalBiomes)
                    {
                        if (counts.TryGetValue(candidate, out int c) && c > bestCount)
                        {
                            bestCount = c;
                            bestBiome = candidate;
                        }
                    }

                    if (terrain.IsCoastalSand[i] || bestBiome == "sand")
                    {
                        tileIds[i] = "sand";
                        biomeIds[i] = "sand";
                    }
                    else
                    {
                        bool isHigh = bt == "soil_high";
                        string soilBase = isHigh ? "soil_high" : "soil_low";
                        string suffix = isHigh ? "_high" : "_low";
                        tileIds[i] = $"{soilBase}:{bestBiome}{suffix}";
                        biomeIds[i] = bestBiome;
                    }
                    frozen[i] = false;
                }
            }
        }

        private static bool HasHighReliefWithinRadius(TerrainGrid terrain, int cx, int cy, int w, int h, int radius, bool wrapX)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                int ny = cy + dy;
                if (ny < 0 || ny >= h) continue;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = cx + dx;
                    if (wrapX)
                    {
                        nx = (nx + w) % w;
                    }
                    else if (nx < 0 || nx >= w)
                    {
                        continue;
                    }

                    string bt = terrain.BaseTiles[ny * w + nx];
                    if (bt == "hills" || bt == "mountains" || bt == "summit")
                        return true;
                }
            }
            return false;
        }

        private static string ResolveLandBiome(
            int x, int y, int w, int h,
            byte kop,
            float? tempC,
            float? precipMm,
            float? aridity,
            float? growingMonths,
            float elevAboveSea,
            byte rockIndex,
            byte[]? satelliteRgb,
            bool isRiverBank,
            bool isPolarIce,
            ImportSettings settings)
        {
            if (isPolarIce)
                return "permafrost";

            float noise = DeterministicNoise01(x, y, settings.Seed);

            // Priority 1: World Orogen Köppen class
            if (kop > 0 && kop < OrogenLayerCatalog.KoppenClasses.Length)
            {
                string code = OrogenLayerCatalog.KoppenClasses[kop].Code;
                return MapKoppenCode(code, tempC, precipMm, aridity, elevAboveSea, isRiverBank, noise, settings);
            }

            // Priority 2: Derive biome from temperature + precipitation / aridity
            if (tempC.HasValue || precipMm.HasValue || aridity.HasValue)
            {
                float t = tempC ?? EstimateTempFromLatitude(y, h, settings);
                float p = precipMm ?? 85f;
                float ar = aridity ?? (p / 75f);
                float gs = growingMonths ?? (t > 10f ? 8f : 3f);

                if (t <= -2f || gs <= 1.5f) return "permafrost";
                if (ar < 0.25f) return t >= 18f ? "sand" : "rocklands";
                if (ar < 0.55f) return t >= 18f ? "savanna" : "rocklands";
                if (t >= 20f && p >= 130f) return "jungle";
                if (t >= 18f) return "savanna";
                if (t < 6f) return "birch";
                if (t < 11f) return noise < 0.55f ? "birch" : "maple";
                if (p >= 220f && elevAboveSea < 0.35f && t >= 4f && ar >= 0.8f) return "swamp";
                return "grass";
            }

            // Priority 3: Satellite RGB heuristic
            if (satelliteRgb != null)
            {
                int o = (y * w + x) * 3;
                var (land, greenness, arid, snow) = ColourLayerDecoders.DecodeSatellitePixel(
                    satelliteRgb[o], satelliteRgb[o + 1], satelliteRgb[o + 2]);
                double absLatDeg = GetAbsoluteLatitudeDeg(y, h, settings);
                if (snow >= 0.45f) return "permafrost";
                if (!land) return "grass";
                if (arid >= 0.6f)
                    return absLatDeg < 50.4 ? "sand" : "rocklands";
                if (greenness >= 0.58f && absLatDeg < 32.4)
                    return "jungle";
                if (greenness >= 0.40f)
                {
                    if (absLatDeg > 61.2) return noise < 0.6f ? "birch" : "maple";
                    return "grass";
                }
                return "savanna";
            }

            // Fallback: temperate grass
            _ = rockIndex;
            return "grass";
        }

        public static string MapKoppenCode(
            string code,
            float? tempC,
            float? precipMm,
            float? aridity,
            float elevKm,
            bool isRiverBank,
            float noise01,
            ImportSettings settings)
        {
            _ = settings;
            switch (code)
            {
                case "Af":
                case "Am":
                    if (elevKm < 0.25f && isRiverBank && precipMm.HasValue && precipMm.Value > 260f &&
                        (!aridity.HasValue || aridity.Value >= 0.8f))
                        return "swamp";
                    return "jungle";

                case "Aw":
                case "BSh":
                    return "savanna";

                case "BWh":
                    return "sand";

                case "BWk":
                case "BSk":
                    if (aridity.HasValue && aridity.Value < 0.15f)
                        return "sand";
                    return "rocklands";

                case "Cfa":
                case "Cfb":
                case "Cwa":
                case "Cwb":
                    if (elevKm < 0.35f &&
                        (!aridity.HasValue || aridity.Value >= 0.8f) &&
                        ((precipMm.HasValue && precipMm.Value > 220f) || (isRiverBank && precipMm.HasValue && precipMm.Value > 170f)))
                        return "swamp";
                    return "grass";

                case "Csa":
                case "Csb":
                    // Dry-summer Mediterranean climates stay grass/chaparral rather than swamp.
                    return "grass";

                case "Cfc":
                case "Csc":
                case "Cwc":
                case "Dfa":
                case "Dfb":
                case "Dsa":
                case "Dsb":
                case "Dwa":
                case "Dwb":
                    // Verified in WorldBox 0.51.2 TopTileLibrary: single-'p' maple_low / maple_high
                    return noise01 < 0.55f ? "birch" : "maple";

                case "Dfc":
                case "Dsc":
                case "Dwc":
                    if (tempC.HasValue && tempC.Value < -2f)
                        return "permafrost";
                    return "birch";

                case "Dfd":
                case "Dsd":
                case "Dwd":
                case "ET":
                case "EF":
                    return "permafrost";

                default:
                    return "grass";
            }
        }

        // ── Pass 2: Curated Special/Thematic Sites ("Sitios Especiales") ──

        private readonly struct SpecialSiteCandidate
        {
            public readonly int X;
            public readonly int Y;
            public readonly string Biome;
            public readonly float Score;
            public readonly int DesiredRadius;
            public readonly bool AllowOverwritePermafrost;
            public readonly bool IsMonotonousBreaker;

            public SpecialSiteCandidate(
                int x, int y, string biome, float score, int desiredRadius,
                bool allowOverwritePermafrost, bool isMonotonousBreaker)
            {
                X = x;
                Y = y;
                Biome = biome;
                Score = score;
                DesiredRadius = desiredRadius;
                AllowOverwritePermafrost = allowOverwritePermafrost;
                IsMonotonousBreaker = isMonotonousBreaker;
            }
        }

        private static bool IsHabitableForSpecialSite(TerrainGrid terrain, int i)
        {
            string bt = terrain.BaseTiles[i];
            return (bt == "soil_low" || bt == "soil_high") && !terrain.IsCoastalSand[i];
        }

        private static void ApplySpecialBiomeSites(
            TerrainGrid terrain,
            string[] tileIds,
            string[] biomeIds,
            bool[] frozen,
            float[]? tempC,
            float[]? aridity,
            byte[]? rockIndices,
            float[]? gemHotspots,
            ImportSettings settings,
            bool wrapX)
        {
            int w = terrain.Width;
            int h = terrain.Height;
            int total = w * h;
            float seaLevel = (float)settings.SeaLevelOffsetKm;

            int habitableCount = 0;
            for (int i = 0; i < total; i++)
            {
                if (IsHabitableForSpecialSite(terrain, i))
                    habitableCount++;
            }

            if (habitableCount < 48)
                return;

            ushort[] monoDist = ComputeMonotonyDistance(biomeIds, terrain, w, h, wrapX);

            float mapScale = Math.Max(0.75f, Math.Min(5.5f, (float)Math.Sqrt((double)w * h) / 220f));
            int minSiteSpacing = Math.Max(20, (int)Math.Round(34f * mapScale));
            int baseRadius = Math.Max(4, (int)Math.Round(7.2f * mapScale));
            int maxRadius = Math.Max(5, (int)Math.Round(baseRadius * 1.50f));
            int maxSpecialTiles = Math.Max(28, (int)(habitableCount * SpecialSiteMaxLandShare));
            int minMonoRadius = Math.Max(4, (int)Math.Round(5.5f * mapScale));
            int sampleStep = Math.Max(3, minSiteSpacing / 5);

            var candidates = new List<SpecialSiteCandidate>();

            // Category A1 (Volcanic infernal) & A2 (Gem/mineral crystal) & A3 (Mountain-ringed sanctuaries) & A5 (Hyper-arid desert cores)
            int ringDist = Math.Max(2, baseRadius / 2);
            for (int y = 0; y < h; y += sampleStep)
            {
                for (int x = 0; x < w; x += sampleStep)
                {
                    int i = y * w + x;
                    if (!IsHabitableForSpecialSite(terrain, i)) continue;

                    string host = biomeIds[i];
                    float elevAbove = Math.Max(0f, terrain.ElevationKm[i] - seaLevel);
                    float jitter = Hash01(x, y, settings.Seed + 911) * 0.4f;
                    byte rock = rockIndices != null ? rockIndices[i] : (byte)0;
                    bool isHighSoil = terrain.BaseTiles[i] == "soil_high";
                    bool adjMtn = HasHighReliefWithinRadius(terrain, x, y, w, h, 2, wrapX);

                    // A1: Volcanic basalt (6) or andesite/rhyolite (7) uplands or peaks
                    if ((rock == 6 || rock == 7) && (isHighSoil || adjMtn) && !frozen[i] && host != "permafrost")
                    {
                        float score = 20f + elevAbove * 3.5f + (adjMtn ? 4f : 0f) + jitter;
                        int rad = Math.Max(3, (int)Math.Round(baseRadius * 0.85f));
                        candidates.Add(new SpecialSiteCandidate(x, y, "infernal", score, rad, false, false));
                    }

                    // A2: Gem hotspots (>= 0.65) or metamorphic crystal uplands
                    if (gemHotspots != null && gemHotspots[i] >= 0.65f)
                    {
                        float score = 21f + gemHotspots[i] * 8f + jitter;
                        int rad = Math.Max(3, (int)Math.Round(baseRadius * 0.8f));
                        candidates.Add(new SpecialSiteCandidate(x, y, "crystal", score, rad, true, false));
                    }
                    else if (gemHotspots == null && (rock == 10 || rock == 12 || rock == 13) && isHighSoil && adjMtn)
                    {
                        float score = 15f + elevAbove * 2.5f + jitter;
                        int rad = Math.Max(3, (int)Math.Round(baseRadius * 0.75f));
                        candidates.Add(new SpecialSiteCandidate(x, y, "crystal", score, rad, true, false));
                    }

                    // A3: Mountain-ringed sanctuaries (celestial or volcanic infernal)
                    if (isHighSoil && !frozen[i] && host != "permafrost")
                    {
                        int ringed = CountMountainRingDirections(terrain, x, y, w, h, ringDist, wrapX);
                        if (ringed >= 5)
                        {
                            bool hotOrVolcanic = rock == 6 || rock == 7 || (tempC != null && tempC[i] >= 24f);
                            string b = hotOrVolcanic ? "infernal" : "celestial";
                            float score = 17f + ringed * 1.4f + jitter;
                            int rad = Math.Max(3, (int)Math.Round(baseRadius * 0.8f));
                            candidates.Add(new SpecialSiteCandidate(x, y, b, score, rad, false, false));
                        }
                    }

                    // A5: Hyper-arid deep inland desert cores (Arcane Desert)
                    if (host == "sand" && monoDist[i] >= minMonoRadius &&
                        ((aridity != null && aridity[i] < 0.14f) || monoDist[i] >= minMonoRadius + 2))
                    {
                        float arBonus = aridity != null ? (0.14f - Math.Min(0.14f, aridity[i])) * 30f : 1.5f;
                        float score = 12f + monoDist[i] * 0.6f + arBonus + jitter;
                        int rad = Math.Max(4, (int)Math.Round(Math.Min(maxRadius, Math.Max(baseRadius, monoDist[i] * 0.6f))));
                        candidates.Add(new SpecialSiteCandidate(x, y, "desert", score, rad, false, false));
                    }
                }
            }

            // A4: Isolated small-to-medium non-polar islands -> enchanted / celestial
            CollectIslandCandidates(terrain, biomeIds, frozen, w, h, wrapX, mapScale, baseRadius, settings.Seed, candidates);

            // Category B: Monotonous natural biome expanse breakers (ranked by monoDist!)
            int cellStep = Math.Max(6, minSiteSpacing / 2);
            for (int cy = 0; cy < h; cy += cellStep)
            {
                int cyEnd = Math.Min(h, cy + cellStep);
                for (int cx = 0; cx < w; cx += cellStep)
                {
                    int cxEnd = Math.Min(w, cx + cellStep);
                    int bestIdx = -1;
                    int bestDist = minMonoRadius - 1;

                    for (int y = cy; y < cyEnd; y++)
                    {
                        int rowOff = y * w;
                        for (int x = cx; x < cxEnd; x++)
                        {
                            int i = rowOff + x;
                            if (monoDist[i] > bestDist && IsHabitableForSpecialSite(terrain, i))
                            {
                                bestDist = monoDist[i];
                                bestIdx = i;
                            }
                        }
                    }

                    if (bestIdx < 0) continue;

                    int bx = bestIdx % w;
                    int by = bestIdx / w;
                    string host = biomeIds[bestIdx];
                    float roll = Hash01(bx, by, settings.Seed + 4729);
                    string? siteBiome = PickSpecialBiomeForHost(host, bestDist, minMonoRadius, rockIndices != null ? rockIndices[bestIdx] : (byte)0, gemHotspots != null ? gemHotspots[bestIdx] : 0f, roll, 0);
                    if (siteBiome == null) continue;

                    // Cap expanse score so rare volcanic/gem landmarks remain top priority while largest expanses win among breakers.
                    float score = 11f + Math.Min(12f, bestDist * 0.85f) + roll * 0.5f;
                    int rad = Math.Max(4, Math.Min(maxRadius, (int)Math.Round(Math.Max(baseRadius * 0.85f, bestDist * 0.52f))));
                    bool allowPerma = host == "permafrost";
                    candidates.Add(new SpecialSiteCandidate(bx, by, siteBiome, score, rad, allowPerma, true));
                }
            }

            if (candidates.Count == 0) return;

            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

            var accepted = new List<(int X, int Y)>();
            var biomeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var paintedSpecial = new bool[total];
            var visitStamp = new int[total];
            var costMap = new Dictionary<int, float>(512);
            var heap = new CostMinHeap(512);
            var paintedBuf = new List<int>(512);
            var pinholeCandidates = new HashSet<int>();
            var pinholeFill = new List<int>();
            int currentStamp = 0;
            int paintedTotal = 0;

            // Track remaining budget and apply a gentle variety rotation across accepted monotonous sites.
            while (paintedTotal < maxSpecialTiles)
            {
                int pickIdx = -1;
                float bestEffective = -1f;

                int scanLimit = Math.Min(candidates.Count, 128);
                for (int ci = 0; ci < scanLimit; ci++)
                {
                    var cand = candidates[ci];
                    if (cand.Score < 0f) continue;

                    if (IsTooCloseToSite(accepted, cand.X, cand.Y, w, minSiteSpacing, wrapX))
                    {
                        candidates[ci] = new SpecialSiteCandidate(cand.X, cand.Y, cand.Biome, -1f, 0, false, false);
                        continue;
                    }

                    int used = biomeCounts.TryGetValue(cand.Biome, out int uc) ? uc : 0;
                    float eff = cand.Score / (1f + 0.35f * used);
                    if (eff > bestEffective)
                    {
                        bestEffective = eff;
                        pickIdx = ci;
                    }
                }

                if (pickIdx < 0)
                {
                    bool anyLeft = false;
                    for (int ci = scanLimit; ci < candidates.Count; ci++)
                    {
                        if (!IsTooCloseToSite(accepted, candidates[ci].X, candidates[ci].Y, w, minSiteSpacing, wrapX))
                        {
                            anyLeft = true;
                            break;
                        }
                    }
                    if (!anyLeft) break;
                    candidates.RemoveRange(0, scanLimit);
                    continue;
                }

                var chosen = candidates[pickIdx];
                candidates[pickIdx] = new SpecialSiteCandidate(chosen.X, chosen.Y, chosen.Biome, -1f, 0, false, false);

                string siteBiome = chosen.Biome;
                if (chosen.IsMonotonousBreaker && biomeCounts.TryGetValue(siteBiome, out int alreadyUsed) && alreadyUsed >= 1)
                {
                    int ciIdx = chosen.Y * w + chosen.X;
                    string host = biomeIds[ciIdx];
                    float altRoll = Hash01(chosen.X, chosen.Y, settings.Seed + 9973 + alreadyUsed * 31);
                    string? alt = PickSpecialBiomeForHost(host, monoDist[ciIdx], minMonoRadius,
                        rockIndices != null ? rockIndices[ciIdx] : (byte)0,
                        gemHotspots != null ? gemHotspots[ciIdx] : 0f,
                        altRoll, alreadyUsed);
                    if (alt != null) siteBiome = alt;
                }

                currentStamp++;
                int paintedNow = GrowNoiseBarrierSite(
                    terrain, tileIds, biomeIds, frozen,
                    paintedSpecial, visitStamp, currentStamp, costMap, heap,
                    paintedBuf, pinholeCandidates, pinholeFill,
                    chosen.X, chosen.Y, siteBiome, chosen.DesiredRadius,
                    chosen.AllowOverwritePermafrost, settings.Seed, wrapX,
                    maxSpecialTiles - paintedTotal);

                if (paintedNow > 0)
                {
                    accepted.Add((chosen.X, chosen.Y));
                    biomeCounts[siteBiome] = biomeCounts.TryGetValue(siteBiome, out int c) ? c + 1 : 1;
                    paintedTotal += paintedNow;
                }
            }
        }

        private static ushort[] ComputeMonotonyDistance(string[] biomeIds, TerrainGrid terrain, int w, int h, bool wrapX)
        {
            int total = w * h;
            var dist = new ushort[total];
            const ushort inf = 60000;

            for (int y = 0; y < h; y++)
            {
                int rowOff = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x;
                    if (!IsHabitableForSpecialSite(terrain, i))
                    {
                        dist[i] = 0;
                        continue;
                    }

                    string b = biomeIds[i];
                    bool edge = (y == 0 || y == h - 1);

                    if (!edge)
                    {
                        int up = i - w;
                        int down = i + w;
                        if (!IsHabitableForSpecialSite(terrain, up) || !string.Equals(biomeIds[up], b, StringComparison.Ordinal) ||
                            !IsHabitableForSpecialSite(terrain, down) || !string.Equals(biomeIds[down], b, StringComparison.Ordinal))
                        {
                            edge = true;
                        }
                    }

                    if (!edge)
                    {
                        int lx = wrapX ? (x - 1 + w) % w : x - 1;
                        int rx = wrapX ? (x + 1) % w : x + 1;
                        if (lx < 0 || rx >= w)
                        {
                            edge = true;
                        }
                        else
                        {
                            int left = rowOff + lx;
                            int right = rowOff + rx;
                            if (!IsHabitableForSpecialSite(terrain, left) || !string.Equals(biomeIds[left], b, StringComparison.Ordinal) ||
                                !IsHabitableForSpecialSite(terrain, right) || !string.Equals(biomeIds[right], b, StringComparison.Ordinal))
                            {
                                edge = true;
                            }
                        }
                    }

                    dist[i] = edge ? (ushort)1 : inf;
                }
            }

            // Forward sweep
            for (int y = 0; y < h; y++)
            {
                int rowOff = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x;
                    int d = dist[i];
                    if (d <= 1) continue;
                    if (y > 0 && dist[i - w] + 1 < d) d = dist[i - w] + 1;
                    if (x > 0 && dist[i - 1] + 1 < d) d = dist[i - 1] + 1;
                    dist[i] = (ushort)d;
                }
            }

            // Backward sweep
            for (int y = h - 1; y >= 0; y--)
            {
                int rowOff = y * w;
                for (int x = w - 1; x >= 0; x--)
                {
                    int i = rowOff + x;
                    int d = dist[i];
                    if (d <= 1) continue;
                    if (y + 1 < h && dist[i + w] + 1 < d) d = dist[i + w] + 1;
                    if (x + 1 < w && dist[i + 1] + 1 < d) d = dist[i + 1] + 1;
                    dist[i] = (ushort)d;
                }
            }

            // Horizontal seam fixup for wrapped equirectangular globes
            if (wrapX && w >= 2)
            {
                for (int y = 0; y < h; y++)
                {
                    int rowOff = y * w;
                    for (int x = 0; x < 2; x++)
                    {
                        int i = rowOff + x;
                        int left = rowOff + ((x - 1 + w) % w);
                        if (dist[i] > 1 && dist[left] + 1 < dist[i])
                            dist[i] = (ushort)(dist[left] + 1);
                    }
                    for (int x = w - 1; x >= w - 2; x--)
                    {
                        int i = rowOff + x;
                        int right = rowOff + ((x + 1) % w);
                        if (dist[i] > 1 && dist[right] + 1 < dist[i])
                            dist[i] = (ushort)(dist[right] + 1);
                    }
                }
            }

            return dist;
        }

        private static int CountMountainRingDirections(TerrainGrid terrain, int cx, int cy, int w, int h, int dist, bool wrapX)
        {
            int hits = 0;
            int[] dxs = { -1, 0, 1, 1, 1, 0, -1, -1 };
            int[] dys = { -1, -1, -1, 0, 1, 1, 1, 0 };

            for (int k = 0; k < 8; k++)
            {
                bool found = false;
                for (int step = 1; step <= dist + 1; step++)
                {
                    int ny = cy + dys[k] * step;
                    if (ny < 0 || ny >= h) break;
                    int nx = cx + dxs[k] * step;
                    if (wrapX)
                        nx = (nx + w) % w;
                    else if (nx < 0 || nx >= w)
                        break;

                    string bt = terrain.BaseTiles[ny * w + nx];
                    if (bt == "hills" || bt == "mountains" || bt == "summit")
                    {
                        found = true;
                        break;
                    }
                }
                if (found) hits++;
            }
            return hits;
        }

        private static void CollectIslandCandidates(
            TerrainGrid terrain,
            string[] biomeIds,
            bool[] frozen,
            int w,
            int h,
            bool wrapX,
            float mapScale,
            int baseRadius,
            int seed,
            List<SpecialSiteCandidate> candidates)
        {
            int total = w * h;
            var visited = new bool[total];
            var queue = new Queue<int>();
            int maxIslandArea = Math.Max(48, (int)(320f * mapScale * mapScale));
            int minIslandArea = 18;

            for (int start = 0; start < total; start++)
            {
                if (!terrain.IsLand[start] || visited[start]) continue;

                queue.Clear();
                visited[start] = true;
                queue.Enqueue(start);

                int area = 0;
                int habCount = 0;
                int permaCount = 0;
                int highCount = 0;
                int bestTile = -1;
                int sumY = 0;
                double sumX = 0;
                int startX = start % w;

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int cx = cur % w;
                    int cy = cur / w;
                    area++;

                    if (area <= maxIslandArea)
                    {
                        int relDx = cx - startX;
                        if (wrapX)
                        {
                            if (relDx > w / 2) relDx -= w;
                            else if (relDx < -w / 2) relDx += w;
                        }
                        sumX += startX + relDx;
                        sumY += cy;

                        string bt = terrain.BaseTiles[cur];
                        if (bt == "soil_high" || bt == "hills" || bt == "mountains") highCount++;
                        if (IsHabitableForSpecialSite(terrain, cur))
                        {
                            habCount++;
                            if (bestTile < 0) bestTile = cur;
                            if (frozen[cur] || biomeIds[cur] == "permafrost") permaCount++;
                        }
                    }

                    if (cy > 0)
                    {
                        int up = cur - w;
                        if (terrain.IsLand[up] && !visited[up]) { visited[up] = true; queue.Enqueue(up); }
                    }
                    if (cy + 1 < h)
                    {
                        int down = cur + w;
                        if (terrain.IsLand[down] && !visited[down]) { visited[down] = true; queue.Enqueue(down); }
                    }
                    int lx = wrapX ? (cx - 1 + w) % w : cx - 1;
                    int rx = wrapX ? (cx + 1) % w : cx + 1;
                    if (lx >= 0)
                    {
                        int left = cy * w + lx;
                        if (terrain.IsLand[left] && !visited[left]) { visited[left] = true; queue.Enqueue(left); }
                    }
                    if (rx < w)
                    {
                        int right = cy * w + rx;
                        if (terrain.IsLand[right] && !visited[right]) { visited[right] = true; queue.Enqueue(right); }
                    }
                }

                if (area < minIslandArea || area > maxIslandArea || habCount < 10 || permaCount * 2 > habCount)
                    continue;

                int centX = (int)Math.Round(sumX / area);
                if (wrapX) centX = ((centX % w) + w) % w;
                else centX = Math.Max(0, Math.Min(w - 1, centX));
                int centY = Math.Max(0, Math.Min(h - 1, (int)Math.Round((double)sumY / area)));

                int ci = centY * w + centX;
                if (!IsHabitableForSpecialSite(terrain, ci))
                {
                    if (bestTile < 0) continue;
                    ci = bestTile;
                    centX = ci % w;
                    centY = ci / w;
                }

                float roll = Hash01(centX, centY, seed + 6101);
                string biome = highCount * 3 >= area ? "celestial" : "enchanted";
                float score = 16.5f + roll * 2.5f;
                int rad = Math.Max(3, Math.Min(baseRadius, (int)Math.Round(Math.Sqrt(habCount) * 0.48)));
                candidates.Add(new SpecialSiteCandidate(centX, centY, biome, score, rad, false, false));
            }
        }

        private static string? PickSpecialBiomeForHost(
            string host,
            int monoDistVal,
            int minMonoRadius,
            byte rock,
            float gemRichness,
            float roll01,
            int offset)
        {
            string[] pool;
            switch (host)
            {
                case "grass":
                    pool = new[] { "flower", "clover", "enchanted", "lemon" };
                    break;
                case "jungle":
                    pool = new[] { "mushroom", "enchanted" };
                    break;
                case "savanna":
                    pool = new[] { "lemon", "desert", "infernal" };
                    break;
                case "sand":
                    pool = new[] { "desert", "crystal" };
                    break;
                case "birch":
                    pool = new[] { "clover", "enchanted", "mushroom" };
                    break;
                case "maple":
                    pool = new[] { "flower", "garlic", "enchanted" };
                    break;
                case "swamp":
                    pool = new[] { "mushroom", "clover" };
                    break;
                case "rocklands":
                    pool = new[] { "garlic", "crystal", "infernal" };
                    break;
                case "permafrost":
                    if (monoDistVal >= minMonoRadius * 2 && (gemRichness >= 0.4f || rock == 10 || rock == 12 || roll01 > 0.72f))
                        return "crystal";
                    return null;
                default:
                    return null;
            }

            int idx = ((int)(roll01 * pool.Length) + offset) % pool.Length;
            if (idx < 0) idx += pool.Length;
            return pool[idx];
        }

        private static bool IsTooCloseToSite(List<(int X, int Y)> accepted, int x, int y, int w, int minDist, bool wrapX)
        {
            int minDistSq = minDist * minDist;
            for (int k = 0; k < accepted.Count; k++)
            {
                int dx = Math.Abs(x - accepted[k].X);
                if (wrapX && dx > w / 2) dx = w - dx;
                int dy = Math.Abs(y - accepted[k].Y);
                if (dx * dx + dy * dy < minDistSq) return true;
            }
            return false;
        }

        private static int GrowNoiseBarrierSite(
            TerrainGrid terrain,
            string[] tileIds,
            string[] biomeIds,
            bool[] frozen,
            bool[] paintedSpecial,
            int[] visitStamp,
            int currentStamp,
            Dictionary<int, float> costMap,
            CostMinHeap heap,
            List<int> paintedBuf,
            HashSet<int> pinholeCandidates,
            List<int> pinholeFill,
            int cx,
            int cy,
            string siteBiome,
            int radius,
            bool allowOverwritePermafrost,
            int seed,
            bool wrapX,
            int remainingBudget)
        {
            if (remainingBudget <= 0 || radius < 2) return 0;

            int w = terrain.Width;
            int h = terrain.Height;
            int seedIdx = cy * w + cx;
            if (!IsHabitableForSpecialSite(terrain, seedIdx)) return 0;
            if (paintedSpecial[seedIdx]) return 0;
            if (!allowOverwritePermafrost && biomeIds[seedIdx] == "permafrost") return 0;

            string seedHostBiome = biomeIds[seedIdx];
            int targetArea = Math.Max(18, Math.Min(remainingBudget, (int)(radius * radius * 2.4)));
            float noiseScale = Math.Max(5f, radius * 1.15f);
            float maxCost = 5.5f + radius * 1.85f;
            int siteSeed = seed + cx * 733 + cy * 1999;

            costMap.Clear();
            heap.Clear();
            paintedBuf.Clear();

            visitStamp[seedIdx] = currentStamp;
            costMap[seedIdx] = 0f;
            heap.Push(0f, seedIdx);

            while (heap.Count > 0 && paintedBuf.Count < targetArea)
            {
                heap.Pop(out float curCost, out int cur);
                if (curCost > maxCost) break;
                if (paintedSpecial[cur]) continue;

                if (visitStamp[cur] == currentStamp && costMap.TryGetValue(cur, out float recorded) && curCost > recorded + 1e-4f)
                    continue;

                string soilBase = terrain.BaseTiles[cur] == "soil_high" ? "soil_high" : "soil_low";
                string suffix = soilBase == "soil_high" ? "_high" : "_low";
                tileIds[cur] = $"{soilBase}:{siteBiome}{suffix}";
                biomeIds[cur] = siteBiome;
                frozen[cur] = false;
                paintedSpecial[cur] = true;
                paintedBuf.Add(cur);

                int x = cur % w;
                int y = cur / w;
                float curElev = terrain.ElevationKm[cur];

                // Expand across 4-connected neighbors; hard-stop at oceans, rivers, lakes, beaches, hills, mountains, summits, and other special sites.
                if (y > 0)
                    TryExpandNeighbor(terrain, biomeIds, paintedSpecial, visitStamp, currentStamp, costMap, heap, curElev, curCost, x, y - 1, w, seedHostBiome, allowOverwritePermafrost, siteSeed, noiseScale, maxCost);
                if (y + 1 < h)
                    TryExpandNeighbor(terrain, biomeIds, paintedSpecial, visitStamp, currentStamp, costMap, heap, curElev, curCost, x, y + 1, w, seedHostBiome, allowOverwritePermafrost, siteSeed, noiseScale, maxCost);

                int lx = wrapX ? (x - 1 + w) % w : x - 1;
                if (lx >= 0)
                    TryExpandNeighbor(terrain, biomeIds, paintedSpecial, visitStamp, currentStamp, costMap, heap, curElev, curCost, lx, y, w, seedHostBiome, allowOverwritePermafrost, siteSeed, noiseScale, maxCost);

                int rx = wrapX ? (x + 1) % w : x + 1;
                if (rx < w)
                    TryExpandNeighbor(terrain, biomeIds, paintedSpecial, visitStamp, currentStamp, costMap, heap, curElev, curCost, rx, y, w, seedHostBiome, allowOverwritePermafrost, siteSeed, noiseScale, maxCost);
            }

            // 1-pass organic pinhole fill: fill 1-tile habitable pockets surrounded by 3-4 tiles of the same special biome.
            if (paintedBuf.Count > 0 && paintedBuf.Count < remainingBudget)
            {
                pinholeCandidates.Clear();
                pinholeFill.Clear();

                for (int k = 0; k < paintedBuf.Count; k++)
                {
                    int idx = paintedBuf[k];
                    int x = idx % w;
                    int y = idx / w;

                    if (y > 0) AddPinholeCandidate(terrain, biomeIds, paintedSpecial, pinholeCandidates, idx - w, allowOverwritePermafrost);
                    if (y + 1 < h) AddPinholeCandidate(terrain, biomeIds, paintedSpecial, pinholeCandidates, idx + w, allowOverwritePermafrost);
                    int lx = wrapX ? (x - 1 + w) % w : x - 1;
                    if (lx >= 0) AddPinholeCandidate(terrain, biomeIds, paintedSpecial, pinholeCandidates, y * w + lx, allowOverwritePermafrost);
                    int rx = wrapX ? (x + 1) % w : x + 1;
                    if (rx < w) AddPinholeCandidate(terrain, biomeIds, paintedSpecial, pinholeCandidates, y * w + rx, allowOverwritePermafrost);
                }

                foreach (int cand in pinholeCandidates)
                {
                    int x = cand % w;
                    int y = cand / w;
                    int hits = 0;
                    if (y > 0 && paintedSpecial[cand - w] && biomeIds[cand - w] == siteBiome) hits++;
                    if (y + 1 < h && paintedSpecial[cand + w] && biomeIds[cand + w] == siteBiome) hits++;
                    int lx = wrapX ? (x - 1 + w) % w : x - 1;
                    if (lx >= 0 && paintedSpecial[y * w + lx] && biomeIds[y * w + lx] == siteBiome) hits++;
                    int rx = wrapX ? (x + 1) % w : x + 1;
                    if (rx < w && paintedSpecial[y * w + rx] && biomeIds[y * w + rx] == siteBiome) hits++;

                    if (hits >= 3)
                        pinholeFill.Add(cand);
                }

                for (int k = 0; k < pinholeFill.Count && paintedBuf.Count < remainingBudget; k++)
                {
                    int ni = pinholeFill[k];
                    string soilBase = terrain.BaseTiles[ni] == "soil_high" ? "soil_high" : "soil_low";
                    string suffix = soilBase == "soil_high" ? "_high" : "_low";
                    tileIds[ni] = $"{soilBase}:{siteBiome}{suffix}";
                    biomeIds[ni] = siteBiome;
                    frozen[ni] = false;
                    paintedSpecial[ni] = true;
                    paintedBuf.Add(ni);
                }
            }

            return paintedBuf.Count;
        }

        private static void TryExpandNeighbor(
            TerrainGrid terrain,
            string[] biomeIds,
            bool[] paintedSpecial,
            int[] visitStamp,
            int currentStamp,
            Dictionary<int, float> costMap,
            CostMinHeap heap,
            float curElev,
            float curCost,
            int nx,
            int ny,
            int w,
            string seedHostBiome,
            bool allowOverwritePermafrost,
            int siteSeed,
            float noiseScale,
            float maxCost)
        {
            int ni = ny * w + nx;
            if (!IsHabitableForSpecialSite(terrain, ni)) return;
            if (paintedSpecial[ni]) return;
            if (!allowOverwritePermafrost && biomeIds[ni] == "permafrost") return;

            float noise = FbmNoise01(nx, ny, siteSeed, noiseScale);
            float elevDiff = Math.Abs(terrain.ElevationKm[ni] - curElev);
            float biomeShift = string.Equals(biomeIds[ni], seedHostBiome, StringComparison.Ordinal) ? 0f : 1.75f;
            float stepCost = 0.45f + 2.35f * noise + elevDiff * 4.0f + biomeShift;
            float nextCost = curCost + stepCost;
            if (nextCost > maxCost) return;

            if (visitStamp[ni] != currentStamp || nextCost < costMap[ni])
            {
                visitStamp[ni] = currentStamp;
                costMap[ni] = nextCost;
                heap.Push(nextCost, ni);
            }
        }

        private static void AddPinholeCandidate(
            TerrainGrid terrain,
            string[] biomeIds,
            bool[] paintedSpecial,
            HashSet<int> candidates,
            int ni,
            bool allowOverwritePermafrost)
        {
            if (paintedSpecial[ni]) return;
            if (!IsHabitableForSpecialSite(terrain, ni)) return;
            if (!allowOverwritePermafrost && biomeIds[ni] == "permafrost") return;
            candidates.Add(ni);
        }

        private static bool IsWaterTile(string baseTile)
            => baseTile == "deep_ocean" || baseTile == "close_ocean" || baseTile == "shallow_waters";

        private static float EstimateTempFromLatitude(int y, int h, ImportSettings settings)
        {
            double latNorm = GetAbsoluteLatitudeDeg(y, h, settings) / 90.0; // 0 equator .. 1 pole
            return (float)(28.0 - latNorm * 45.0);
        }

        private static float FbmNoise01(int x, int y, int seed, float scale)
        {
            float warpScale = scale * 1.4f;
            float wx = (SmoothValueNoise01(x / warpScale, y / warpScale, seed + 101) - 0.5f) * scale * 0.55f;
            float wy = (SmoothValueNoise01(x / warpScale, y / warpScale, seed + 211) - 0.5f) * scale * 0.55f;
            float px = x + wx;
            float py = y + wy;
            float o1 = SmoothValueNoise01(px / scale, py / scale, seed);
            float o2 = SmoothValueNoise01(px / (scale * 0.5f), py / (scale * 0.5f), seed + 307);
            float o3 = SmoothValueNoise01(px / (scale * 0.25f), py / (scale * 0.25f), seed + 409);
            return o1 * 0.57f + o2 * 0.29f + o3 * 0.14f;
        }

        private static float SmoothValueNoise01(float fx, float fy, int seed)
        {
            int gx = (int)Math.Floor(fx);
            int gy = (int)Math.Floor(fy);
            float tx = SmoothStep01(fx - gx);
            float ty = SmoothStep01(fy - gy);
            float v00 = Hash01(gx, gy, seed);
            float v10 = Hash01(gx + 1, gy, seed);
            float v01 = Hash01(gx, gy + 1, seed);
            float v11 = Hash01(gx + 1, gy + 1, seed);
            float top = v00 + (v10 - v00) * tx;
            float bot = v01 + (v11 - v01) * tx;
            return top + (bot - top) * ty;
        }

        private static float SmoothStep01(float t) => t * t * (3f - 2f * t);

        internal static float DeterministicNoise01(int x, int y, int seed)
        {
            // Smooth-ish value hash blended over 4x4 cell blocks so borders look organic rather than noisy.
            int gx = x >> 2;
            int gy = y >> 2;
            float fx = (x & 3) / 4f;
            float fy = (y & 3) / 4f;
            float v00 = Hash01(gx, gy, seed);
            float v10 = Hash01(gx + 1, gy, seed);
            float v01 = Hash01(gx, gy + 1, seed);
            float v11 = Hash01(gx + 1, gy + 1, seed);
            float top = v00 + (v10 - v00) * fx;
            float bot = v01 + (v11 - v01) * fx;
            return top + (bot - top) * fy;
        }

        internal static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                int h = seed * 374761393 + x * 668265263 + y * 2147483647;
                h = (h ^ (h >> 13)) * 1274126177;
                h ^= h >> 16;
                return (h & 0x7FFFFFFF) / 2147483647f;
            }
        }

        private sealed class CostMinHeap
        {
            private float[] _costs;
            private int[] _indices;
            public int Count { get; private set; }

            public CostMinHeap(int initialCapacity)
            {
                int cap = Math.Max(16, initialCapacity);
                _costs = new float[cap];
                _indices = new int[cap];
            }

            public void Clear() => Count = 0;

            public void Push(float cost, int tileIndex)
            {
                if (Count == _costs.Length)
                {
                    int newCap = _costs.Length * 2;
                    Array.Resize(ref _costs, newCap);
                    Array.Resize(ref _indices, newCap);
                }

                int i = Count++;
                while (i > 0)
                {
                    int parent = (i - 1) >> 1;
                    if (_costs[parent] <= cost) break;
                    _costs[i] = _costs[parent];
                    _indices[i] = _indices[parent];
                    i = parent;
                }
                _costs[i] = cost;
                _indices[i] = tileIndex;
            }

            public void Pop(out float cost, out int tileIndex)
            {
                cost = _costs[0];
                tileIndex = _indices[0];
                Count--;
                if (Count == 0) return;

                float lastCost = _costs[Count];
                int lastIdx = _indices[Count];
                int i = 0;
                int half = Count >> 1;
                while (i < half)
                {
                    int child = (i << 1) + 1;
                    float childCost = _costs[child];
                    int right = child + 1;
                    if (right < Count && _costs[right] < childCost)
                    {
                        child = right;
                        childCost = _costs[right];
                    }
                    if (lastCost <= childCost) break;
                    _costs[i] = childCost;
                    _indices[i] = _indices[child];
                    i = child;
                }
                _costs[i] = lastCost;
                _indices[i] = lastIdx;
            }
        }
    }
}
