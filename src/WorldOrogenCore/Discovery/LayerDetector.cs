using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WorldOrogenCore.IO;

namespace WorldOrogenCore.Discovery
{
    public sealed class DetectedLayer
    {
        public DetectedLayer(
            string relativePath,
            string fileName,
            LayerFamily family,
            LayerKind kind,
            LayerVariant variant,
            SeasonKind season,
            int width,
            int height,
            byte bitDepth,
            byte colorType,
            long sizeBytes,
            string? metalKey = null,
            DataScale? customScale = null)
        {
            RelativePath = relativePath;
            FileName = fileName;
            Family = family;
            Kind = kind;
            Variant = variant;
            Season = season;
            Width = width;
            Height = height;
            BitDepth = bitDepth;
            ColorType = colorType;
            SizeBytes = sizeBytes;
            MetalKey = metalKey;
            CustomScale = customScale;
        }

        public string RelativePath { get; }
        public string FileName { get; }
        public LayerFamily Family { get; }
        public LayerKind Kind { get; }
        public LayerVariant Variant { get; }
        public SeasonKind Season { get; }
        public int Width { get; }
        public int Height { get; }
        public byte BitDepth { get; }
        public byte ColorType { get; }
        public long SizeBytes { get; }
        public string? MetalKey { get; }
        public DataScale? CustomScale { get; }

        public bool IsRepresentable => OrogenLayerCatalog.IsRepresentable(Family);
        public bool IsRaster => Width > 0 && Height > 0;
        public DataScale? EffectiveScale => CustomScale ?? OrogenLayerCatalog.GetDefaultScale(Kind);

        public int PriorityScore => Variant switch
        {
            LayerVariant.Data16Bit => 300,
            LayerVariant.Data8Bit => 200,
            LayerVariant.VectorData => 150,
            LayerVariant.Colour => 100,
            _ => 0
        };
    }

    public sealed class DetectedExportManifest
    {
        public DetectedExportManifest(
            string sourcePath,
            string displayName,
            OrogenReadmeInfo? readme,
            IReadOnlyList<DetectedLayer> allLayers,
            IReadOnlyList<SeasonKind> availableSeasons,
            SeasonKind preferredSeason,
            int primaryWidth,
            int primaryHeight,
            IReadOnlyList<string> discoveryWarnings)
        {
            SourcePath = sourcePath;
            DisplayName = displayName;
            Readme = readme;
            AllLayers = allLayers;
            AvailableSeasons = availableSeasons;
            PreferredSeason = preferredSeason;
            PrimaryWidth = primaryWidth;
            PrimaryHeight = primaryHeight;
            DiscoveryWarnings = discoveryWarnings;
        }

        public string SourcePath { get; }
        public string DisplayName { get; }
        public OrogenReadmeInfo? Readme { get; }
        public IReadOnlyList<DetectedLayer> AllLayers { get; }
        public IReadOnlyList<SeasonKind> AvailableSeasons { get; }
        public SeasonKind PreferredSeason { get; }
        public int PrimaryWidth { get; }
        public int PrimaryHeight { get; }
        public IReadOnlyList<string> DiscoveryWarnings { get; }

        public IEnumerable<DetectedLayer> RepresentableLayers => AllLayers.Where(l => l.IsRepresentable);
        public IEnumerable<DetectedLayer> IgnoredLayers => AllLayers.Where(l => !l.IsRepresentable);

        /// <summary>
        /// Selects the highest-priority layer of the given kind for the active season (respecting disabled entry overrides).
        /// </summary>
        public DetectedLayer? PickBest(LayerKind kind, SeasonKind season, ISet<string>? disabledPaths = null)
        {
            return AllLayers
                .Where(l => l.Kind == kind && (disabledPaths == null || !disabledPaths.Contains(l.RelativePath)))
                .OrderByDescending(l => SeasonRank(l.Season, season))
                .ThenByDescending(l => l.PriorityScore)
                .ThenByDescending(l => (long)l.Width * l.Height)
                .FirstOrDefault();
        }

