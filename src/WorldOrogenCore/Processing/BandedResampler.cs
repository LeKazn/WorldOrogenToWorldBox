using System;
using System.IO;
using System.Threading;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;

namespace WorldOrogenCore.Processing
{
    public struct RiverCellMetrics
    {
        public float MaxAlpha;
        public float WaterPixelFraction;
        public float PermanentWeight;
        public float SeasonalWeight;
        public float LakeWeight;
    }

    public sealed class HeightmapResampleResult
    {
        public HeightmapResampleResult(float[] elevationKm, float[] landFraction, float[] landOnlyMeanKm, float[] seaOnlyMeanKm)
        {
            ElevationKm = elevationKm;
            LandFraction = landFraction;
            LandOnlyMeanKm = landOnlyMeanKm;
            SeaOnlyMeanKm = seaOnlyMeanKm;
        }

        public float[] ElevationKm { get; }
        public float[] LandFraction { get; }
        public float[] LandOnlyMeanKm { get; }
        public float[] SeaOnlyMeanKm { get; }
    }

    public sealed class CategoricalResampleResult
    {
        public CategoricalResampleResult(byte[] classes, float[] seaFraction)
        {
            Classes = classes;
            SeaFraction = seaFraction;
        }

        public byte[] Classes { get; }
        public float[] SeaFraction { get; }
    }

    /// <summary>
    /// Streaming equirectangular resampler that applies horizontal longitude wrap (-180..+180 deg)
    /// and rectangular cropping directly from scanlines into target-resolution WorldBox buffers.
    /// Zero full-resolution allocations are performed.
    /// </summary>
    public static class BandedResampler
    {
        private static double Wrap01(double value)
        {
            double m = value % 1.0;
            return m < 0.0 ? m + 1.0 : m;
        }

        private static void ReportRowProgress(Action<float>? onRowProgress, int sy, int srcH, ref int nextTick)
        {
            if (onRowProgress == null || srcH <= 0) return;
            if (sy >= nextTick || sy == srcH - 1)
            {
                onRowProgress(Math.Min(1f, (sy + 1f) / srcH));
                int step = Math.Max(1, srcH / 16);
                while (nextTick <= sy) nextTick += step;
            }
        }

        /// <summary>
        /// Precomputes source-X -> destination-X mapping(s) in wrapped/cropped space.
        /// Handles both downscaling (many src -> 1 dst) and mixed-resolution upscaling (1 src -> many dst).
        /// </summary>
        private static void ComputeXMapping(
            int srcW, int dstW, double centerLonDeg, double cropU0, double cropU1,
            out int[] srcToDstStart, out int[] srcToDstCount)
        {
            double lonShift = centerLonDeg / 360.0;
            double cropSpanU = cropU1 - cropU0;
            double dstStepPerSrc = (dstW / cropSpanU) / srcW;

            srcToDstStart = new int[srcW];
            srcToDstCount = new int[srcW];

            if (dstStepPerSrc <= 1.0001)
            {
                // Normal downscaling case: each source column maps to at most one destination column.
                for (int sx = 0; sx < srcW; sx++)
                {
                    double shiftedU = Wrap01((sx + 0.5) / srcW - lonShift);
                    if (shiftedU < cropU0 || shiftedU >= cropU1)
                    {
                        srcToDstStart[sx] = -1;
                        srcToDstCount[sx] = 0;
                    }
                    else
                    {
                        int tx = (int)((shiftedU - cropU0) / cropSpanU * dstW);
                        if (tx >= dstW) tx = dstW - 1;
                        srcToDstStart[sx] = tx;
                        srcToDstCount[sx] = 1;
                    }
                }
            }
            else
            {
                // Mixed-resolution upscaling case: each source pixel covers a range of destination columns.
                for (int sx = 0; sx < srcW; sx++)
                {
                    double shiftedStart = Wrap01(sx / (double)srcW - lonShift);
                    double shiftedEnd = Wrap01((sx + 1) / (double)srcW - lonShift);
                    if (shiftedEnd < shiftedStart) shiftedEnd = 1.0;

                    double a = Math.Max(cropU0, shiftedStart);
                    double b = Math.Min(cropU1, shiftedEnd);
                    if (b <= a)
                    {
                        double shiftedMid = Wrap01((sx + 0.5) / srcW - lonShift);
                        if (shiftedMid >= cropU0 && shiftedMid < cropU1)
                        {
                            int tx = (int)((shiftedMid - cropU0) / cropSpanU * dstW);
                            if (tx >= dstW) tx = dstW - 1;
                            srcToDstStart[sx] = tx;
                            srcToDstCount[sx] = 1;
                        }
                        else
                        {
                            srcToDstStart[sx] = -1;
                            srcToDstCount[sx] = 0;
                        }
                    }
                    else
                    {
                        int tx0 = (int)Math.Floor((a - cropU0) / cropSpanU * dstW);
                        int tx1 = (int)Math.Ceiling((b - cropU0) / cropSpanU * dstW);
                        tx0 = Math.Max(0, Math.Min(dstW - 1, tx0));
                        tx1 = Math.Max(tx0 + 1, Math.Min(dstW, tx1));
                        srcToDstStart[sx] = tx0;
                        srcToDstCount[sx] = tx1 - tx0;
                    }
                }
            }
        }

