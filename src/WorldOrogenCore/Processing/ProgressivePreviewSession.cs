using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;
using WorldOrogenCore.Output;

namespace WorldOrogenCore.Processing
{
    /// <summary>
    /// Progress or rendered intermediate/final RGBA frame emitted by <see cref="ProgressivePreviewSession"/>.
    /// </summary>
    public readonly struct PreviewFrameUpdate
    {
        public PreviewFrameUpdate(
            float progress01,
            string stageKey,
            string stageFallback,
            bool isFinal,
            int widthTiles,
            int heightTiles,
            byte[]? rgbaTopDown,
            int riverTiles,
            int lakeTiles)
        {
            Progress01 = progress01 < 0f ? 0f : progress01 > 1f ? 1f : progress01;
            StageKey = stageKey ?? string.Empty;
            StageFallback = stageFallback ?? string.Empty;
            IsFinal = isFinal;
            WidthTiles = widthTiles;
            HeightTiles = heightTiles;
            RgbaTopDown = rgbaTopDown;
            RiverTiles = riverTiles;
            LakeTiles = lakeTiles;
        }

        public float Progress01 { get; }
        public string StageKey { get; }
        public string StageFallback { get; }
        public bool IsFinal { get; }
        public int WidthTiles { get; }
        public int HeightTiles { get; }
        public byte[]? RgbaTopDown { get; }
        public int RiverTiles { get; }
        public int LakeTiles { get; }
    }

    /// <summary>
    /// Stateful progressive preview builder that emits layer-by-layer preview images
    /// (relief -> rivers -> biomes/climate -> ice/snow -> rocks/minerals) with row-level progress,
    /// and caches resampled preview grids so slider tweaks re-render near-instantly.
    /// </summary>
    public sealed class ProgressivePreviewSession
    {
        private readonly object _cacheLock = new object();
        private ResampledBundle? _cache;

