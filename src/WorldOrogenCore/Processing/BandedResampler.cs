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

        /// <summary>
        /// Streams a signed elevation heightmap PNG (e.g. -11..+9 km) using majority-vote land/sea
        /// classification and separate land-only / sea-only means so deep trenches never pull coastlines underwater.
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
            double[] landSum = new double[total];
            int[] landCount = new int[total];
            double[] seaSum = new double[total];
            int[] seaCount = new int[total];
            int[] totalCount = new int[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;
            double seaLevel = settings.SeaLevelOffsetKm;

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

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
                        int rowOff = (ty0 + dy) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = rowOff + tx0 + dx;
                            totalCount[idx]++;
                            if (isLandPx)
                            {
                                landSum[idx] += val;
                                landCount[idx]++;
                            }
                            else
                            {
                                seaSum[idx] += val;
                                seaCount[idx]++;
                            }
                        }
                    }
                }
            }, ct);

            onRowProgress?.Invoke(1f);

            float[] elevationKm = new float[total];
            float[] landFraction = new float[total];
            float[] landOnlyMeanKm = new float[total];
            float[] seaOnlyMeanKm = new float[total];

            for (int i = 0; i < total; i++)
            {
                int tc = totalCount[i];
                int lc = landCount[i];
                int sc = seaCount[i];

                landFraction[i] = tc > 0 ? (float)lc / tc : 0f;
                landOnlyMeanKm[i] = lc > 0
                    ? (float)Math.Max(seaLevel + 0.001, landSum[i] / lc)
                    : (float)(seaLevel + 0.02);
                seaOnlyMeanKm[i] = sc > 0
                    ? (float)Math.Min(seaLevel - 0.001, seaSum[i] / sc)
                    : (float)(seaLevel - 0.5);

                elevationKm[i] = (lc * 2 >= tc && tc > 0) ? landOnlyMeanKm[i] : seaOnlyMeanKm[i];
            }

            FillEmptyCellsNearest(elevationKm, totalCount, dstW, dstH, maxRadius: 2);
            FillEmptyCellsNearest(landFraction, totalCount, dstW, dstH, maxRadius: 2);
            return new HeightmapResampleResult(elevationKm, landFraction, landOnlyMeanKm, seaOnlyMeanKm);
        }

        /// <summary>
        /// Streams a continuous scalar PNG (e.g. 16-bit heightmap, landheightmap, temperature, precip, aridity, ice)
        /// into an area-averaged float grid of size (dstW * dstH).
        /// When ignoreZero is true (e.g. LandHeightmap), zero samples represent sea and are excluded from land averaging;
        /// landMaskOut receives the fraction of non-zero samples per tile if provided.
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
            double[] sum = new double[total];
            int[] count = new int[total];
            int[] totalCount = new int[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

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
                        int rowOff = (ty0 + dy) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = rowOff + tx0 + dx;
                            totalCount[idx]++;
                            if (!isSeaZero)
                            {
                                sum[idx] += val;
                                count[idx]++;
                            }
                        }
                    }
                }
            }, ct);

            onRowProgress?.Invoke(1f);

            float[] result = new float[total];
            for (int i = 0; i < total; i++)
            {
                if (landFractionOut != null)
                    landFractionOut[i] = totalCount[i] > 0 ? (float)count[i] / totalCount[i] : 0f;

                if (count[i] > 0)
                    result[i] = (float)(sum[i] / count[i]);
                else
                    result[i] = 0f;
            }

            FillEmptyCellsNearest(result, count, dstW, dstH, maxRadius: 2);
            return result;
        }

        /// <summary>
        /// Streams a categorical PNG (either 8-bit class index or Colour PNG via classifier delegate)
        /// using majority-vote mode over non-zero land classes so coastlines never bleed into ocean (0).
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
            int[] votes = new int[total * classCount];
            int[] seaVotes = new int[total];
            int[] totalVotes = new int[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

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
                        int rowOff = (ty0 + dy) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = rowOff + tx0 + dx;
                            totalVotes[idx]++;
                            if (cls == 0)
                                seaVotes[idx]++;
                            else
                                votes[idx * classCount + cls]++;
                        }
                    }
                }
            }, ct);

            onRowProgress?.Invoke(1f);

            byte[] outClasses = new byte[total];
            float[] seaFraction = new float[total];

            for (int i = 0; i < total; i++)
            {
                int tv = totalVotes[i];
                seaFraction[i] = tv > 0 ? (float)seaVotes[i] / tv : 1f;

                int baseOff = i * classCount;
                int bestClass = 0;
                int bestCount = 0;
                for (int c = 1; c < classCount; c++)
                {
                    int v = votes[baseOff + c];
                    if (v > bestCount)
                    {
                        bestCount = v;
                        bestClass = c;
                    }
                }
                outClasses[i] = (byte)bestClass;
            }

            // Fill rare zero-hit cells from neighboring tiles.
            FillEmptyByteNearest(outClasses, totalVotes, dstW, dstH, maxRadius: 2);
            return new CategoricalResampleResult(outClasses, seaFraction);
        }

        /// <summary>
        /// Streams a World Orogen rivers RGBA PNG into compact per-tile hydrological metrics.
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
            int[] totalCount = new int[total];
            int[] waterCount = new int[total];
            float[] permSum = new float[total];
            float[] seasSum = new float[total];
            float[] lakeSum = new float[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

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
                        int rowOff = (ty0 + dy) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = rowOff + tx0 + dx;
                            totalCount[idx]++;
                            if (isWater)
                            {
                                waterCount[idx]++;
                                if (alpha01 > metrics[idx].MaxAlpha)
                                    metrics[idx].MaxAlpha = alpha01;
                                if (isLakeColor)
                                    lakeSum[idx] += alpha01;
                                else if (isPermanent)
                                    permSum[idx] += alpha01;
                                else if (isSeasonal)
                                    seasSum[idx] += alpha01;
                            }
                        }
                    }
                }
            }, ct);

            onRowProgress?.Invoke(1f);

            for (int i = 0; i < total; i++)
            {
                int tc = totalCount[i];
                if (tc > 0)
                {
                    metrics[i].WaterPixelFraction = (float)waterCount[i] / tc;
                    float wc = Math.Max(1, waterCount[i]);
                    metrics[i].PermanentWeight = permSum[i] / wc;
                    metrics[i].SeasonalWeight = seasSum[i] / wc;
                    metrics[i].LakeWeight = lakeSum[i] / wc;
                }
            }

            return metrics;
        }

        /// <summary>
        /// Streams an 8-bit or 16-bit deposit richness mask combining max-pooling (to preserve narrow ore districts)
        /// with area-weighted mean (0..1).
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
            float[] maxVal = new float[total];
            double[] sum = new double[total];
            int[] count = new int[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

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
                        int rowOff = (ty0 + dy) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = rowOff + tx0 + dx;
                            if (v > maxVal[idx]) maxVal[idx] = v;
                            sum[idx] += v;
                            count[idx]++;
                        }
                    }
                }
            }, ct);

            onRowProgress?.Invoke(1f);

            float[] result = new float[total];
            for (int i = 0; i < total; i++)
            {
                float mean = count[i] > 0 ? (float)(sum[i] / count[i]) : 0f;
                result[i] = 0.65f * maxVal[i] + 0.35f * mean;
            }
            return result;
        }

        /// <summary>
        /// Streams any RGB/RGBA PNG into an area-averaged RGB8 buffer (length dstW * dstH * 3).
        /// Used for Satellite, ColorMap, and Colour fallback analysis.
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
            double[] sumR = new double[total];
            double[] sumG = new double[total];
            double[] sumB = new double[total];
            int[] count = new int[total];

            int[]? mapStart = null;
            int[]? mapCount = null;
            int srcW = 0, srcH = 0;
            int nextTick = 0;

            StreamingPngDecoder.DecodeRows(pngStream, (sy, line) =>
            {
                if (mapStart == null)
                {
                    srcW = line.Width;
                    srcH = line.Header.Height;
                    nextTick = Math.Max(1, srcH / 16);
                    ComputeXMapping(srcW, dstW, settings.CenterLongitudeDeg, settings.CropMinU, settings.CropMaxU, out mapStart, out mapCount);
                }

                ReportRowProgress(onRowProgress, sy, srcH, ref nextTick);

                if (!TryGetYRange(sy, srcH, dstH, settings.CropMinV, settings.CropMaxV, out int ty0, out int tyCount))
                    return;

                for (int sx = 0; sx < srcW; sx++)
                {
                    int tx0 = mapStart[sx];
                    if (tx0 < 0) continue;
                    int txCount = mapCount![sx];

                    line.GetRgba8(sx, out byte r, out byte g, out byte b, out _);

                    for (int dy = 0; dy < tyCount; dy++)
                    {
                        int rowOff = (ty0 + dy) * dstW;
                        for (int dx = 0; dx < txCount; dx++)
                        {
                            int idx = rowOff + tx0 + dx;
                            sumR[idx] += r;
                            sumG[idx] += g;
                            sumB[idx] += b;
                            count[idx]++;
                        }
                    }
                }
            }, ct);

            onRowProgress?.Invoke(1f);

            byte[] rgb = new byte[total * 3];
            for (int i = 0; i < total; i++)
            {
                int c = count[i];
                if (c > 0)
                {
                    rgb[i * 3] = (byte)Math.Round(sumR[i] / c);
                    rgb[i * 3 + 1] = (byte)Math.Round(sumG[i] / c);
                    rgb[i * 3 + 2] = (byte)Math.Round(sumB[i] / c);
                }
            }
            return rgb;
        }

        private static void FillEmptyCellsNearest(float[] values, int[] counts, int w, int h, int maxRadius)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    if (counts[idx] > 0) continue;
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
                                int nx = (x + dx + w) % w;
                                int ni = ny * w + nx;
                                if (counts[ni] > 0)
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

        private static void FillEmptyByteNearest(byte[] values, int[] counts, int w, int h, int maxRadius)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    if (counts[idx] > 0) continue;
                    for (int r = 1; r <= maxRadius; r++)
                    {
                        bool found = false;
                        for (int dy = -r; dy <= r && !found; dy++)
                        {
                            int ny = y + dy;
                            if (ny < 0 || ny >= h) continue;
                            for (int dx = -r; dx <= r; dx++)
                            {
                                int nx = (x + dx + w) % w;
                                int ni = ny * w + nx;
                                if (counts[ni] > 0 && values[ni] > 0)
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
