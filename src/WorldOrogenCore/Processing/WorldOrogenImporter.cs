using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;
using WorldOrogenCore.Output;

namespace WorldOrogenCore.Processing
{
    /// <summary>
    /// High-level entry point orchestrating inspection, validation, streaming banded resampling,
    /// river preservation, terrain/biome/deposit/flora/fauna classification, and blueprint creation.
    /// </summary>
    public static class WorldOrogenImporter
    {
        public static DetectedExportManifest Inspect(string sourcePath)
        {
            using (var source = ExportSourceFactory.Open(sourcePath))
            {
                return LayerDetector.Detect(source);
            }
        }

        public static WorldBlueprint BuildBlueprint(
            string sourcePath,
            ImportSettings settings,
            IProgress<ImportProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            using (var source = ExportSourceFactory.Open(sourcePath))
            {
                progress?.Report(new ImportProgress(0.02f, "Inspecting World Orogen export..."));
                var manifest = LayerDetector.Detect(source);

                var validation = EquirectangularValidator.ValidateTargetSize(
                    manifest,
                    settings.WidthChunks,
                    settings.HeightChunks,
                    settings.CropMinU,
                    settings.CropMaxU,
                    settings.CropMinV,
                    settings.CropMaxV);

                if (!validation.IsValid)
                {
                    var errors = string.Join(" ", validation.Issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => i.Message));
                    throw new InvalidOperationException($"Validation failed: {errors}");
                }

                int w = settings.WidthTiles;
                int h = settings.HeightTiles;
                int total = w * h;
                var disabled = settings.DisabledEntryPaths;
                var season = settings.Season;

                var stats = new BlueprintStats { TotalTiles = total };
                foreach (var issue in validation.Issues)
                {
                    if (issue.Severity == ValidationSeverity.Warning)
                        stats.Warnings.Add(issue.Message);
                }
                foreach (var ign in manifest.IgnoredLayers)
                    stats.IgnoredLayersSummary.Add($"{ign.FileName} ({ign.Kind})");

                // ── 1. Relief layers ──
                HeightmapResampleResult? heightmapRes = null;
                float[]? landHeightKm = null;
                float[]? landHeightFrac = null;
                float[]? landMask01 = null;
                bool[]? fallbackIsLand = null;
                float[]? fallbackElevKm = null;

                var hmLayer = manifest.PickBest(LayerKind.Heightmap, season, disabled);
                var lhmLayer = manifest.PickBest(LayerKind.LandHeightmap, season, disabled);
                var lmLayer = manifest.PickBest(LayerKind.LandMask, season, disabled);
                var cmLayer = manifest.PickBest(LayerKind.ColorMap, season, disabled);

                if (hmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.10f, $"Reading {hmLayer.FileName}..."));
                    using (var s = source.OpenEntry(hmLayer.RelativePath))
                    {
                        heightmapRes = BandedResampler.ResampleHeightmap(
                            s, w, h, hmLayer.EffectiveScale ?? OrogenLayerCatalog.HeightmapScale, settings, null, ct);
                    }
                    stats.ActiveLayersSummary.Add($"Relief: {hmLayer.FileName} ({hmLayer.Variant})");

