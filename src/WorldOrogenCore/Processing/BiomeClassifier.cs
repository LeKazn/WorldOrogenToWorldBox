using System;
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
    /// Maps World Orogen climate/biome/ice/geology layers into authentic WorldBox 0.51.2 tiles & top tiles.
    /// Note: Verified against WorldBox 0.51.2 TopTileLibrary/BiomeLibrary: Maple uses single 'p' ("maple_low" / "maple_high").
    /// Polar regions (ET/EF/ice-sheet) map to "permafrost_low"/"permafrost_high" so they do not melt in Age of Hope.
    /// </summary>
    public static class BiomeClassifier
    {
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

            var tileIds = new string[total];
            var biomeIds = new string[total];
            var frozen = new bool[total];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    string baseTile = terrain.BaseTiles[i];
                    bool isWater = IsWaterTile(baseTile);
                    bool isRiverOrLake = terrain.Rivers != null && terrain.Rivers.WaterKind[i] != RiverTileKind.None;

                    float elev = terrain.ElevationKm[i];
                    float? t = tempC != null ? tempC[i] : (float?)null;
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
                        bool freezeSea = settings.EnableSeaIce && !isRiverOrLake &&
                                         (sIce >= 0.5f || (sIce == 0f && seaIce == null && t.HasValue && t.Value <= -12f));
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

                    // Determine polar/snow flags
                    bool isKoppenPolar = kop == 29 /* ET */ || kop == 30 /* EF */ ||
                                         kop == 20 /* Dfd */ || kop == 24 /* Dsd */ || kop == 28 /* Dwd */;
                    bool isPolarIce = isKoppenPolar || iceSh >= settings.PolarPermafrostSnowThreshold ||
                                      (t.HasValue && t.Value <= -6f);
                    bool isSnowy = isPolarIce || snow >= 0.45f || elev >= settings.SnowLineKm + settings.SeaLevelOffsetKm ||
                                   (t.HasValue && t.Value <= 0f && elev >= settings.SoilHighMaxKm + settings.SeaLevelOffsetKm);

                    // High relief tiles (hills, mountains, summit)
                    if (baseTile == "summit")
                    {
                        tileIds[i] = isSnowy ? "summit:snow_summit" : "summit";
                        biomeIds[i] = isSnowy ? "snow" : "mountain";
                        frozen[i] = isSnowy;
                        continue;
                    }

                    if (baseTile == "mountains")
                    {
                        bool mtnSnow = isPolarIce || snow >= 0.55f || elev >= settings.SnowLineKm + settings.SeaLevelOffsetKm;
                        tileIds[i] = mtnSnow ? "mountains:snow_block" : "mountains";
                        biomeIds[i] = mtnSnow ? "snow" : "mountain";
                        frozen[i] = mtnSnow;
                        continue;
                    }

                    if (baseTile == "hills")
                    {
                        bool hillSnow = isPolarIce || snow >= 0.55f || (elev >= settings.SnowLineKm + settings.SeaLevelOffsetKm - 0.6);
                        tileIds[i] = hillSnow ? "hills:snow_hills" : "hills";
                        biomeIds[i] = hillSnow ? "snow" : "hills";
                        frozen[i] = hillSnow;
                        continue;
                    }

                    // Coastal sand beaches
                    if (baseTile == "sand" && terrain.IsCoastalSand[i])
                    {
                        if (isPolarIce)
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

                    // Determine biome key for soil_low / soil_high (and inland sand deserts)
                    string biomeKey = ResolveLandBiome(
                        x, y, w, h,
                        kop, t, p, ar, gs, elev, rock,
                        satelliteRgb, gemHotspots,
                        terrain.Rivers != null && terrain.Rivers.IsBank[i],
                        isPolarIce, settings);

                    if (biomeKey == "sand")
                    {
                        tileIds[i] = isPolarIce ? "sand:snow_sand" : "sand";
                        biomeIds[i] = isPolarIce ? "permafrost" : "sand";
                        frozen[i] = isPolarIce;
                    }
                    else
                    {
                        bool isHigh = baseTile == "soil_high";
                        string suffix = isHigh ? "_high" : "_low";
                        string soilBase = isHigh ? "soil_high" : "soil_low";
                        tileIds[i] = $"{soilBase}:{biomeKey}{suffix}";
                        biomeIds[i] = biomeKey;

                        if (biomeKey == "permafrost" || (isPolarIce && biomeKey != "infernal"))
                            frozen[i] = true;
                    }
                }
            }

            return new BiomeGrid(tileIds, biomeIds, frozen);
        }

        private static string ResolveLandBiome(
            int x, int y, int w, int h,
            byte kop,
            float? tempC,
            float? precipMm,
            float? aridity,
            float? growingMonths,
            float elevKm,
            byte rockIndex,
            byte[]? satelliteRgb,
            float[]? gemHotspots,
            bool isRiverBank,
            bool isPolarIce,
            ImportSettings settings)
        {
            if (isPolarIce)
                return "permafrost";

            // Thematic volcanic peak / crystal gem pocket overrides (disabled in realistic mode).
            if (settings.EnableThematicBiomes)
            {
                // Volcanic basalt (6) or andesite/rhyolite (7) at high upland elevation
                if ((rockIndex == 6 || rockIndex == 7) && elevKm >= settings.SoilHighMaxKm + settings.SeaLevelOffsetKm - 0.5)
                    return "infernal";

                // Top-grade gem hotspots
                int i = y * w + x;
                if (gemHotspots != null && gemHotspots[i] >= 0.88f)
                    return "crystal";
            }

            float noise = DeterministicNoise01(x, y, settings.Seed);

            // Priority 1: World Orogen Köppen class
            if (kop > 0 && kop < OrogenLayerCatalog.KoppenClasses.Length)
            {
                string code = OrogenLayerCatalog.KoppenClasses[kop].Code;
                return MapKoppenCode(code, tempC, precipMm, aridity, elevKm, isRiverBank, noise, settings);
            }

            // Priority 2: Derive biome from temperature + precipitation / aridity
            if (tempC.HasValue || precipMm.HasValue || aridity.HasValue)
            {
                float t = tempC ?? EstimateTempFromLatitude(y, h);
                float p = precipMm ?? 85f;
                float ar = aridity ?? (p / 75f);
                float gs = growingMonths ?? (t > 10f ? 8f : 3f);

                if (t <= -2f || gs <= 1.5f) return "permafrost";
                if (ar < 0.25f) return t >= 18f ? (settings.EnableThematicBiomes && ar < 0.12f ? "desert" : "sand") : "rocklands";
                if (ar < 0.55f) return t >= 18f ? "savanna" : "rocklands";
                if (t >= 20f && p >= 130f) return "jungle";
                if (t >= 18f) return "savanna";
                if (t < 6f) return "birch";
                if (t < 11f) return noise < 0.55f ? "birch" : "maple";
                if (p >= 220f && elevKm < 0.35f) return "swamp";
                if (settings.EnableThematicBiomes && ar >= 1.2f && ar <= 2.4f && noise > 0.72f)
                    return noise > 0.86f ? "clover" : "flower";
                return "grass";
            }

            // Priority 3: Satellite RGB heuristic
            if (satelliteRgb != null)
            {
                int o = (y * w + x) * 3;
                var (land, greenness, arid, snow) = ColourLayerDecoders.DecodeSatellitePixel(
                    satelliteRgb[o], satelliteRgb[o + 1], satelliteRgb[o + 2]);
                if (snow >= 0.45f) return "permafrost";
                if (!land) return "grass";
                if (arid >= 0.6f)
                    return Math.Abs((y / (double)Math.Max(1, h - 1)) - 0.5) < 0.28 ? "sand" : "rocklands";
                if (greenness >= 0.58f && Math.Abs((y / (double)Math.Max(1, h - 1)) - 0.5) < 0.18)
                    return "jungle";
                if (greenness >= 0.40f)
                {
                    double latDist = Math.Abs((y / (double)Math.Max(1, h - 1)) - 0.5) * 2.0;
                    if (latDist > 0.68) return noise < 0.6f ? "birch" : "maple";
                    return "grass";
                }
                return "savanna";
            }

            // Fallback: temperate grass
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
            switch (code)
            {
                case "Af":
                case "Am":
                    return "jungle";

                case "Aw":
                case "BSh":
                    return "savanna";

                case "BWh":
                    if (settings.EnableThematicBiomes && ((aridity.HasValue && aridity.Value < 0.12f) || (!aridity.HasValue && noise01 > 0.6f)))
                        return "desert"; // Arcane Desert in WorldBox 0.51.2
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
                case "Csa":
                case "Csb":
                    if (elevKm < 0.35 + settings.SeaLevelOffsetKm &&
                        ((precipMm.HasValue && precipMm.Value > 220f) || (isRiverBank && precipMm.HasValue && precipMm.Value > 170f)))
                        return "swamp";

                    if (settings.EnableThematicBiomes && noise01 > 0.78f && (!aridity.HasValue || aridity.Value > 0.8f))
                        return noise01 > 0.90f ? "clover" : "flower";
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

        private static bool IsWaterTile(string baseTile)
            => baseTile == "deep_ocean" || baseTile == "close_ocean" || baseTile == "shallow_waters";

        private static float EstimateTempFromLatitude(int y, int h)
        {
            double latNorm = Math.Abs((y / (double)Math.Max(1, h - 1)) - 0.5) * 2.0; // 0 equator .. 1 pole
            return (float)(28.0 - latNorm * 45.0);
        }

        private static float DeterministicNoise01(int x, int y, int seed)
        {
            // Smooth-ish value hash blended over 4x4 cell blocks so birch/maple borders look organic rather than noisy.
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
    }
}