        public bool CanFastReclassify(string sourcePath, ImportSettings settings)
        {
            if (string.IsNullOrEmpty(sourcePath) || settings == null) return false;
            string key = ComputeFramingKey(sourcePath, settings);
            lock (_cacheLock)
            {
                return _cache != null && string.Equals(_cache.FramingKey, key, StringComparison.Ordinal);
            }
        }

        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _cache = null;
            }
        }

        public WorldBlueprint BuildProgressive(
            string sourcePath,
            ImportSettings settings,
            Action<PreviewFrameUpdate>? onUpdate,
            CancellationToken ct = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            ct.ThrowIfCancellationRequested();

            int w = settings.WidthTiles;
            int h = settings.HeightTiles;
            int total = w * h;
            string framingKey = ComputeFramingKey(sourcePath, settings);
            double seaLevelKey = Math.Round(settings.SeaLevelOffsetKm, 4);

            ResampledBundle? cached;
            lock (_cacheLock)
            {
                cached = (_cache != null && string.Equals(_cache.FramingKey, framingKey, StringComparison.Ordinal))
                    ? _cache
                    : null;
            }

            if (cached != null)
            {
                return BuildFromCache(sourcePath, cached, settings, seaLevelKey, onUpdate, ct);
            }

            return BuildFullProgressive(sourcePath, settings, framingKey, seaLevelKey, onUpdate, ct);
        }

        private WorldBlueprint BuildFromCache(
            string sourcePath,
            ResampledBundle cached,
            ImportSettings settings,
            double seaLevelKey,
            Action<PreviewFrameUpdate>? onUpdate,
            CancellationToken ct)
        {
            var disabled = settings.DisabledEntryPaths;
            var season = settings.Season;
            var hmLayer = cached.Manifest.PickBest(LayerKind.Heightmap, season, disabled);
            var lmLayer = cached.Manifest.PickBest(LayerKind.LandMask, season, disabled);

            ResampledBundle working = cached;
            int w = settings.WidthTiles;
            int h = settings.HeightTiles;

            bool needHeightmapReload = hmLayer != null && Math.Abs(cached.HeightmapSeaLevelKey - seaLevelKey) > 1e-6;
            bool needLandMaskReload = hmLayer != null && lmLayer != null && Math.Abs(settings.SeaLevelOffsetKm) < 0.0005 && cached.LandMask01 == null;

            if (needHeightmapReload || needLandMaskReload)
            {
                using (var source = ExportSourceFactory.Open(sourcePath))
                {
                    working = cached.CloneShallow();

                    if (needHeightmapReload && hmLayer != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        float spanEnd = needLandMaskReload ? 0.56f : 0.72f;
                        using (var s = source.OpenEntry(hmLayer.RelativePath))
                        {
                            working.Heightmap = BandedResampler.ResampleHeightmap(
                                s, w, h, hmLayer.EffectiveScale ?? OrogenLayerCatalog.HeightmapScale, settings,
                                p => onUpdate?.Invoke(new PreviewFrameUpdate(0.06f + p * (spanEnd - 0.06f), "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)),
                                ct);
                        }
                        working.HeightmapSeaLevelKey = seaLevelKey;
                    }

                    if (needLandMaskReload && lmLayer != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        using (var s = source.OpenEntry(lmLayer.RelativePath))
                        {
                            working.LandMask01 = BandedResampler.ResampleContinuousScalar(
                                s, w, h, OrogenLayerCatalog.UnitFractionScale, settings, false, null, ct,
                                p => onUpdate?.Invoke(new PreviewFrameUpdate(0.56f + p * 0.16f, "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)));
                        }
                    }
                }

                if (!ct.IsCancellationRequested)
                {
                    lock (_cacheLock)
                    {
                        _cache = working;
                    }
                }

                TerrainGrid midTerrain = TerrainClassifier.Classify(
                    w, h, null, working.LandHeightKm, working.LandHeightFrac, working.LandMask01,
                    working.FallbackIsLand, working.FallbackElevKm, working.RiverMetrics, settings, working.Heightmap);
                byte[] midRgba = RenderTerrainOnlyRgba(midTerrain);
                onUpdate?.Invoke(new PreviewFrameUpdate(
                    0.78f, "wo_prev_relief", "Relief...", false, w, h, midRgba,
                    midTerrain.Rivers?.RiverTileCount ?? 0, midTerrain.Rivers?.LakeTileCount ?? 0));
            }
            else
            {
                onUpdate?.Invoke(new PreviewFrameUpdate(0.35f, "wo_prev_updating", "Updating...", false, w, h, null, 0, 0));
            }

            ct.ThrowIfCancellationRequested();
            WorldBlueprint finalBp = ClassifyBlueprint(working, settings, out byte[] finalRgba);
            onUpdate?.Invoke(new PreviewFrameUpdate(
                1.0f, "wo_prev_done", "Ready.", true, w, h, finalRgba,
                finalBp.Stats.RiverTiles, finalBp.Stats.LakeTiles));
            return finalBp;
        }

        private WorldBlueprint BuildFullProgressive(
            string sourcePath,
            ImportSettings settings,
            string framingKey,
            double seaLevelKey,
            Action<PreviewFrameUpdate>? onUpdate,
            CancellationToken ct)
        {
            int w = settings.WidthTiles;
            int h = settings.HeightTiles;
            int total = w * h;
            var disabled = settings.DisabledEntryPaths;
            var season = settings.Season;

            using (var source = ExportSourceFactory.Open(sourcePath))
            {
                onUpdate?.Invoke(new PreviewFrameUpdate(0.02f, "wo_prev_relief", "Relief...", false, w, h, null, 0, 0));
                var manifest = LayerDetector.Detect(source);

                var validation = EquirectangularValidator.ValidateTargetSize(
                    manifest, settings.WidthChunks, settings.HeightChunks,
                    settings.CropMinU, settings.CropMaxU, settings.CropMinV, settings.CropMaxV);
                if (!validation.IsValid)
                {
                    var errors = string.Join(" ", validation.Issues.Where(i => i.Severity == ValidationSeverity.Error).Select(i => i.Message));
                    throw new InvalidOperationException($"Validation failed: {errors}");
                }

                var bundle = new ResampledBundle(manifest, framingKey, seaLevelKey);
                var hmLayer = manifest.PickBest(LayerKind.Heightmap, season, disabled);
                var lhmLayer = manifest.PickBest(LayerKind.LandHeightmap, season, disabled);
                var lmLayer = manifest.PickBest(LayerKind.LandMask, season, disabled);
                var cmLayer = manifest.PickBest(LayerKind.ColorMap, season, disabled);
                var riverLayer = manifest.PickBest(LayerKind.Rivers, season, disabled);
                var koppenLayer = manifest.PickBest(LayerKind.Koppen, season, disabled);
                var satLayer = manifest.PickBest(LayerKind.Satellite, season, disabled);
                var tempLayer = PickDataLayer(manifest, LayerKind.Temperature, season, disabled);
                var precipLayer = PickDataLayer(manifest, LayerKind.Precipitation, season, disabled);
                var aridityLayer = PickDataLayer(manifest, LayerKind.Aridity, season, disabled);
                var growingLayer = PickDataLayer(manifest, LayerKind.GrowingSeason, season, disabled);
                var iceSheetLayer = PickDataLayer(manifest, LayerKind.IceSheet, season, disabled);
                var snowLayer = PickDataLayer(manifest, LayerKind.SnowCover, season, disabled);
                var seaIceLayer = PickDataLayer(manifest, LayerKind.SeaIce, season, disabled);
                var iceColourLayer = manifest.PickBest(LayerKind.IceCombined, season, disabled);
                var rockLayer = manifest.PickBest(LayerKind.Rocks, season, disabled);
                var metalLayers = manifest.PickAllDepositMasks(disabled);
                var depColourLayer = manifest.PickBest(LayerKind.DepositsCombined, season, disabled);

                bool loadLandMaskWithHm = hmLayer != null && lmLayer != null && Math.Abs(settings.SeaLevelOffsetKm) < 0.0005;
                int totalLayers = CountTotalLayers(
                    hmLayer, lhmLayer, lmLayer, cmLayer, loadLandMaskWithHm,
                    riverLayer, koppenLayer, satLayer,
                    tempLayer, precipLayer, aridityLayer, growingLayer,
                    iceSheetLayer, snowLayer, seaIceLayer, iceColourLayer,
                    rockLayer, metalLayers.Count, depColourLayer);
                int doneLayers = 0;

                float LayerProg(float sub) => 0.04f + 0.90f * Math.Min(1f, (doneLayers + sub) / Math.Max(1, totalLayers));

                // ── Stage 1: Relief ──
                if (hmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    using (var s = source.OpenEntry(hmLayer.RelativePath))
                    {
                        bundle.Heightmap = BandedResampler.ResampleHeightmap(
                            s, w, h, hmLayer.EffectiveScale ?? OrogenLayerCatalog.HeightmapScale, settings,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)),
                            ct);
                    }
                    doneLayers++;

                    if (loadLandMaskWithHm && lmLayer != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        using (var s = source.OpenEntry(lmLayer.RelativePath))
                        {
                            bundle.LandMask01 = BandedResampler.ResampleContinuousScalar(
                                s, w, h, OrogenLayerCatalog.UnitFractionScale, settings, false, null, ct,
                                p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)));
                        }
                        doneLayers++;
                    }
                }
                else if (lhmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    bundle.LandHeightFrac = new float[total];
                    using (var s = source.OpenEntry(lhmLayer.RelativePath))
                    {
                        bundle.LandHeightKm = BandedResampler.ResampleContinuousScalar(
                            s, w, h, lhmLayer.EffectiveScale ?? OrogenLayerCatalog.LandHeightmapScale, settings, true, bundle.LandHeightFrac, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;
                }
                else if (lmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    using (var s = source.OpenEntry(lmLayer.RelativePath))
                    {
                        bundle.LandMask01 = BandedResampler.ResampleContinuousScalar(
                            s, w, h, OrogenLayerCatalog.UnitFractionScale, settings, false, null, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;
                }
                else if (cmLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] cmRgb;
                    using (var s = source.OpenEntry(cmLayer.RelativePath))
                    {
                        cmRgb = BandedResampler.ResampleRgbMean(
                            s, w, h, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_relief", "Relief...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;

                    bundle.FallbackIsLand = new bool[total];
                    bundle.FallbackElevKm = new float[total];
                    var cmRivers = new RiverCellMetrics[total];
                    bool foundCmRiver = false;
                    for (int i = 0; i < total; i++)
                    {
                        var (isLand, elev, isRiver) = ColourLayerDecoders.DecodeColorMapPixel(
                            cmRgb[i * 3], cmRgb[i * 3 + 1], cmRgb[i * 3 + 2]);
                        bundle.FallbackIsLand[i] = isLand;
                        bundle.FallbackElevKm[i] = elev;
                        if (isRiver)
                        {
                            cmRivers[i].MaxAlpha = 0.85f;
                            cmRivers[i].WaterPixelFraction = 0.4f;
                            cmRivers[i].PermanentWeight = 1f;
                            foundCmRiver = true;
                        }
                    }
                    if (foundCmRiver) bundle.RiverMetrics = cmRivers;
                }

                // Emit immediate Stage 1 base relief frame (brown soil, beaches, hills, mountains, oceans).
                TerrainGrid terrain = TerrainClassifier.Classify(
                    w, h, null, bundle.LandHeightKm, bundle.LandHeightFrac, bundle.LandMask01,
                    bundle.FallbackIsLand, bundle.FallbackElevKm, bundle.RiverMetrics, settings, bundle.Heightmap);
                onUpdate?.Invoke(new PreviewFrameUpdate(
                    LayerProg(0f), "wo_prev_relief", "Relief...", false, w, h,
                    RenderTerrainOnlyRgba(terrain),
                    terrain.Rivers?.RiverTileCount ?? 0, terrain.Rivers?.LakeTileCount ?? 0));

                // ── Stage 2: Rivers & Lakes ──
                if (riverLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    using (var s = source.OpenEntry(riverLayer.RelativePath))
                    {
                        bundle.RiverMetrics = BandedResampler.ResampleRiverMetrics(
                            s, w, h, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_rivers", "Rivers...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;

                    terrain = TerrainClassifier.Classify(
                        w, h, null, bundle.LandHeightKm, bundle.LandHeightFrac, bundle.LandMask01,
                        bundle.FallbackIsLand, bundle.FallbackElevKm, bundle.RiverMetrics, settings, bundle.Heightmap);
                    onUpdate?.Invoke(new PreviewFrameUpdate(
                        LayerProg(0f), "wo_prev_rivers", "Rivers...", false, w, h,
                        RenderTerrainOnlyRgba(terrain),
                        terrain.Rivers?.RiverTileCount ?? 0, terrain.Rivers?.LakeTileCount ?? 0));
                }

                // ── Stage 3: Biomes & Climate ──
                bool biomeFrameEmitted = false;
                float[]? koppenLandFrac = null;
                if (koppenLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    Func<byte, byte, byte, byte, byte>? classifier =
                        koppenLayer.Variant == LayerVariant.Colour
                            ? (Func<byte, byte, byte, byte, byte>)((r, g, b, _) => ColourLayerDecoders.DecodeKoppenRgb(r, g, b))
                            : null;
                    CategoricalResampleResult res;
                    using (var s = source.OpenEntry(koppenLayer.RelativePath))
                    {
                        res = BandedResampler.ResampleCategoricalIndex(
                            s, w, h, OrogenLayerCatalog.KoppenClasses.Length, classifier, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_biomes", "Biomes...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;
                    bundle.Koppen = res.Classes;
                    koppenLandFrac = new float[total];
                    for (int i = 0; i < total; i++) koppenLandFrac[i] = 1f - res.SeaFraction[i];

                    if (bundle.Heightmap == null && bundle.LandHeightKm == null && bundle.LandMask01 == null && bundle.FallbackIsLand == null)
                    {
                        bundle.FallbackIsLand = new bool[total];
                        for (int i = 0; i < total; i++) bundle.FallbackIsLand[i] = res.SeaFraction[i] < 0.55f;
                        terrain = TerrainClassifier.Classify(
                            w, h, null, null, null, null, bundle.FallbackIsLand, null, bundle.RiverMetrics, settings);
                    }

                    onUpdate?.Invoke(new PreviewFrameUpdate(
                        LayerProg(0f), "wo_prev_biomes", "Biomes...", false, w, h,
                        RenderPartialBiomesRgba(terrain, bundle, includeIce: false, includeGeology: false, settings),
                        terrain.Rivers?.RiverTileCount ?? 0, terrain.Rivers?.LakeTileCount ?? 0));
                    biomeFrameEmitted = true;
                }

                float[]? zeroKmLandFrac = bundle.LandMask01
                    ?? (Math.Abs(settings.SeaLevelOffsetKm) < 0.0005 ? bundle.Heightmap?.LandFraction : null)
                    ?? bundle.LandHeightFrac
                    ?? koppenLandFrac;

                if (satLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    using (var s = source.OpenEntry(satLayer.RelativePath))
                    {
                        bundle.SatelliteRgb = BandedResampler.ResampleRgbMean(
                            s, w, h, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_biomes", "Biomes...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;

                    if (bundle.Heightmap == null && bundle.LandHeightKm == null && bundle.LandMask01 == null && bundle.FallbackIsLand == null)
                    {
                        bundle.FallbackIsLand = new bool[total];
                        for (int i = 0; i < total; i++)
                        {
                            var (land, _, _, _) = ColourLayerDecoders.DecodeSatellitePixel(
                                bundle.SatelliteRgb[i * 3], bundle.SatelliteRgb[i * 3 + 1], bundle.SatelliteRgb[i * 3 + 2]);
                            bundle.FallbackIsLand[i] = land;
                        }
                        terrain = TerrainClassifier.Classify(
                            w, h, null, null, null, null, bundle.FallbackIsLand, null, bundle.RiverMetrics, settings);
                    }

                    if (!biomeFrameEmitted)
                    {
                        onUpdate?.Invoke(new PreviewFrameUpdate(
                            LayerProg(0f), "wo_prev_biomes", "Biomes...", false, w, h,
                            RenderPartialBiomesRgba(terrain, bundle, includeIce: false, includeGeology: false, settings),
                            terrain.Rivers?.RiverTileCount ?? 0, terrain.Rivers?.LakeTileCount ?? 0));
                        biomeFrameEmitted = true;
                    }
                }

                bool anyClimateScalar = false;
                if (tempLayer != null)
                {
                    bundle.TempC = ReadScalarWithProgress(source, tempLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_biomes", "Biomes...", false, w, h, null, 0, 0)), ct);
                    doneLayers++;
                    anyClimateScalar = true;
                }
                if (precipLayer != null)
                {
                    bundle.PrecipMm = ReadScalarWithProgress(source, precipLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_biomes", "Biomes...", false, w, h, null, 0, 0)), ct);
                    doneLayers++;
                    anyClimateScalar = true;
                }
                if (aridityLayer != null)
                {
                    bundle.Aridity = ReadScalarWithProgress(source, aridityLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_biomes", "Biomes...", false, w, h, null, 0, 0)), ct);
                    if (zeroKmLandFrac != null) BandedResampler.CorrectLandMaskedScalar(bundle.Aridity, zeroKmLandFrac, 5f);
                    doneLayers++;
                    anyClimateScalar = true;
                }
                if (growingLayer != null)
                {
                    bundle.Growing = ReadScalarWithProgress(source, growingLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_biomes", "Biomes...", false, w, h, null, 0, 0)), ct);
                    if (zeroKmLandFrac != null) BandedResampler.CorrectLandMaskedScalar(bundle.Growing, zeroKmLandFrac, 12f);
                    doneLayers++;
                    anyClimateScalar = true;
                }

                if (anyClimateScalar)
                {
                    onUpdate?.Invoke(new PreviewFrameUpdate(
                        LayerProg(0f), "wo_prev_biomes", "Biomes...", false, w, h,
                        RenderPartialBiomesRgba(terrain, bundle, includeIce: false, includeGeology: false, settings),
                        terrain.Rivers?.RiverTileCount ?? 0, terrain.Rivers?.LakeTileCount ?? 0));
                }

                // ── Stage 4: Ice & Snow ──
                bool anyIce = false;
                if (iceSheetLayer != null)
                {
                    bundle.IceSheet = ReadScalarWithProgress(source, iceSheetLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_ice", "Ice & snow...", false, w, h, null, 0, 0)), ct);
                    if (zeroKmLandFrac != null) BandedResampler.CorrectLandMaskedScalar(bundle.IceSheet, zeroKmLandFrac, 1f);
                    doneLayers++;
                    anyIce = true;
                }
                if (snowLayer != null)
                {
                    bundle.SnowCover = ReadScalarWithProgress(source, snowLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_ice", "Ice & snow...", false, w, h, null, 0, 0)), ct);
                    if (zeroKmLandFrac != null) BandedResampler.CorrectLandMaskedScalar(bundle.SnowCover, zeroKmLandFrac, 1f);
                    doneLayers++;
                    anyIce = true;
                }
                if (seaIceLayer != null)
                {
                    bundle.SeaIce = ReadScalarWithProgress(source, seaIceLayer, w, h, settings, p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_ice", "Ice & snow...", false, w, h, null, 0, 0)), ct);
                    if (zeroKmLandFrac != null) BandedResampler.CorrectSeaMaskedScalar(bundle.SeaIce, zeroKmLandFrac, 1f);
                    doneLayers++;
                    anyIce = true;
                }
                if (bundle.IceSheet == null && bundle.SnowCover == null && iceColourLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] iceRgb;
                    using (var s = source.OpenEntry(iceColourLayer.RelativePath))
                    {
                        iceRgb = BandedResampler.ResampleRgbMean(
                            s, w, h, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_ice", "Ice & snow...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;
                    bundle.SnowCover = new float[total];
                    for (int i = 0; i < total; i++)
                        bundle.SnowCover[i] = ColourLayerDecoders.DecodeIceColourFraction(iceRgb[i * 3], iceRgb[i * 3 + 1], iceRgb[i * 3 + 2], 255);
                    if (zeroKmLandFrac != null) BandedResampler.CorrectLandMaskedScalar(bundle.SnowCover, zeroKmLandFrac, 1f);
                    anyIce = true;
                }

                if (anyIce)
                {
                    onUpdate?.Invoke(new PreviewFrameUpdate(
                        LayerProg(0f), "wo_prev_ice", "Ice & snow...", false, w, h,
                        RenderPartialBiomesRgba(terrain, bundle, includeIce: true, includeGeology: false, settings),
                        terrain.Rivers?.RiverTileCount ?? 0, terrain.Rivers?.LakeTileCount ?? 0));
                }

                // ── Stage 5: Geology, Rocks, Deposit Masks, Districts ──
                if (rockLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    Func<byte, byte, byte, byte, byte>? rockClass =
                        rockLayer.Variant == LayerVariant.Colour
                            ? (Func<byte, byte, byte, byte, byte>)((r, g, b, _) => ColourLayerDecoders.DecodeRockRgb(r, g, b))
                            : null;
                    CategoricalResampleResult res;
                    using (var s = source.OpenEntry(rockLayer.RelativePath))
                    {
                        res = BandedResampler.ResampleCategoricalIndex(
                            s, w, h, OrogenLayerCatalog.RockTypes.Length, rockClass, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_minerals", "Minerals...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;
                    bundle.Rocks = res.Classes;

                    if (bundle.Heightmap == null && bundle.LandHeightKm == null && bundle.LandMask01 == null && bundle.FallbackIsLand == null)
                    {
                        bundle.FallbackIsLand = new bool[total];
                        for (int i = 0; i < total; i++) bundle.FallbackIsLand[i] = res.SeaFraction[i] < 0.55f;
                    }
                }

                if (metalLayers.Count > 0)
                {
                    foreach (var ml in metalLayers)
                    {
                        ct.ThrowIfCancellationRequested();
                        MineralKind? kind = DepositClassifier.MapResourceToMineral(ml.MetalKey ?? ml.FileName);
                        if (!kind.HasValue)
                        {
                            doneLayers++;
                            continue;
                        }

                        float[] mask;
                        using (var s = source.OpenEntry(ml.RelativePath))
                        {
                            mask = BandedResampler.ResampleMaxRichness(
                                s, w, h, settings, ct,
                                p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_minerals", "Minerals...", false, w, h, null, 0, 0)));
                        }
                        doneLayers++;

                        if (!bundle.DepositMasks.TryGetValue(kind.Value, out float[]? existing))
                        {
                            bundle.DepositMasks[kind.Value] = mask;
                        }
                        else
                        {
                            for (int i = 0; i < total; i++)
                                if (mask[i] > existing[i]) existing[i] = mask[i];
                        }
                    }
                }
                else if (depColourLayer != null && depColourLayer.Variant == LayerVariant.Colour)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] depRgb;
                    using (var s = source.OpenEntry(depColourLayer.RelativePath))
                    {
                        depRgb = BandedResampler.ResampleRgbMean(
                            s, w, h, settings, ct,
                            p => onUpdate?.Invoke(new PreviewFrameUpdate(LayerProg(p), "wo_prev_minerals", "Minerals...", false, w, h, null, 0, 0)));
                    }
                    doneLayers++;

                    for (int i = 0; i < total; i++)
                    {
                        var (metalIdx, rich) = ColourLayerDecoders.DecodeDepositRgb(
                            depRgb[i * 3], depRgb[i * 3 + 1], depRgb[i * 3 + 2], 255);
                        if (metalIdx == 0 || rich <= 0.1f) continue;
                        var metal = OrogenLayerCatalog.Metals[metalIdx - 1];
                        MineralKind? kind = DepositClassifier.MapResourceToMineral(metal.Id);
                        if (!kind.HasValue) continue;
                        if (!bundle.DepositMasks.TryGetValue(kind.Value, out float[]? arr))
                            bundle.DepositMasks[kind.Value] = arr = new float[total];
                        if (rich > arr[i]) arr[i] = rich;
                    }
                }

                var geoLayer = manifest.PickBest(LayerKind.DistrictsGeoJson, season, disabled);
                var csvLayer = manifest.PickBest(LayerKind.DistrictsCsv, season, disabled);
                if (geoLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    using (var s = source.OpenEntry(geoLayer.RelativePath))
                    using (var reader = new StreamReader(s))
                        bundle.Districts = DepositClassifier.ParseDistrictsGeoJson(reader.ReadToEnd());
                }
                else if (csvLayer != null)
                {
                    ct.ThrowIfCancellationRequested();
                    using (var s = source.OpenEntry(csvLayer.RelativePath))
                    using (var reader = new StreamReader(s))
                        bundle.Districts = DepositClassifier.ParseDistrictsCsv(reader.ReadToEnd());
                }

                ct.ThrowIfCancellationRequested();
                lock (_cacheLock)
                {
                    _cache = bundle;
                }

                WorldBlueprint finalBp = ClassifyBlueprint(bundle, settings, out byte[] finalRgba);
                onUpdate?.Invoke(new PreviewFrameUpdate(
                    1.0f, "wo_prev_done", "Ready.", true, w, h, finalRgba,
                    finalBp.Stats.RiverTiles, finalBp.Stats.LakeTiles));
                return finalBp;
            }
        }

        private static WorldBlueprint ClassifyBlueprint(ResampledBundle bundle, ImportSettings settings, out byte[] rgbaTopDown)
        {
            int w = settings.WidthTiles;
            int h = settings.HeightTiles;
            int total = w * h;

            TerrainGrid terrain = TerrainClassifier.Classify(
                w, h, null, bundle.LandHeightKm, bundle.LandHeightFrac, bundle.LandMask01,
                bundle.FallbackIsLand, bundle.FallbackElevKm, bundle.RiverMetrics, settings, bundle.Heightmap);

            float[] gemHotspots = DepositClassifier.BuildGemHotspots(total, bundle.DepositMasks);

            BiomeGrid biomes = BiomeClassifier.Classify(
                terrain, bundle.Koppen, bundle.TempC, bundle.PrecipMm, bundle.Aridity, bundle.Growing,
                bundle.IceSheet, bundle.SnowCover, bundle.SeaIce, bundle.Rocks, bundle.SatelliteRgb, gemHotspots, settings);

            DepositPlanningResult deposits = DepositClassifier.Plan(
                terrain, biomes, bundle.DepositMasks, bundle.Districts, bundle.Rocks, settings);

            var stats = new BlueprintStats
            {
                TotalTiles = total,
                RiverTiles = terrain.Rivers?.RiverTileCount ?? 0,
                LakeTiles = terrain.Rivers?.LakeTileCount ?? 0,
                MineralCount = deposits.Placements.Count
            };

            var bp = new WorldBlueprint(
                bundle.Manifest.DisplayName,
                settings.WidthChunks,
                settings.HeightChunks,
                biomes.TileIds,
                biomes.FrozenMask,
                biomes.BiomeIds,
                deposits.Placements,
                Array.Empty<FloraPlacement>(),
                Array.Empty<WildlifePlacement>(),
                WboxSerializer.BuildWorldLaws(settings),
                settings.Seed,
                stats);

            rgbaTopDown = PreviewRenderer.RenderRgba8(bp, showMinerals: true);
            return bp;
        }

        private static byte[] RenderTerrainOnlyRgba(TerrainGrid terrain)
        {
            int total = terrain.Width * terrain.Height;
            var emptyFrozen = new bool[total];
            var emptyBiomes = new string[total];
            var bp = new WorldBlueprint(
                string.Empty,
                terrain.Width / EquirectangularValidator.ChunkSize,
                terrain.Height / EquirectangularValidator.ChunkSize,
                terrain.BaseTiles,
                emptyFrozen,
                emptyBiomes,
                Array.Empty<MineralPlacement>(),
                Array.Empty<FloraPlacement>(),
                Array.Empty<WildlifePlacement>(),
                new Dictionary<string, bool>(),
                0,
                new BlueprintStats { TotalTiles = total });
            return PreviewRenderer.RenderRgba8(bp, showMinerals: false);
        }

        private static byte[] RenderPartialBiomesRgba(
            TerrainGrid terrain,
            ResampledBundle bundle,
            bool includeIce,
            bool includeGeology,
            ImportSettings settings)
        {
            int total = terrain.Width * terrain.Height;
            BiomeGrid biomes = BiomeClassifier.Classify(
                terrain,
                bundle.Koppen,
                bundle.TempC,
                bundle.PrecipMm,
                bundle.Aridity,
                bundle.Growing,
                includeIce ? bundle.IceSheet : null,
                includeIce ? bundle.SnowCover : null,
                includeIce ? bundle.SeaIce : null,
                includeGeology ? bundle.Rocks : null,
                bundle.SatelliteRgb,
                null,
                settings);

            var bp = new WorldBlueprint(
                string.Empty,
                terrain.Width / EquirectangularValidator.ChunkSize,
                terrain.Height / EquirectangularValidator.ChunkSize,
                biomes.TileIds,
                biomes.FrozenMask,
                biomes.BiomeIds,
                Array.Empty<MineralPlacement>(),
                Array.Empty<FloraPlacement>(),
                Array.Empty<WildlifePlacement>(),
                new Dictionary<string, bool>(),
                settings.Seed,
                new BlueprintStats { TotalTiles = total });
            return PreviewRenderer.RenderRgba8(bp, showMinerals: false);
        }

        private static DetectedLayer? PickDataLayer(DetectedExportManifest manifest, LayerKind kind, SeasonKind season, ISet<string>? disabled)
        {
            var layer = manifest.PickBest(kind, season, disabled);
            if (layer == null || layer.Variant == LayerVariant.Colour || !layer.EffectiveScale.HasValue)
                return null;
            return layer;
        }

        private static float[] ReadScalarWithProgress(
            IExportSource source,
            DetectedLayer layer,
            int w,
            int h,
            ImportSettings settings,
            Action<float> onProgress,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using (var s = source.OpenEntry(layer.RelativePath))
            {
                return BandedResampler.ResampleContinuousScalar(
                    s, w, h, layer.EffectiveScale!.Value, settings, false, null, ct, onProgress);
            }
        }

        private static int CountTotalLayers(
            DetectedLayer? hm,
            DetectedLayer? lhm,
            DetectedLayer? lm,
            DetectedLayer? cm,
            bool loadLandMaskWithHm,
            DetectedLayer? rivers,
            DetectedLayer? koppen,
            DetectedLayer? sat,
            DetectedLayer? temp,
            DetectedLayer? precip,
            DetectedLayer? aridity,
            DetectedLayer? growing,
            DetectedLayer? iceSheet,
            DetectedLayer? snow,
            DetectedLayer? seaIce,
            DetectedLayer? iceColour,
            DetectedLayer? rocks,
            int metalCount,
            DetectedLayer? depColour)
        {
            int count = 0;
            if (hm != null)
            {
                count++;
                if (loadLandMaskWithHm) count++;
            }
            else if (lhm != null) count++;
            else if (lm != null) count++;
            else if (cm != null) count++;

            if (rivers != null) count++;
            if (koppen != null) count++;
            if (sat != null) count++;
            if (temp != null) count++;
            if (precip != null) count++;
            if (aridity != null) count++;
            if (growing != null) count++;

            if (iceSheet != null) count++;
            if (snow != null) count++;
            if (seaIce != null) count++;
            if (iceSheet == null && snow == null && iceColour != null) count++;

            if (rocks != null) count++;
            if (metalCount > 0) count += metalCount;
            else if (depColour != null && depColour.Variant == LayerVariant.Colour) count++;

            return Math.Max(1, count);
        }

        private static string ComputeFramingKey(string sourcePath, ImportSettings s)
        {
            var sb = new StringBuilder(256);
            sb.Append(sourcePath).Append('|')
              .Append(s.WidthChunks).Append('x').Append(s.HeightChunks).Append('|')
              .Append((int)s.Season).Append('|')
              .Append(s.CenterLongitudeDeg.ToString("R", CultureInfo.InvariantCulture)).Append('|')
              .Append(s.CropMinU.ToString("R", CultureInfo.InvariantCulture)).Append(',')
              .Append(s.CropMaxU.ToString("R", CultureInfo.InvariantCulture)).Append(',')
              .Append(s.CropMinV.ToString("R", CultureInfo.InvariantCulture)).Append(',')
              .Append(s.CropMaxV.ToString("R", CultureInfo.InvariantCulture)).Append('|');

            if (s.DisabledEntryPaths != null && s.DisabledEntryPaths.Count > 0)
            {
                foreach (string p in s.DisabledEntryPaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    sb.Append(p).Append(';');
            }
            return sb.ToString();
        }

        private sealed class ResampledBundle
        {
            public ResampledBundle(DetectedExportManifest manifest, string framingKey, double heightmapSeaLevelKey)
            {
                Manifest = manifest;
                FramingKey = framingKey;
                HeightmapSeaLevelKey = heightmapSeaLevelKey;
            }

            public DetectedExportManifest Manifest { get; }
            public string FramingKey { get; }
            public double HeightmapSeaLevelKey { get; set; }

            public HeightmapResampleResult? Heightmap { get; set; }
            public float[]? LandHeightKm { get; set; }
            public float[]? LandHeightFrac { get; set; }
            public float[]? LandMask01 { get; set; }
            public bool[]? FallbackIsLand { get; set; }
            public float[]? FallbackElevKm { get; set; }
            public RiverCellMetrics[]? RiverMetrics { get; set; }
            public byte[]? Koppen { get; set; }
            public byte[]? SatelliteRgb { get; set; }
            public float[]? TempC { get; set; }
            public float[]? PrecipMm { get; set; }
            public float[]? Aridity { get; set; }
            public float[]? Growing { get; set; }
            public float[]? IceSheet { get; set; }
            public float[]? SnowCover { get; set; }
            public float[]? SeaIce { get; set; }
            public byte[]? Rocks { get; set; }
            public Dictionary<MineralKind, float[]> DepositMasks { get; private set; } = new Dictionary<MineralKind, float[]>();
            public List<DistrictPoint>? Districts { get; set; }

            public ResampledBundle CloneShallow()
            {
                return new ResampledBundle(Manifest, FramingKey, HeightmapSeaLevelKey)
                {
                    Heightmap = Heightmap,
                    LandHeightKm = LandHeightKm,
                    LandHeightFrac = LandHeightFrac,
                    LandMask01 = LandMask01,
                    FallbackIsLand = FallbackIsLand,
                    FallbackElevKm = FallbackElevKm,
                    RiverMetrics = RiverMetrics,
                    Koppen = Koppen,
                    SatelliteRgb = SatelliteRgb,
                    TempC = TempC,
                    PrecipMm = PrecipMm,
                    Aridity = Aridity,
                    Growing = Growing,
                    IceSheet = IceSheet,
                    SnowCover = SnowCover,
                    SeaIce = SeaIce,
                    Rocks = Rocks,
                    DepositMasks = DepositMasks,
                    Districts = Districts
                };
            }
        }
    }
}
