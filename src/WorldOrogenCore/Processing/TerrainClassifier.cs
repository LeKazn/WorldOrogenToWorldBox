using System;
using System.Collections.Generic;

namespace WorldOrogenCore.Processing
{
    public sealed class TerrainGrid
    {
        public TerrainGrid(
            int width,
            int height,
            string[] baseTiles,
            bool[] isLand,
            float[] elevationKm,
            bool[] isCoastalSand,
            RiverNetworkResult? rivers)
        {
            Width = width;
            Height = height;
            BaseTiles = baseTiles;
            IsLand = isLand;
            ElevationKm = elevationKm;
            IsCoastalSand = isCoastalSand;
            Rivers = rivers;
        }

        public int Width { get; }
        public int Height { get; }
        public string[] BaseTiles { get; }
        public bool[] IsLand { get; }
        public float[] ElevationKm { get; }
        public bool[] IsCoastalSand { get; }
        public RiverNetworkResult? Rivers { get; }
    }

    /// <summary>
    /// Converts resampled relief inputs (heightmap, landheightmap, landmask, colormap, or inferred mask)
    /// into WorldBox base TileTypes with synthesized ocean bathymetry when sea-floor depth is absent.
    /// </summary>
    public static class TerrainClassifier
    {
        public static TerrainGrid Classify(
            int width,
            int height,
            float[]? heightmapKm,
            float[]? landHeightmapKm,
            float[]? landHeightFraction,
            float[]? landMask01,
            bool[]? fallbackIsLand,
            float[]? fallbackElevKm,
            RiverCellMetrics[]? riverMetrics,
            ImportSettings settings,
            HeightmapResampleResult? heightmapRes = null)
        {
            int total = width * height;
            var isLand = new bool[total];
            var elevKm = new float[total];
            double seaLevel = settings.SeaLevelOffsetKm;
            bool wrapX = (settings.CropMaxU - settings.CropMinU) >= 0.999;

            // Step 1: Resolve land mask & elevation in priority order.
            if (heightmapRes != null)
            {
                bool useLandMask = landMask01 != null && Math.Abs(seaLevel) < 0.0005;
                for (int i = 0; i < total; i++)
                {
                    if (useLandMask)
                    {
                        bool land = landMask01![i] >= 0.5f;
                        isLand[i] = land;
                        elevKm[i] = land ? heightmapRes.LandOnlyMeanKm[i] : heightmapRes.SeaOnlyMeanKm[i];
                    }
                    else
                    {
                        isLand[i] = heightmapRes.LandFraction[i] >= 0.5f;
                        elevKm[i] = heightmapRes.ElevationKm[i];
                    }
                }
            }
            else if (heightmapKm != null)
            {
                for (int i = 0; i < total; i++)
                {
                    float h = heightmapKm[i];
                    elevKm[i] = h;
                    isLand[i] = h >= seaLevel - 0.00025;
                }
            }
            else if (landHeightmapKm != null)
            {
                for (int i = 0; i < total; i++)
                {
                    float lf = landHeightFraction != null ? landHeightFraction[i] : (landHeightmapKm[i] > 0f ? 1f : 0f);
                    bool land = lf >= 0.5f && landHeightmapKm[i] >= seaLevel;
                    isLand[i] = land;
                    elevKm[i] = land ? Math.Max((float)seaLevel + 0.01f, landHeightmapKm[i]) : -1f;
                }
                SynthesizeOceanBathymetry(isLand, elevKm, width, height, wrapX);
            }
            else if (landMask01 != null)
            {
                for (int i = 0; i < total; i++)
                {
                    bool land = landMask01[i] >= 0.5f;
                    isLand[i] = land;
                    elevKm[i] = land ? 0.45f : -1f;
                }
                SynthesizeOceanBathymetry(isLand, elevKm, width, height, wrapX);
            }
            else if (fallbackIsLand != null)
            {
                for (int i = 0; i < total; i++)
                {
                    bool land = fallbackIsLand[i];
                    isLand[i] = land;
                    elevKm[i] = land
                        ? (fallbackElevKm != null ? Math.Max(0.02f, fallbackElevKm[i]) : 0.45f)
                        : (fallbackElevKm != null ? Math.Min(-0.1f, fallbackElevKm[i]) : -1f);
                }

                // If fallback had no meaningful ocean depth variation, synthesize bathymetry from coast distance.
                bool hasDeep = false;
                for (int i = 0; i < total; i++)
                {
                    if (!isLand[i] && elevKm[i] < settings.DeepOceanMaxKm)
                    {
                        hasDeep = true;
                        break;
                    }
                }
                if (!hasDeep)
                    SynthesizeOceanBathymetry(isLand, elevKm, width, height, wrapX);
            }
            else
            {
                // Pure single-layer rivers-only fallback: gentle habitable landmass surrounded by a shallow rim.
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int i = y * width + x;
                        bool edgeOcean = x < 2 || x >= width - 2 || y < 2 || y >= height - 2;
                        isLand[i] = !edgeOcean;
                        elevKm[i] = edgeOcean ? -0.8f : 0.4f;
                    }
                }
                SynthesizeOceanBathymetry(isLand, elevKm, width, height, wrapX);
            }