        private static bool TryGetYRange(int sy, int srcH, int dstH, double cropV0, double cropV1, out int ty0, out int tyCount)
        {
            double cropSpanV = cropV1 - cropV0;
            double v0 = sy / (double)srcH;
            double v1 = (sy + 1) / (double)srcH;
            double dstPerSrc = (dstH / cropSpanV) / srcH;

            if (dstPerSrc <= 1.0001)
            {
                double vMid = (sy + 0.5) / srcH;
                if (vMid < cropV0 || vMid >= cropV1)
                {
                    ty0 = -1;
                    tyCount = 0;
                    return false;
                }
                int ty = (int)((vMid - cropV0) / cropSpanV * dstH);
                if (ty >= dstH) ty = dstH - 1;
                ty0 = ty;
                tyCount = 1;
                return true;
            }

            double a = Math.Max(cropV0, v0);
            double b = Math.Min(cropV1, v1);
            if (b <= a)
            {
                ty0 = -1;
                tyCount = 0;
                return false;
            }

            ty0 = Math.Max(0, Math.Min(dstH - 1, (int)Math.Floor((a - cropV0) / cropSpanV * dstH)));
            int ty1 = Math.Max(ty0 + 1, Math.Min(dstH, (int)Math.Ceiling((b - cropV0) / cropSpanV * dstH)));
            tyCount = ty1 - ty0;
            return true;
        }

        private static int ComputeBandRows(int srcH, int dstH, double cropMinV, double cropMaxV)
        {
            double cropSpanV = Math.Max(1e-6, cropMaxV - cropMinV);
            double dstPerSrc = (dstH / cropSpanV) / Math.Max(1, srcH);
            return Math.Min(dstH, Math.Max(8, (int)Math.Ceiling(dstPerSrc) + 4));
        }

        private static bool ShouldWrapX(ImportSettings settings)
            => (settings.CropMaxU - settings.CropMinU) >= 0.999;