        public IReadOnlyList<DetectedLayer> PickAllDepositMasks(ISet<string>? disabledPaths = null)
        {
            return AllLayers
                .Where(l => l.Kind == LayerKind.DepositMetal && (disabledPaths == null || !disabledPaths.Contains(l.RelativePath)))
                .OrderByDescending(l => l.PriorityScore)
                .ThenBy(l => l.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static int SeasonRank(SeasonKind actual, SeasonKind desired)
        {
            if (actual == desired) return 4;
            if (actual == SeasonKind.None) return 3;
            if (actual == SeasonKind.Year) return 2;
            if (actual == SeasonKind.January) return 1;
            return 0;
        }
    }

    /// <summary>
    /// Scans a World Orogen export (folder, ZIP, or single PNG), reads README.txt and PNG headers only (fast!),
    /// detects Data vs Colour variants and seasonal layers, and classifies representable vs ignored layers.
    /// </summary>
    public static class LayerDetector
    {
        private static readonly HashSet<string> MetalIds = new HashSet<string>(
            OrogenLayerCatalog.Metals.Select(m => m.Id),
            StringComparer.OrdinalIgnoreCase);

        private static readonly Regex AgeDepositRegex = new Regex(
            @"(?:^|[-_])age[-_](stone|copper|bronze|iron|industrial|fuel|gems|building)[-_]([a-z0-9-]+?)(?:[-_]data)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex DepositMetalRegex = new Regex(
            @"(?:^|[-_])deposits[-_](lead[-_]zinc|oil[-_]gas|[a-z0-9]+)(?:[-_]data)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static DetectedExportManifest Detect(IExportSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            OrogenReadmeInfo? readme = null;
            var warnings = new List<string>();
            var layers = new List<DetectedLayer>();

            var readmeEntry = source.Entries.FirstOrDefault(e =>
                string.Equals(e.FileName, "README.txt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.FileName, "readme.md", StringComparison.OrdinalIgnoreCase));

            if (readmeEntry != null)
            {
                try
                {
                    using (var s = source.OpenEntry(readmeEntry.RelativePath))
                    {
                        readme = ReadmeParser.Parse(s);
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"Failed to parse {readmeEntry.FileName}: {ex.Message}");
                }
            }

            foreach (var entry in source.Entries)
            {
                if (entry.Extension == ".png")
                {
                    PngHeader header;
                    try
                    {
                        using (var s = source.OpenEntry(entry.RelativePath))
                        {
                            header = StreamingPngDecoder.ReadHeader(s);
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Skipping unreadable PNG '{entry.RelativePath}': {ex.Message}");
                        continue;
                    }

                    string stem = Path.GetFileNameWithoutExtension(entry.FileName);
                    var (family, kind, metalKey) = ClassifyFileName(stem, entry.Extension);
                    SeasonKind season = DetectSeason(stem);
                    LayerVariant variant = DetectVariant(stem, header);

                    DataScale? customScale = null;
                    if (readme != null && readme.Files.TryGetValue(entry.FileName, out var scaleInfo) && scaleInfo.HasScale)
                    {
                        customScale = new DataScale(scaleInfo.MinValue!.Value, scaleInfo.MaxValue!.Value, scaleInfo.Unit ?? string.Empty);
                    }

                    layers.Add(new DetectedLayer(
                        entry.RelativePath,
                        entry.FileName,
                        family,
                        kind,
                        variant,
                        season,
                        header.Width,
                        header.Height,
                        header.BitDepth,
                        header.ColorType,
                        entry.SizeBytes,
                        metalKey,
                        customScale));
                }
                else if (entry.Extension == ".geojson")
                {
                    string stem = Path.GetFileNameWithoutExtension(entry.FileName);
                    if (stem.IndexOf("district", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        layers.Add(new DetectedLayer(
                            entry.RelativePath, entry.FileName,
                            LayerFamily.GeologyDistricts, LayerKind.DistrictsGeoJson,
                            LayerVariant.VectorData, SeasonKind.None,
                            0, 0, 0, 0, entry.SizeBytes));
                    }
                }
                else if (entry.Extension == ".csv")
                {
                    string stem = Path.GetFileNameWithoutExtension(entry.FileName);
                    if (stem.IndexOf("district", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        layers.Add(new DetectedLayer(
                            entry.RelativePath, entry.FileName,
                            LayerFamily.GeologyDistricts, LayerKind.DistrictsCsv,
                            LayerVariant.VectorData, SeasonKind.None,
                            0, 0, 0, 0, entry.SizeBytes));
                    }
                }
                else if (entry.Extension == ".md" && entry.FileName.IndexOf("atlas", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    layers.Add(new DetectedLayer(
                        entry.RelativePath, entry.FileName,
                        LayerFamily.Ignored, LayerKind.ResourceAtlas,
                        LayerVariant.VectorData, SeasonKind.None,
                        0, 0, 0, 0, entry.SizeBytes));
                }
            }

            // Available seasons ordered Year -> January -> July
            var seasonSet = layers
                .Where(l => l.IsRepresentable && l.Season != SeasonKind.None)
                .Select(l => l.Season)
                .Distinct()
                .OrderBy(s => s == SeasonKind.Year ? 0 : s == SeasonKind.January ? 1 : 2)
                .ToList();

            SeasonKind preferredSeason = seasonSet.Count > 0 ? seasonSet[0] : SeasonKind.Year;

            // Primary source resolution: highest-pixel-count representable raster (preferring relief/biome).
            var primaryRaster = layers
                .Where(l => l.IsRepresentable && l.IsRaster)
                .OrderByDescending(l => (long)l.Width * l.Height)
                .ThenByDescending(l => l.Family == LayerFamily.Relief ? 1 : 0)
                .FirstOrDefault();

            int primaryW = primaryRaster?.Width ?? readme?.Width ?? 0;
            int primaryH = primaryRaster?.Height ?? readme?.Height ?? 0;

            return new DetectedExportManifest(
                source.SourcePath,
                source.DisplayName,
                readme,
                layers,
                seasonSet,
                preferredSeason,
                primaryW,
                primaryH,
                warnings);
        }

        private static SeasonKind DetectSeason(string stem)
        {
            string lower = "-" + stem.ToLowerInvariant().Replace('_', '-') + "-";
            if (lower.Contains("-year-")) return SeasonKind.Year;
            if (lower.Contains("-jan-") || lower.Contains("-january-")) return SeasonKind.January;
            if (lower.Contains("-jul-") || lower.Contains("-july-")) return SeasonKind.July;
            return SeasonKind.None;
        }

        private static LayerVariant DetectVariant(string stem, PngHeader header)
        {
            string lower = stem.ToLowerInvariant().Replace('_', '-');
            bool looksLikeData = lower.EndsWith("-data") || lower.Contains("-data-") ||
                                 lower.EndsWith("-index") || lower.Contains("-index-") ||
                                 lower.Contains("heightmap") || lower.Contains("landmask");

            if (header.IsGrayscale && header.BitDepth == 16)
                return LayerVariant.Data16Bit;
            if (header.IsGrayscale && header.BitDepth <= 8)
                return LayerVariant.Data8Bit;
            if (looksLikeData && header.BitDepth == 16)
                return LayerVariant.Data16Bit;
            return LayerVariant.Colour;
        }

        private static (LayerFamily Family, LayerKind Kind, string? MetalKey) ClassifyFileName(string stem, string ext)
        {
            string lower = stem.ToLowerInvariant().Replace('_', '-');

            // Strip trailing "-data" token for easier pattern matching, while keeping full lower for regexes.
            // Check explicit ignored layers first so substring collisions don't misclassify (e.g. satelliteClouds vs satellite, farmSeason vs growing).
            if (ContainsToken(lower, "satelliteclouds") || ContainsToken(lower, "satellite-clouds"))
                return (LayerFamily.Ignored, LayerKind.SatelliteClouds, null);
            if (ContainsToken(lower, "clouds"))
                return (LayerFamily.Ignored, LayerKind.Clouds, null);
            if (ContainsToken(lower, "farmland") || ContainsToken(lower, "farm-land"))
                return (LayerFamily.Ignored, LayerKind.Farmland, null);
            if (ContainsToken(lower, "farmstaple") || ContainsToken(lower, "staple"))
                return (LayerFamily.Ignored, LayerKind.StapleFood, null);
            if (ContainsToken(lower, "farmlife") || ContainsToken(lower, "lifestyle"))
                return (LayerFamily.Ignored, LayerKind.Lifestyle, null);
            if (ContainsToken(lower, "farmpeople") || ContainsToken(lower, "people"))
                return (LayerFamily.Ignored, LayerKind.People, null);
            if (ContainsToken(lower, "farmsoil") || ContainsToken(lower, "soil"))
                return (LayerFamily.Ignored, LayerKind.Soil, null);
            if (ContainsToken(lower, "farmseason") || ContainsToken(lower, "farm-season"))
                return (LayerFamily.Ignored, LayerKind.FarmGrowingSeason, null);
            if (ContainsToken(lower, "temprange") || ContainsToken(lower, "temp-range"))
                return (LayerFamily.Ignored, LayerKind.TempRange, null);
            if (ContainsToken(lower, "rainshadow") || ContainsToken(lower, "rain-shadow"))
                return (LayerFamily.Ignored, LayerKind.RainShadow, null);
            if (ContainsToken(lower, "rainseason") || ContainsToken(lower, "rain-season"))
                return (LayerFamily.Ignored, LayerKind.RainSeasonality, null);
            if (ContainsToken(lower, "pressure"))
                return (LayerFamily.Ignored, LayerKind.Pressure, null);
            if (ContainsToken(lower, "wind"))
                return (LayerFamily.Ignored, LayerKind.Wind, null);
            if (ContainsToken(lower, "currents"))
                return (LayerFamily.Ignored, LayerKind.OceanCurrents, null);
            if (ContainsToken(lower, "upwelling"))
                return (LayerFamily.Ignored, LayerKind.Upwelling, null);
            if (ContainsToken(lower, "hillshade"))
                return (LayerFamily.Ignored, LayerKind.Hillshade, null);
            if (ContainsToken(lower, "plates") || ContainsToken(lower, "plateid"))
                return (LayerFamily.Ignored, LayerKind.Plates, null);

            // Geology: age-* resource masks (e.g. age-fuel-wood-data, age-stone-obsidian-data, age-gems-diamonds-data)
            var ageMatch = AgeDepositRegex.Match(lower);
            if (ageMatch.Success)
            {
                string ageId = ageMatch.Groups[1].Value;
                string resId = ageMatch.Groups[2].Value;
                if (string.Equals(resId, "wood", StringComparison.OrdinalIgnoreCase))
                    return (LayerFamily.ClimateBiome, LayerKind.WoodDeposit, "wood");
                if (resId == "potential" || resId == "year" || resId == "jan" || resId == "jul")
                    return (LayerFamily.Ignored, LayerKind.IgnoredDeposit, null);

                string key = $"age-{ageId}-{resId}";
                if (Processing.DepositClassifier.MapResourceToMineral(key).HasValue)
                    return (LayerFamily.GeologyDeposits, LayerKind.DepositMetal, key);
                return (LayerFamily.Ignored, LayerKind.IgnoredDeposit, null);
            }

            // Geology: deposits-<metal> masks (e.g. deposits-gold-data, deposits-lead-zinc-data, deposits-wood-data)
            var depMatch = DepositMetalRegex.Match(lower);
            if (depMatch.Success)
            {
                string metal = depMatch.Groups[1].Value;
                if (string.Equals(metal, "wood", StringComparison.OrdinalIgnoreCase))
                    return (LayerFamily.ClimateBiome, LayerKind.WoodDeposit, "wood");
                if (MetalIds.Contains(metal) || ContainsToken(lower, "data"))
                {
                    if (Processing.DepositClassifier.MapResourceToMineral(metal).HasValue)
                        return (LayerFamily.GeologyDeposits, LayerKind.DepositMetal, metal);
                    return (LayerFamily.Ignored, LayerKind.IgnoredDeposit, null);
                }
            }

            // Standalone wood / timber mask
            if (ContainsToken(lower, "wood") || ContainsToken(lower, "timber"))
                return (LayerFamily.ClimateBiome, LayerKind.WoodDeposit, "wood");

            // Standalone combined deposits colour overview fallback
            if (ContainsToken(lower, "deposits"))
                return (LayerFamily.GeologyDeposits, LayerKind.DepositsCombined, null);

            if (ContainsToken(lower, "rocks") || ContainsToken(lower, "rockindex") || ContainsToken(lower, "rock-index"))
                return (LayerFamily.GeologyRocks, LayerKind.Rocks, null);

            // Relief
            if (ContainsToken(lower, "landheightmap") || ContainsToken(lower, "land-heightmap") || ContainsToken(lower, "land-height"))
                return (LayerFamily.Relief, LayerKind.LandHeightmap, null);
            if (ContainsToken(lower, "heightmap") || ContainsToken(lower, "elevation") || ContainsToken(lower, "height"))
                return (LayerFamily.Relief, LayerKind.Heightmap, null);
            if (ContainsToken(lower, "landmask") || ContainsToken(lower, "land-mask"))
                return (LayerFamily.Relief, LayerKind.LandMask, null);
            if (ContainsToken(lower, "colormap") || ContainsToken(lower, "colourmap") || ContainsToken(lower, "color-map") || ContainsToken(lower, "terrain"))
                return (LayerFamily.Relief, LayerKind.ColorMap, null);

            // Rivers & lakes
            if (ContainsToken(lower, "rivers") || ContainsToken(lower, "river"))
                return (LayerFamily.Rivers, LayerKind.Rivers, null);

            // Climate / Biome
            if (ContainsToken(lower, "koppen"))
                return (LayerFamily.ClimateBiome, LayerKind.Koppen, null);
            if (ContainsToken(lower, "satellite"))
                return (LayerFamily.ClimateBiome, LayerKind.Satellite, null);

            // Ice & Snow (check before temperature/generic words)
            if (ContainsToken(lower, "sea-ice") || ContainsToken(lower, "seaice"))
                return (LayerFamily.IceSnow, LayerKind.SeaIce, null);
            if (ContainsToken(lower, "ice-sheet") || ContainsToken(lower, "icesheet"))
                return (LayerFamily.IceSnow, LayerKind.IceSheet, null);
            if (ContainsToken(lower, "snow"))
                return (LayerFamily.IceSnow, LayerKind.SnowCover, null);
            if (ContainsToken(lower, "ice"))
                return (LayerFamily.IceSnow, LayerKind.IceCombined, null);

            // Climate scalars
            if (ContainsToken(lower, "temperature") || ContainsToken(lower, "temp"))
                return (LayerFamily.ClimateScalar, LayerKind.Temperature, null);
            if (ContainsToken(lower, "precip") || ContainsToken(lower, "precipitation") || ContainsToken(lower, "rain"))
                return (LayerFamily.ClimateScalar, LayerKind.Precipitation, null);
            if (ContainsToken(lower, "aridity"))
                return (LayerFamily.ClimateScalar, LayerKind.Aridity, null);
            if (ContainsToken(lower, "growing"))
                return (LayerFamily.ClimateScalar, LayerKind.GrowingSeason, null);

            // Bare age-* overview images (e.g. orogen-age-gems.png) are not directly mapped.
            if (lower.Contains("age-"))
                return (LayerFamily.Ignored, LayerKind.IgnoredDeposit, null);

            return (LayerFamily.Ignored, LayerKind.Unknown, null);
        }

        private static bool ContainsToken(string hyphenLower, string token)
        {
            string padded = "-" + hyphenLower + "-";
            return padded.Contains("-" + token + "-");
        }
    }
}