            // Step 2: Classify base tiles from elevation thresholds.
            var baseTiles = new string[total];
            var isCoastalSand = new bool[total];

            double deepMax = settings.DeepOceanMaxKm + seaLevel;
            double closeMax = settings.CloseOceanMaxKm + seaLevel;
            double beachMax = settings.BeachMaxKm + seaLevel;
            double soilLowMax = settings.SoilLowMaxKm + seaLevel;
            double soilHighMax = settings.SoilHighMaxKm + seaLevel;
            double hillsMax = settings.HillsMaxKm + seaLevel;
            double mtnMax = settings.MountainsMaxKm + seaLevel;

            for (int i = 0; i < total; i++)
            {
                float h = elevKm[i];
                if (!isLand[i])
                {
                    if (h < deepMax) baseTiles[i] = "deep_ocean";
                    else if (h < closeMax) baseTiles[i] = "close_ocean";
                    else baseTiles[i] = "shallow_waters";
                }
                else
                {
                    if (h < beachMax)
                    {
                        baseTiles[i] = "sand";
                        isCoastalSand[i] = true;
                    }
                    else if (h < soilLowMax) baseTiles[i] = "soil_low";
                    else if (h < soilHighMax) baseTiles[i] = "soil_high";
                    else if (h < hillsMax) baseTiles[i] = "hills";
                    else if (h < mtnMax || !settings.EnableSummit) baseTiles[i] = "mountains";
                    else baseTiles[i] = "summit";
                }
            }

            // Step 3: Optional beach width expansion along gentle shorelines (only over low-elevation soil_low).
            if (settings.BeachWidthTiles > 0)
            {
                int beachW = Math.Min(3, settings.BeachWidthTiles);
                double maxBeachExpandElev = seaLevel + Math.Max(settings.BeachMaxKm, 0.46);
                int[] coastDist = ComputeDistanceToSea(isLand, width, height, wrapX);
                for (int i = 0; i < total; i++)
                {
                    if (isLand[i] && coastDist[i] >= 1 && coastDist[i] <= beachW &&
                        baseTiles[i] == "soil_low" && elevKm[i] <= maxBeachExpandElev)
                    {
                        baseTiles[i] = "sand";
                        isCoastalSand[i] = true;
                    }
                }
            }

            // Step 4: Carve connected rivers & lakes (and optional riverbanks).
            RiverNetworkResult? rivers = null;
            if (riverMetrics != null)
            {
                rivers = RiverConnectivityEngine.Process(riverMetrics, isLand, elevKm, width, height, settings);
                for (int i = 0; i < total; i++)
                {
                    switch (rivers.WaterKind[i])
                    {
                        case RiverTileKind.RiverShallow:
                        case RiverTileKind.LakeShallow:
                            baseTiles[i] = "shallow_waters";
                            isCoastalSand[i] = false;
                            break;
                        case RiverTileKind.LakeDeep:
                            baseTiles[i] = "close_ocean";
                            isCoastalSand[i] = false;
                            break;
                    }

                    if (rivers.IsBank[i] && rivers.WaterKind[i] == RiverTileKind.None)
                    {
                        if (settings.RiverBankStyle == RiverBankStyle.Sand && baseTiles[i] == "soil_low")
                        {
                            baseTiles[i] = "sand";
                            isCoastalSand[i] = true;
                        }
                        else if (settings.RiverBankStyle == RiverBankStyle.FertileSoil && baseTiles[i] == "sand")
                        {
                            baseTiles[i] = "soil_low";
                            isCoastalSand[i] = false;
                        }
                    }
                }
            }