        /// <summary>
        /// Streams a signed elevation heightmap PNG (e.g. -11..+9 km) using majority-vote land/sea
        /// classification and separate land-only / sea-only means so deep trenches never pull coastlines underwater.
        /// Uses a row-banded ring buffer so peak temporary memory scales with scanline band height rather than full grid.
        /// Includes quantization epsilon so exact 0 m coastal pixels (e.g. 16-bit raw 36044) remain land.
        /// </summary>
        public static HeightmapResampleResult ResampleHeightmap(
            Stream pngStream,
            int dstW,
            int dstH,
            DataScale scale,
            ImportSettings settings,
            Action<float>? onRowProgress = null,
            CancellationToken ct = default)
        {
            int total = dstW * dstH;
            float[] elevationKm = new float[total];
            float[] landFraction = new float[total];
            float[] landOnlyMeanKm = new float[total];
            float[] seaOnlyMeanKm = new float[total];
            bool[] hasSamples = new bool[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;
            double seaLevel = settings.SeaLevelOffsetKm;

            int bandRows = 0;
            int flushedUpTo = 0;
            double[]? landSum = null;
            int[]? landCount = null;
            double[]? seaSum = null;
            int[]? seaCount = null;
            int[]? totalCount = null;

            void FlushRow(int y)
            {
                int slotOff = (y % bandRows) * dstW;
                int dstOff = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int sIdx = slotOff + x;
                    int dIdx = dstOff + x;
                    int tc = totalCount![sIdx];
                    int lc = landCount![sIdx];
                    int sc = seaCount![sIdx];

                    hasSamples[dIdx] = tc > 0;
                    landFraction[dIdx] = tc > 0 ? (float)lc / tc : 0f;
                    landOnlyMeanKm[dIdx] = lc > 0
                        ? (float)Math.Max(seaLevel + 0.001, landSum![sIdx] / lc)
                        : (float)(seaLevel + 0.02);
                    seaOnlyMeanKm[dIdx] = sc > 0
                        ? (float)Math.Min(seaLevel - 0.001, seaSum![sIdx] / sc)
                        : (float)(seaLevel - 0.5);
                    elevationKm[dIdx] = (lc * 2 >= tc && tc > 0) ? landOnlyMeanKm[dIdx] : seaOnlyMeanKm[dIdx];
                }

                Array.Clear(landSum!, slotOff, dstW);
                Array.Clear(landCount!, slotOff, dstW);
                Array.Clear(seaSum!, slotOff, dstW);
                Array.Clear(seaCount!, slotOff, dstW);
                Array.Clear(totalCount!, slotOff, dstW);
            }

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);

                    bandRows = ComputeBandRows(srcH, dstH, settings.CropMinV, settings.CropMaxV);
                    int bandTotal = bandRows * dstW;
                    landSum = new double[bandTotal];
                    landCount = new int[bandTotal];
                    seaSum = new double[bandTotal];
                    seaCount = new int[bandTotal];
                    totalCount = new int[bandTotal];
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                while (flushedUpTo < ty0)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }

                bool is16 = line.Header.BitDepth == 16;
                double denom = is16 ? 65535.0 : 255.0;
                double eps = is16 ? 0.00025 : 0.025;
                double landThresh = seaLevel - eps;

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    ushort raw = is16 ? line.GetGray16(sx) : line.GetGray8(sx);
                    double val = scale.Decode(raw / denom);
                    bool isLandPx = val >= landThresh;

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int slotOff = ((ty0 + dy) % bandRows) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = slotOff + tx0 + dx;
                            totalCount![idx]++;
                            if (isLandPx)
                            {
                                landSum![idx] += val;
                                landCount![idx]++;
                            }
                            else
                            {
                                seaSum![idx] += val;
                                seaCount![idx]++;
                            }
                        }
                    }
                }
            }, ct);

            if (totalCount != null)
            {
                while (flushedUpTo < dstH)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }
            }

            onRowProgress?.Invoke(1f);

            bool wrapX = ShouldWrapX(settings);
            FillEmptyCellsNearest(elevationKm, hasSamples, dstW, dstH, maxRadius: 2, wrapX);
            FillEmptyCellsNearest(landFraction, hasSamples, dstW, dstH, maxRadius: 2, wrapX);
            return new HeightmapResampleResult(elevationKm, landFraction, landOnlyMeanKm, seaOnlyMeanKm);
        }

        /// <summary>
        /// Streams a continuous scalar PNG (e.g. 16-bit heightmap, landheightmap, temperature, precip, aridity, ice)
        /// into an area-averaged float grid of size (dstW * dstH) using a row-banded ring buffer.
        /// When ignoreZero is true (e.g. LandHeightmap), zero samples represent sea and are excluded from land averaging;
        /// landFractionOut receives the fraction of non-zero samples per tile if provided.
        /// </summary>
        public static float[] ResampleContinuousScalar(
            Stream pngStream,
            int dstW,
            int dstH,
            DataScale scale,
            ImportSettings settings,
            bool ignoreZero = false,
            float[]? landFractionOut = null,
            CancellationToken ct = default,
            Action<float>? onRowProgress = null)
        {
            int total = dstW * dstH;
            float[] result = new float[total];
            bool[] hasSamples = new bool[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            int bandRows = 0;
            int flushedUpTo = 0;
            double[]? sum = null;
            int[]? count = null;
            int[]? totalCount = null;

            void FlushRow(int y)
            {
                int slotOff = (y % bandRows) * dstW;
                int dstOff = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int sIdx = slotOff + x;
                    int dIdx = dstOff + x;
                    int c = count![sIdx];
                    int tc = totalCount![sIdx];

                    if (landFractionOut != null)
                        landFractionOut[dIdx] = tc > 0 ? (float)c / tc : 0f;

                    hasSamples[dIdx] = c > 0;
                    result[dIdx] = c > 0 ? (float)(sum![sIdx] / c) : 0f;
                }

                Array.Clear(sum!, slotOff, dstW);
                Array.Clear(count!, slotOff, dstW);
                Array.Clear(totalCount!, slotOff, dstW);
            }

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);

                    bandRows = ComputeBandRows(srcH, dstH, settings.CropMinV, settings.CropMaxV);
                    int bandTotal = bandRows * dstW;
                    sum = new double[bandTotal];
                    count = new int[bandTotal];
                    totalCount = new int[bandTotal];
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                while (flushedUpTo < ty0)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }

                bool is16 = line.Header.BitDepth == 16;
                double denom = is16 ? 65535.0 : 255.0;

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    ushort raw = is16 ? line.GetGray16(sx) : line.GetGray8(sx);
                    bool isSeaZero = ignoreZero && raw == 0;
                    double val = isSeaZero ? 0.0 : scale.Decode(raw / denom);

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int slotOff = ((ty0 + dy) % bandRows) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = slotOff + tx0 + dx;
                            totalCount![idx]++;
                            if (!isSeaZero)
                            {
                                sum![idx] += val;
                                count![idx]++;
                            }
                        }
                    }
                }
            }, ct);

            if (totalCount != null)
            {
                while (flushedUpTo < dstH)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }
            }

            onRowProgress?.Invoke(1f);

            FillEmptyCellsNearest(result, hasSamples, dstW, dstH, maxRadius: 2, ShouldWrapX(settings));
            return result;
        }

        /// <summary>
        /// Streams a categorical PNG (either 8-bit class index or Colour PNG via classifier delegate)
        /// using majority-vote mode over non-zero land classes so coastlines never bleed into ocean (0).
        /// Uses a row-banded ring buffer so peak vote memory drops from hundreds of MB to ~2 MB on ultra-large maps.
        /// </summary>
        public static CategoricalResampleResult ResampleCategoricalIndex(
            Stream pngStream,
            int dstW,
            int dstH,
            int classCount,
            Func<byte, byte, byte, byte, byte>? colourClassifier,
            ImportSettings settings,
            CancellationToken ct = default,
            Action<float>? onRowProgress = null)
        {
            int total = dstW * dstH;
            byte[] outClasses = new byte[total];
            float[] seaFraction = new float[total];
            bool[] hasSamples = new bool[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            int bandRows = 0;
            int flushedUpTo = 0;
            int[]? votes = null;
            int[]? seaVotes = null;
            int[]? totalVotes = null;

            void FlushRow(int y)
            {
                int slotRow = y % bandRows;
                int slotCellOff = slotRow * dstW;
                int slotVoteOff = slotCellOff * classCount;
                int dstOff = y * dstW;

                for (int x = 0; x < dstW; x++)
                {
                    int sCell = slotCellOff + x;
                    int dCell = dstOff + x;
                    int tv = totalVotes![sCell];
                    hasSamples[dCell] = tv > 0;
                    seaFraction[dCell] = tv > 0 ? (float)seaVotes![sCell] / tv : 1f;

                    int baseOff = slotVoteOff + x * classCount;
                    int bestClass = 0;
                    int bestCount = 0;
                    for (int c = 1; c < classCount; c++)
                    {
                        int v = votes![baseOff + c];
                        if (v > bestCount)
                        {
                            bestCount = v;
                            bestClass = c;
                        }
                    }
                    outClasses[dCell] = (byte)bestClass;
                }

                Array.Clear(votes!, slotVoteOff, dstW * classCount);
                Array.Clear(seaVotes!, slotCellOff, dstW);
                Array.Clear(totalVotes!, slotCellOff, dstW);
            }

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);

                    bandRows = ComputeBandRows(srcH, dstH, settings.CropMinV, settings.CropMaxV);
                    int bandTotal = bandRows * dstW;
                    votes = new int[bandTotal * classCount];
                    seaVotes = new int[bandTotal];
                    totalVotes = new int[bandTotal];
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                while (flushedUpTo < ty0)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }

                bool useColour = colourClassifier != null;

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    byte cls;
                    if (useColour)
                    {
                        line.GetRgba8(sx, out byte r, out byte g, out byte b, out byte a);
                        cls = colourClassifier!(r, g, b, a);
                    }
                    else
                    {
                        cls = line.GetGray8(sx);
                    }

                    if (cls >= classCount) cls = 0;

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int slotOff = ((ty0 + dy) % bandRows) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = slotOff + tx0 + dx;
                            totalVotes![idx]++;
                            if (cls == 0)
                                seaVotes![idx]++;
                            else
                                votes![idx * classCount + cls]++;
                        }
                    }
                }
            }, ct);

            if (totalVotes != null)
            {
                while (flushedUpTo < dstH)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }
            }

            onRowProgress?.Invoke(1f);

            FillEmptyByteNearest(outClasses, hasSamples, dstW, dstH, maxRadius: 2, ShouldWrapX(settings));
            return new CategoricalResampleResult(outClasses, seaFraction);
        }

        /// <summary>
        /// Streams a World Orogen rivers RGBA PNG into compact per-tile hydrological metrics using a row-banded ring buffer.
        /// Preserves thin 1px rivers via max-alpha tracking and separates lake fills from linear channels.
        /// </summary>
        public static RiverCellMetrics[] ResampleRiverMetrics(
            Stream pngStream,
            int dstW,
            int dstH,
            ImportSettings settings,
            CancellationToken ct = default,
            Action<float>? onRowProgress = null)
        {
            int total = dstW * dstH;
            var metrics = new RiverCellMetrics[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            int bandRows = 0;
            int flushedUpTo = 0;
            float[]? maxAlpha = null;
            int[]? totalCount = null;
            int[]? waterCount = null;
            float[]? permSum = null;
            float[]? seasSum = null;
            float[]? lakeSum = null;

            void FlushRow(int y)
            {
                int slotOff = (y % bandRows) * dstW;
                int dstOff = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int sIdx = slotOff + x;
                    int dIdx = dstOff + x;
                    int tc = totalCount![sIdx];
                    if (tc > 0)
                    {
                        float wc = Math.Max(1, waterCount![sIdx]);
                        metrics[dIdx].MaxAlpha = maxAlpha![sIdx];
                        metrics[dIdx].WaterPixelFraction = (float)waterCount[sIdx] / tc;
                        metrics[dIdx].PermanentWeight = permSum![sIdx] / wc;
                        metrics[dIdx].SeasonalWeight = seasSum![sIdx] / wc;
                        metrics[dIdx].LakeWeight = lakeSum![sIdx] / wc;
                    }
                }

                Array.Clear(maxAlpha!, slotOff, dstW);
                Array.Clear(totalCount!, slotOff, dstW);
                Array.Clear(waterCount!, slotOff, dstW);
                Array.Clear(permSum!, slotOff, dstW);
                Array.Clear(seasSum!, slotOff, dstW);
                Array.Clear(lakeSum!, slotOff, dstW);
            }

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);

                    bandRows = ComputeBandRows(srcH, dstH, settings.CropMinV, settings.CropMaxV);
                    int bandTotal = bandRows * dstW;
                    maxAlpha = new float[bandTotal];
                    totalCount = new int[bandTotal];
                    waterCount = new int[bandTotal];
                    permSum = new float[bandTotal];
                    seasSum = new float[bandTotal];
                    lakeSum = new float[bandTotal];
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                while (flushedUpTo < ty0)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    line.GetRgba8(sx, out byte r, out byte g, out byte b, out byte a);
                    var (isWater, isPermanent, isSeasonal, isLakeColor) = ColourLayerDecoders.ClassifyRiverPixel(r, g, b, a);
                    float alpha01 = a / 255f;

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int slotOff = ((ty0 + dy) % bandRows) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = slotOff + tx0 + dx;
                            totalCount![idx]++;
                            if (isWater)
                            {
                                waterCount![idx]++;
                                if (alpha01 > maxAlpha![idx])
                                    maxAlpha[idx] = alpha01;
                                if (isLakeColor)
                                    lakeSum![idx] += alpha01;
                                else if (isPermanent)
                                    permSum![idx] += alpha01;
                                else if (isSeasonal)
                                    seasSum![idx] += alpha01;
                            }
                        }
                    }
                }
            }, ct);

            if (totalCount != null)
            {
                while (flushedUpTo < dstH)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }
            }

            onRowProgress?.Invoke(1f);
            return metrics;
        }

        /// <summary>
        /// Streams an 8-bit or 16-bit deposit richness mask combining max-pooling (to preserve narrow ore districts)
        /// with area-weighted mean (0..1) using a row-banded ring buffer.
        /// </summary>
        public static float[] ResampleMaxRichness(
            Stream pngStream,
            int dstW,
            int dstH,
            ImportSettings settings,
            CancellationToken ct = default,
            Action<float>? onRowProgress = null)
        {
            int total = dstW * dstH;
            float[] result = new float[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            int bandRows = 0;
            int flushedUpTo = 0;
            float[]? maxVal = null;
            double[]? sum = null;
            int[]? count = null;

            void FlushRow(int y)
            {
                int slotOff = (y % bandRows) * dstW;
                int dstOff = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int sIdx = slotOff + x;
                    int dIdx = dstOff + x;
                    float mean = count![sIdx] > 0 ? (float)(sum![sIdx] / count[sIdx]) : 0f;
                    result[dIdx] = 0.65f * maxVal![sIdx] + 0.35f * mean;
                }

                Array.Clear(maxVal!, slotOff, dstW);
                Array.Clear(sum!, slotOff, dstW);
                Array.Clear(count!, slotOff, dstW);
            }

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);

                    bandRows = ComputeBandRows(srcH, dstH, settings.CropMinV, settings.CropMaxV);
                    int bandTotal = bandRows * dstW;
                    maxVal = new float[bandTotal];
                    sum = new double[bandTotal];
                    count = new int[bandTotal];
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                while (flushedUpTo < ty0)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }

                bool is16 = line.Header.BitDepth == 16;
                float denom = is16 ? 65535f : 255f;

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    float v = (is16 ? line.GetGray16(sx) : line.GetGray8(sx)) / denom;

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int slotOff = ((ty0 + dy) % bandRows) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = slotOff + tx0 + dx;
                            if (v > maxVal![idx]) maxVal[idx] = v;
                            sum![idx] += v;
                            count![idx]++;
                        }
                    }
                }
            }, ct);

            if (count != null)
            {
                while (flushedUpTo < dstH)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }
            }

            onRowProgress?.Invoke(1f);
            return result;
        }

        /// <summary>
        /// Streams any RGB/RGBA PNG into an area-averaged RGB8 buffer (length dstW * dstH * 3)
        /// using a row-banded ring buffer. Used for Satellite, ColorMap, and Colour fallback analysis.
        /// </summary>
        public static byte[] ResampleRgbMean(
            Stream pngStream,
            int dstW,
            int dstH,
            ImportSettings settings,
            CancellationToken ct = default,
            Action<float>? onRowProgress = null)
        {
            int total = dstW * dstH;
            byte[] rgb = new byte[total * 3];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            int bandRows = 0;
            int flushedUpTo = 0;
            double[]? sumR = null;
            double[]? sumG = null;
            double[]? sumB = null;
            int[]? count = null;

            void FlushRow(int y)
            {
                int slotOff = (y % bandRows) * dstW;
                int dstOff = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int sIdx = slotOff + x;
                    int dIdx = dstOff + x;
                    int c = count![sIdx];
                    if (c > 0)
                    {
                        rgb[dIdx * 3] = (byte)Math.Round(sumR![sIdx] / c);
                        rgb[dIdx * 3 + 1] = (byte)Math.Round(sumG![sIdx] / c);
                        rgb[dIdx * 3 + 2] = (byte)Math.Round(sumB![sIdx] / c);
                    }
                }

                Array.Clear(sumR!, slotOff, dstW);
                Array.Clear(sumG!, slotOff, dstW);
                Array.Clear(sumB!, slotOff, dstW);
                Array.Clear(count!, slotOff, dstW);
            }

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);

                    bandRows = ComputeBandRows(srcH, dstH, settings.CropMinV, settings.CropMaxV);
                    int bandTotal = bandRows * dstW;
                    sumR = new double[bandTotal];
                    sumG = new double[bandTotal];
                    sumB = new double[bandTotal];
                    count = new int[bandTotal];
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                while (flushedUpTo < ty0)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    line.GetRgba8(sx, out byte r, out byte g, out byte b, out _);

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int slotOff = ((ty0 + dy) % bandRows) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = slotOff + tx0 + dx;
                            sumR![idx] += r;
                            sumG![idx] += g;
                            sumB![idx] += b;
                            count![idx]++;
                        }
                    }
                }
            }, ct);

            if (count != null)
            {
                while (flushedUpTo < dstH)
                {
                    FlushRow(flushedUpTo);
                    flushedUpTo++;
                }
            }

            onRowProgress?.Invoke(1f);
            return rgb;
        }

        /// <summary>
        /// Compensates World Orogen land-only layers (aridity, growing season, snow, iceSheet) whose ocean pixels
        /// are exported as 0/NaN, preventing coastal values from being diluted by ocean fraction during downscaling.
        /// </summary>
        public static void CorrectLandMaskedScalar(float[] values, float[] landFraction, float maxValue)
        {
            if (values == null || landFraction == null) return;
            int len = Math.Min(values.Length, landFraction.Length);
            for (int i = 0; i < len; i++)
            {
                float lf = landFraction[i];
                if (lf >= 0.15f && lf < 0.99f)
                {
                    float adjusted = values[i] / lf;
                    if (adjusted < 0f) adjusted = 0f;
                    else if (adjusted > maxValue) adjusted = maxValue;
                    values[i] = adjusted;
                }
            }
        }

        /// <summary>
        /// Compensates World Orogen sea-only layers (seaIce) whose land pixels are exported as 0,
        /// preventing coastal sea values from being diluted by land fraction during downscaling.
        /// </summary>
        public static void CorrectSeaMaskedScalar(float[] values, float[] landFraction, float maxValue)
        {
            if (values == null || landFraction == null) return;
            int len = Math.Min(values.Length, landFraction.Length);
            for (int i = 0; i < len; i++)
            {
                float seaFrac = 1f - landFraction[i];
                if (seaFrac >= 0.15f && seaFrac < 0.99f)
                {
                    float adjusted = values[i] / seaFrac;
                    if (adjusted < 0f) adjusted = 0f;
                    else if (adjusted > maxValue) adjusted = maxValue;
                    values[i] = adjusted;
                }
            }
        }

        private static void FillEmptyCellsNearest(float[] values, bool[] hasSamples, int w, int h, int maxRadius, bool wrapX)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    if (hasSamples[idx]) continue;
                    for (int r = 1; r <= maxRadius; r++)
                    {
                        bool found = false;
                        double s = 0;
                        int n = 0;
                        for (int dy = -r; dy <= r; dy++)
                        {
                            int ny = y + dy;
                            if (ny < 0 || ny >= h) continue;
                            for (int dx = -r; dx <= r; dx++)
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
                                if (hasSamples[ni])
                                {
                                    s += values[ni];
                                    n++;
                                    found = true;
                                }
                            }
                        }
                        if (found)
                        {
                            values[idx] = (float)(s / n);
                            break;
                        }
                    }
                }
            }
        }

        private static void FillEmptyByteNearest(byte[] values, bool[] hasSamples, int w, int h, int maxRadius, bool wrapX)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    if (hasSamples[idx]) continue;
                    for (int r = 1; r <= maxRadius; r++)
                    {
                        bool found = false;
                        for (int dy = -r; dy <= r && !found; dy++)
                        {
                            int ny = y + dy;
                            if (ny < 0 || ny >= h) continue;
                            for (int dx = -r; dx <= r; dx++)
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
                                if (hasSamples[ni] && values[ni] > 0)
                                {
                                    values[idx] = values[ni];
                                    found = true;
                                    break;
                                }
                            }
                        }
                        if (found) break;
                    }
                }
            }
        }
    }
}