                    if (lmLayer != null && Math.Abs(settings.SeaLevelOffsetKm) < 0.0005)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new ImportProgress(0.13f, $"Reading {lmLayer.FileName}..."));
                        using (var s = source.OpenEntry(lmLayer.RelativePath))
                        {
                            landMask01 = BandedResampler.ResampleContinuousScalar(
                                s, w, h, OrogenLayerCatalog.UnitFractionScale, settings, false, null, ct);
                        }
                        stats.ActiveLayersSummary.Add($"Coast mask: {lmLayer.FileName} ({lmLayer.Variant})");
                    }
                }
                else if (lhmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.10f, $"Reading {lhmLayer.FileName}..."));
                    landHeightFrac = new float[total];
                    using (var s = source.OpenEntry(lhmLayer.RelativePath))
                    {
                        landHeightKm = BandedResampler.ResampleContinuousScalar(
                            s, w, h, lhmLayer.EffectiveScale ?? OrogenLayerCatalog.LandHeightmapScale, settings, true, landHeightFrac, ct);
                    }
                    stats.ActiveLayersSummary.Add($"Relief: {lhmLayer.FileName} ({lhmLayer.Variant})");
                }
                else if (lmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.10f, $"Reading {lmLayer.FileName}..."));
                    using (var s = source.OpenEntry(lmLayer.RelativePath))
                    {
                        landMask01 = BandedResampler.ResampleContinuousScalar(
                            s, w, h, OrogenLayerCatalog.UnitFractionScale, settings, false, null, ct);
                    }
                    stats.ActiveLayersSummary.Add($"Relief mask: {lmLayer.FileName} ({lmLayer.Variant})");
                }

                // ColorMap fallback if no Data relief layer exists (also captures river hints)
                RiverCellMetrics[]? riverMetrics = null;
                if (heightmapRes == null && landHeightKm == null && landMask01 == null && cmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.15f, $"Reading {cmLayer.FileName}..."));
                    byte[] cmRgb;
                    using (var s = source.OpenEntry(cmLayer.RelativePath))
                        cmRgb = BandedResampler.ResampleRgbMean(s, w, h, settings, ct);

                    fallbackIsLand = new bool[total];
                    fallbackElevKm = new float[total];
                    var cmRivers = new RiverCellMetrics[total];
                    bool foundCmRiver = false;

                    for (int i = 0; i < total; i++)
                    {
                        var (isLand, elev, isRiver) = ColourLayerDecoders.DecodeColorMapPixel(
                            cmRgb[i * 3], cmRgb[i * 3 + 1], cmRgb[i * 3 + 2]);
                        fallbackIsLand[i] = isLand;
                        fallbackElevKm[i] = elev;
                        if (isRiver)
                        {
                            cmRivers[i].MaxAlpha = 0.85f;
                            cmRivers[i].WaterPixelFraction = 0.4f;
                            cmRivers[i].PermanentWeight = 1f;
                            foundCmRiver = true;
                        }
                    }

                    if (foundCmRiver) riverMetrics = cmRivers;
                    stats.ActiveLayersSummary.Add($"Relief fallback: {cmLayer.FileName} (Colour)");
                }

                // ── 2. Rivers & Lakes ──
                var riverLayer = manifest.PickBest(LayerKind.Rivers, season, disabled);
                if (riverLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.24f, $"Reading {riverLayer.FileName}..."));
                    using (var s = source.OpenEntry(riverLayer.RelativePath))
                        riverMetrics = BandedResampler.ResampleRiverMetrics(s, w, h, settings, ct);
                    stats.ActiveLayersSummary.Add($"Rivers: {riverLayer.FileName} ({riverLayer.Variant})");
                }

                // ── 3. Climate / Biomes (Köppen, Satellite, Temperature, Precip, Aridity, Growing) ──
                byte[]? koppenIndices = null;
                float[]? koppenLandFrac = null;
                var koppenLayer = manifest.PickBest(LayerKind.Koppen, season, disabled);
                if (koppenLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.34f, $"Reading {koppenLayer.FileName}..."));
                    Func<byte, byte, byte, byte, byte>? classifier =
                        koppenLayer.Variant == LayerVariant.Colour
                            ? (Func<byte, byte, byte, byte, byte>)((r, g, b, _) => ColourLayerDecoders.DecodeKoppenRgb(r, g, b))
                            : null;
                    CategoricalResampleResult res;
                    using (var s = source.OpenEntry(koppenLayer.RelativePath))
                        res = BandedResampler.ResampleCategoricalIndex(s, w, h, OrogenLayerCatalog.KoppenClasses.Length, classifier, settings, ct);
                    koppenIndices = res.Classes;
                    koppenLandFrac = new float[total];
                    for (int i = 0; i < total; i++) koppenLandFrac[i] = 1f - res.SeaFraction[i];
                    stats.ActiveLayersSummary.Add($"Biomes: {koppenLayer.FileName} ({koppenLayer.Variant})");

                    if (heightmapRes == null && landHeightKm == null && landMask01 == null && fallbackIsLand == null)
                    {
                        fallbackIsLand = new bool[total];
                        for (int i = 0; i < total; i++) fallbackIsLand[i] = res.SeaFraction[i] < 0.55f;
                    }
                }

                byte[]? satelliteRgb = null;
                var satLayer = manifest.PickBest(LayerKind.Satellite, season, disabled);
                if (satLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.42f, $"Reading {satLayer.FileName}..."));
                    using (var s = source.OpenEntry(satLayer.RelativePath))
                        satelliteRgb = BandedResampler.ResampleRgbMean(s, w, h, settings, ct);
                    stats.ActiveLayersSummary.Add($"Satellite: {satLayer.FileName} ({satLayer.Season})");

                    if (heightmapRes == null && landHeightKm == null && landMask01 == null && fallbackIsLand == null)
                    {
                        fallbackIsLand = new bool[total];
                        for (int i = 0; i < total; i++)
                        {
                            var (land, _, _, _) = ColourLayerDecoders.DecodeSatellitePixel(
                                satelliteRgb[i * 3], satelliteRgb[i * 3 + 1], satelliteRgb[i * 3 + 2]);
                            fallbackIsLand[i] = land;
                        }
                    }
                }

                float[]? tempC = ReadScalarIfData(source, manifest, LayerKind.Temperature, season, disabled, w, h, settings, stats, "Temperature", progress, 0.48f, ct);
                float[]? precipMm = ReadScalarIfData(source, manifest, LayerKind.Precipitation, season, disabled, w, h, settings, stats, "Precipitation", progress, 0.53f, ct);
                float[]? aridity = ReadScalarIfData(source, manifest, LayerKind.Aridity, season, disabled, w, h, settings, stats, "Aridity", progress, 0.57f, ct);
                float[]? growing = ReadScalarIfData(source, manifest, LayerKind.GrowingSeason, season, disabled, w, h, settings, stats, "GrowingSeason", progress, 0.60f, ct);

                float[]? woodCover = null;
                var woodLayer = manifest.PickBest(LayerKind.WoodDeposit, season, disabled);
                if (woodLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.62f, $"Reading {woodLayer.FileName}..."));
                    using (var s = source.OpenEntry(woodLayer.RelativePath))
                    {
                        woodCover = woodLayer.Variant == LayerVariant.Colour
                            ? BandedResampler.ResampleMaxRichness(s, w, h, settings, ct)
                            : BandedResampler.ResampleContinuousScalar(s, w, h, OrogenLayerCatalog.UnitFractionScale, settings, false, null, ct);
                    }
                    stats.ActiveLayersSummary.Add($"Wood cover: {woodLayer.FileName} ({woodLayer.Variant})");
                }

                // ── 4. Ice & Snow ──
                float[]? iceSheet = ReadScalarIfData(source, manifest, LayerKind.IceSheet, season, disabled, w, h, settings, stats, "IceSheet", progress, 0.64f, ct);
                float[]? snowCover = ReadScalarIfData(source, manifest, LayerKind.SnowCover, season, disabled, w, h, settings, stats, "SnowCover", progress, 0.67f, ct);
                float[]? seaIce = ReadScalarIfData(source, manifest, LayerKind.SeaIce, season, disabled, w, h, settings, stats, "SeaIce", progress, 0.70f, ct);

                if (iceSheet == null && snowCover == null)
                {
                    var iceColour = manifest.PickBest(LayerKind.IceCombined, season, disabled);
                    if (iceColour != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        using (var s = source.OpenEntry(iceColour.RelativePath))
                        {
                            byte[] iceRgb = BandedResampler.ResampleRgbMean(s, w, h, settings, ct);
                            snowCover = new float[total];
                            for (int i = 0; i < total; i++)
                                snowCover[i] = ColourLayerDecoders.DecodeIceColourFraction(iceRgb[i * 3], iceRgb[i * 3 + 1], iceRgb[i * 3 + 2], 255);
                        }
                        stats.ActiveLayersSummary.Add($"Ice (Colour): {iceColour.FileName}");
                    }
                }

                // De-dilute World Orogen land-only / sea-only scalars exported as 0/NaN across coastlines.
                float[]? zeroKmLandFrac = landMask01
                    ?? (Math.Abs(settings.SeaLevelOffsetKm) < 0.0005 ? heightmapRes?.LandFraction : null)
                    ?? landHeightFrac
                    ?? koppenLandFrac;
                if (zeroKmLandFrac != null)
                {
                    if (aridity != null) BandedResampler.CorrectLandMaskedScalar(aridity, zeroKmLandFrac, 5f);
                    if (growing != null) BandedResampler.CorrectLandMaskedScalar(growing, zeroKmLandFrac, 12f);
                    if (woodCover != null) BandedResampler.CorrectLandMaskedScalar(woodCover, zeroKmLandFrac, 1f);
                    if (iceSheet != null) BandedResampler.CorrectLandMaskedScalar(iceSheet, zeroKmLandFrac, 1f);
                    if (snowCover != null) BandedResampler.CorrectLandMaskedScalar(snowCover, zeroKmLandFrac, 1f);
                    if (seaIce != null) BandedResampler.CorrectSeaMaskedScalar(seaIce, zeroKmLandFrac, 1f);
                }
                koppenLandFrac = null;

                // ── 5. Geology: Rocks, Deposit Masks, Districts ──
                byte[]? rockIndices = null;
                var rockLayer = manifest.PickBest(LayerKind.Rocks, season, disabled);
                if (rockLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(0.74f, $"Reading {rockLayer.FileName}..."));
                    Func<byte, byte, byte, byte, byte>? rockClass =
                        rockLayer.Variant == LayerVariant.Colour
                            ? (Func<byte, byte, byte, byte, byte>)((r, g, b, _) => ColourLayerDecoders.DecodeRockRgb(r, g, b))
                            : null;
                    CategoricalResampleResult res;
                    using (var s = source.OpenEntry(rockLayer.RelativePath))
                        res = BandedResampler.ResampleCategoricalIndex(s, w, h, OrogenLayerCatalog.RockTypes.Length, rockClass, settings, ct);
                    rockIndices = res.Classes;
                    stats.ActiveLayersSummary.Add($"Rocks: {rockLayer.FileName} ({rockLayer.Variant})");

                    if (heightmapRes == null && landHeightKm == null && landMask01 == null && fallbackIsLand == null)
                    {
                        fallbackIsLand = new bool[total];
                        for (int i = 0; i < total; i++) fallbackIsLand[i] = res.SeaFraction[i] < 0.55f;
                    }
                }

                var depositMasks = new Dictionary<MineralKind, float[]>();
                float[]? volcanicMask = null;
                var metalLayers = manifest.PickAllDepositMasks(disabled);
                if (metalLayers.Count > 0)
                {
                    progress?.Report(new ImportProgress(0.78f, $"Reading {metalLayers.Count} deposit masks..."));
                    foreach (var ml in metalLayers)
                    {
                        ct.ThrowIfCancellationRequested();
                        string resKey = ml.MetalKey ?? ml.FileName;
                        MineralKind? kind = DepositClassifier.MapResourceToMineral(resKey);
                        bool isVolcanic = DepositClassifier.IsVolcanicResource(resKey);
                        if (!kind.HasValue && !isVolcanic) continue;

                        float[] mask;
                        using (var s = source.OpenEntry(ml.RelativePath))
                            mask = BandedResampler.ResampleMaxRichness(s, w, h, settings, ct);

                        if (isVolcanic)
                        {
                            if (volcanicMask == null)
                            {
                                volcanicMask = new float[total];
                                Array.Copy(mask, volcanicMask, Math.Min(total, mask.Length));
                            }
                            else
                            {
                                for (int i = 0; i < total; i++)
                                    if (mask[i] > volcanicMask[i]) volcanicMask[i] = mask[i];
                            }
                        }

                        if (!kind.HasValue) continue;

                        if (!depositMasks.TryGetValue(kind.Value, out float[]? existing))
                        {
                            depositMasks[kind.Value] = mask;
                        }
                        else
                        {
                            for (int i = 0; i < total; i++)
                                if (mask[i] > existing[i]) existing[i] = mask[i];
                        }
                    }
                    stats.ActiveLayersSummary.Add($"Deposits: {metalLayers.Count} mask(s)");
                }
                else
                {
                    var depColour = manifest.PickBest(LayerKind.DepositsCombined, season, disabled);
                    if (depColour != null && depColour.Variant == LayerVariant.Colour)
                    {
                        ct.ThrowIfCancellationRequested();
                        using (var s = source.OpenEntry(depColour.RelativePath))
                        {
                            byte[] depRgb = BandedResampler.ResampleRgbMean(s, w, h, settings, ct);
                            for (int i = 0; i < total; i++)
                            {
                                var (metalIdx, rich) = ColourLayerDecoders.DecodeDepositRgb(
                                    depRgb[i * 3], depRgb[i * 3 + 1], depRgb[i * 3 + 2], 255);
                                if (metalIdx == 0 || rich <= 0.1f) continue;
                                var metal = OrogenLayerCatalog.Metals[metalIdx - 1];
                                MineralKind? kind = DepositClassifier.MapResourceToMineral(metal.Id);
                                if (!kind.HasValue) continue;
                                if (!depositMasks.TryGetValue(kind.Value, out float[]? arr))
                                    depositMasks[kind.Value] = arr = new float[total];
                                if (rich > arr[i]) arr[i] = rich;
                            }
                        }
                        stats.ActiveLayersSummary.Add($"Deposits (Colour fallback): {depColour.FileName}");
                    }
                }

                List<DistrictPoint>? districts = null;
                var geoLayer = manifest.PickBest(LayerKind.DistrictsGeoJson, season, disabled);
                var csvLayer = manifest.PickBest(LayerKind.DistrictsCsv, season, disabled);
                if (geoLayer != null)
                {
                    using (var s = source.OpenEntry(geoLayer.RelativePath))
                    using (var reader = new StreamReader(s))
                        districts = DepositClassifier.ParseDistrictsGeoJson(reader.ReadToEnd());
                    stats.ActiveLayersSummary.Add($"Districts: {geoLayer.FileName} ({districts.Count} pts)");
                }
                else if (csvLayer != null)
                {
                    using (var s = source.OpenEntry(csvLayer.RelativePath))
                    using (var reader = new StreamReader(s))
                        districts = DepositClassifier.ParseDistrictsCsv(reader.ReadToEnd());
                    stats.ActiveLayersSummary.Add($"Districts: {csvLayer.FileName} ({districts.Count} pts)");
                }

                // ── 6. Classify Terrain, Biomes, Deposits, Volcanic Features, Flora & Fauna ──
                ct.ThrowIfCancellationRequested();
                progress?.Report(new ImportProgress(0.84f, "Classifying terrain and rivers..."));
                var terrain = TerrainClassifier.Classify(
                    w, h, null, landHeightKm, landHeightFrac, landMask01, fallbackIsLand, fallbackElevKm, riverMetrics, settings, heightmapRes);

                // Release large relief/river intermediates immediately before biome/deposit work.
                heightmapRes = null;
                landHeightKm = null;
                landHeightFrac = null;
                landMask01 = null;
                fallbackIsLand = null;
                fallbackElevKm = null;
                riverMetrics = null;

                float[]? gemHotspots = DepositClassifier.BuildGemHotspots(total, depositMasks);

                ct.ThrowIfCancellationRequested();
                progress?.Report(new ImportProgress(0.89f, "Classifying biomes and ice..."));
                var biomes = BiomeClassifier.Classify(
                    terrain, koppenIndices, tempC, precipMm, aridity, growing, iceSheet, snowCover, seaIce, rockIndices, satelliteRgb, gemHotspots, settings);

                koppenIndices = null;
                tempC = null;
                growing = null;
                iceSheet = null;
                snowCover = null;
                seaIce = null;
                gemHotspots = null;

                ct.ThrowIfCancellationRequested();
                progress?.Report(new ImportProgress(0.93f, "Planning mineral deposits..."));
                var deposits = DepositClassifier.Plan(terrain, biomes, depositMasks, districts, rockIndices, settings);

                ct.ThrowIfCancellationRequested();
                progress?.Report(new ImportProgress(0.95f, "Planning volcanoes and geysers..."));
                var volcanicFeatures = VolcanicPlanner.Plan(terrain, biomes, rockIndices, volcanicMask, settings);

                depositMasks.Clear();
                rockIndices = null;
                volcanicMask = null;
                districts = null;

                ct.ThrowIfCancellationRequested();
                progress?.Report(new ImportProgress(0.96f, "Planning flora and wildlife..."));
                var (flora, wildlife) = FloraFaunaPlanner.Plan(
                    terrain, biomes, precipMm, aridity, satelliteRgb, deposits.Placements, settings, woodCover, volcanicFeatures);
                woodCover = null;

                // ── 7. Gather Stats ──
                for (int i = 0; i < total; i++)
                {
                    string bt = terrain.BaseTiles[i];
                    if (bt == "deep_ocean" || bt == "close_ocean" || bt == "shallow_waters")
                        stats.OceanTiles++;
                    else
                        stats.LandTiles++;

                    if (bt == "mountains" || bt == "summit")
                        stats.MountainAndSummitTiles++;

                    if (biomes.FrozenMask[i])
                        stats.FrozenTiles++;

                    string bid = biomes.BiomeIds[i];
                    stats.BiomeCounts[bid] = stats.BiomeCounts.TryGetValue(bid, out int c) ? c + 1 : 1;
                }

                if (terrain.Rivers != null)
                {
                    stats.RiverTiles = terrain.Rivers.RiverTileCount;
                    stats.LakeTiles = terrain.Rivers.LakeTileCount;
                }

                stats.MineralCount = deposits.Placements.Count;
                foreach (var m in deposits.Placements)
                    stats.MineralCounts[m.Kind] = stats.MineralCounts.TryGetValue(m.Kind, out int c) ? c + 1 : 1;
                stats.VolcanicCount = volcanicFeatures.Count;
                stats.FloraCount = flora.Count;
                stats.WildlifeCount = wildlife.Count;

                string worldName = string.IsNullOrWhiteSpace(settings.WorldName) ? manifest.DisplayName : settings.WorldName!.Trim();
                var laws = WboxSerializer.BuildWorldLaws(settings);

                progress?.Report(new ImportProgress(1.0f, "Blueprint ready."));
                return new WorldBlueprint(
                    worldName,
                    settings.WidthChunks,
                    settings.HeightChunks,
                    biomes.TileIds,
                    biomes.FrozenMask,
                    biomes.BiomeIds,
                    deposits.Placements,
                    flora,
                    wildlife,
                    laws,
                    settings.Seed,
                    stats,
                    volcanicFeatures);
            }
        }

        private static float[]? ReadScalarIfData(
            IExportSource source,
            DetectedExportManifest manifest,
            LayerKind kind,
            SeasonKind season,
            ISet<string>? disabled,
            int w,
            int h,
            ImportSettings settings,
            BlueprintStats stats,
            string label,
            IProgress<ImportProgress>? progress,
            float prog,
            CancellationToken ct)
        {
            var layer = manifest.PickBest(kind, season, disabled);
            if (layer == null || layer.Variant == LayerVariant.Colour)
                return null;

            var scale = layer.EffectiveScale;
            if (!scale.HasValue) return null;

            ct.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(prog, $"Reading {layer.FileName}..."));
            using (var s = source.OpenEntry(layer.RelativePath))
            {
                float[] data = BandedResampler.ResampleContinuousScalar(s, w, h, scale.Value, settings, false, null, ct);
                stats.ActiveLayersSummary.Add($"{label}: {layer.FileName} ({layer.Variant})");
                return data;
            }
        }
    }
}