            return new TerrainGrid(width, height, baseTiles, isLand, elevKm, isCoastalSand, rivers);
        }

        private static void SynthesizeOceanBathymetry(bool[] isLand, float[] elevKm, int width, int height, bool wrapX)
        {
            int total = width * height;
            int[] dist = new int[total];
            var queue = new Queue<int>();
            const int inf = 100000;

            for (int i = 0; i < total; i++)
            {
                if (isLand[i])
                {
                    dist[i] = 0;
                    queue.Enqueue(i);
                }
                else
                {
                    dist[i] = inf;
                }
            }

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                int cx = cur % width;
                int cy = cur / width;
                int nd = dist[cur] + 1;

                // Horizontal wrap only for full-globe equirectangular maps.
                if (wrapX)
                {
                    int left = cy * width + ((cx - 1 + width) % width);
                    int right = cy * width + ((cx + 1) % width);
                    if (nd < dist[left]) { dist[left] = nd; queue.Enqueue(left); }
                    if (nd < dist[right]) { dist[right] = nd; queue.Enqueue(right); }
                }
                else
                {
                    if (cx > 0)
                    {
                        int left = cur - 1;
                        if (nd < dist[left]) { dist[left] = nd; queue.Enqueue(left); }
                    }
                    if (cx + 1 < width)
                    {
                        int right = cur + 1;
                        if (nd < dist[right]) { dist[right] = nd; queue.Enqueue(right); }
                    }
                }

                if (cy > 0)
                {
                    int up = (cy - 1) * width + cx;
                    if (nd < dist[up]) { dist[up] = nd; queue.Enqueue(up); }
                }
                if (cy + 1 < height)
                {
                    int down = (cy + 1) * width + cx;
                    if (nd < dist[down]) { dist[down] = nd; queue.Enqueue(down); }
                }
            }

            for (int i = 0; i < total; i++)
            {
                if (isLand[i]) continue;
                int d = dist[i];
                if (d <= 2) elevKm[i] = -0.15f;       // shallow_waters
                else if (d <= 6) elevKm[i] = -1.2f;   // close_ocean
                else elevKm[i] = -4.0f;               // deep_ocean
            }
        }

        private static int[] ComputeDistanceToSea(bool[] isLand, int width, int height, bool wrapX)
        {
            int total = width * height;
            int[] dist = new int[total];
            var queue = new Queue<int>();
            const int inf = 100000;

            for (int i = 0; i < total; i++)
            {
                if (!isLand[i])
                {
                    dist[i] = 0;
                    queue.Enqueue(i);
                }
                else
                {
                    dist[i] = inf;
                }
            }

            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                int cx = cur % width;
                int cy = cur / width;
                int nd = dist[cur] + 1;

                if (wrapX)
                {
                    int left = cy * width + ((cx - 1 + width) % width);
                    int right = cy * width + ((cx + 1) % width);
                    if (nd < dist[left]) { dist[left] = nd; queue.Enqueue(left); }
                    if (nd < dist[right]) { dist[right] = nd; queue.Enqueue(right); }
                }
                else
                {
                    if (cx > 0)
                    {
                        int left = cur - 1;
                        if (nd < dist[left]) { dist[left] = nd; queue.Enqueue(left); }
                    }
                    if (cx + 1 < width)
                    {
                        int right = cur + 1;
                        if (nd < dist[right]) { dist[right] = nd; queue.Enqueue(right); }
                    }
                }

                if (cy > 0)
                {
                    int up = (cy - 1) * width + cx;
                    if (nd < dist[up]) { dist[up] = nd; queue.Enqueue(up); }
                }
                if (cy + 1 < height)
                {
                    int down = (cy + 1) * width + cx;
                    if (nd < dist[down]) { dist[down] = nd; queue.Enqueue(down); }
                }
            }

            return dist;
        }
    }
}
