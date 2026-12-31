using System;
using System.Collections.Generic;

namespace WorldOrogenCore.Processing
{
    public enum RiverTileKind : byte
    {
        None = 0,
        RiverShallow = 1,
        LakeShallow = 2,
        LakeDeep = 3
    }

    public sealed class RiverNetworkResult
    {
        public RiverNetworkResult(RiverTileKind[] waterKind, bool[] isBank, int riverTileCount, int lakeTileCount)
        {
            WaterKind = waterKind;
            IsBank = isBank;
            RiverTileCount = riverTileCount;
            LakeTileCount = lakeTileCount;
        }

        public RiverTileKind[] WaterKind { get; }
        public bool[] IsBank { get; }
        public int RiverTileCount { get; }
        public int LakeTileCount { get; }
    }

    /// <summary>
    /// Separates inland lakes from linear rivers, scales major trunks to 1-3 tiles,
    /// enforces 4-connected river channels (zero diagonal-only breaks), bridges 1-2 tile gaps
    /// downhill toward lakes/oceans, and marks optional riverbanks.
    /// </summary>
    public static class RiverConnectivityEngine
    {
        private static readonly int[] Dx4 = { 1, -1, 0, 0 };
        private static readonly int[] Dy4 = { 0, 0, 1, -1 };

        public static RiverNetworkResult Process(
            RiverCellMetrics[] metrics,
            bool[] isLand,
            float[] elevationKm,
            int width,
            int height,
            ImportSettings settings)
        {
            int total = width * height;
            var rawWater = new bool[total];
            var riverStrength = new byte[total];
            var isLakeMask = new bool[total];

            float detail = Math.Max(0f, Math.Min(1f, settings.RiverDetail));
            // Lower detail => stricter threshold (only biggest trunks); higher detail => keep thin tributaries.
            float minAlpha = 0.72f - detail * 0.56f;      // 0.72 (low) .. 0.16 (high)
            float minScore = 0.24f - detail * 0.22f;      // 0.24 (low) .. 0.02 (high)

            // Step 1: Identify candidate inland water cells from resampled metrics.
            for (int i = 0; i < total; i++)
            {
                if (!isLand[i]) continue;
                RiverCellMetrics m = metrics[i];
                if (m.MaxAlpha <= 0f) continue;

                float effectiveScore = m.MaxAlpha * Math.Max(m.WaterPixelFraction, 0.08f);
                // Keep thin 1px rivers if their alpha is very strong even when sub-pixel fraction is tiny.
                bool strongThinLine = m.MaxAlpha >= Math.Max(0.45f, minAlpha) && m.WaterPixelFraction > 0f;
                bool lakePixel = m.LakeWeight >= 0.45f && m.WaterPixelFraction >= 0.25f;

                if (lakePixel || strongThinLine || effectiveScore >= minScore)
                {
                    rawWater[i] = true;
                    isLakeMask[i] = lakePixel;

                    // Discharge tier 1..MaxRiverWidthTiles
                    int maxW = Math.Max(1, Math.Min(3, settings.MaxRiverWidthTiles));
                    if (m.WaterPixelFraction >= 0.55f && maxW >= 3)
                        riverStrength[i] = 3;
                    else if (m.WaterPixelFraction >= 0.28f && maxW >= 2)
                        riverStrength[i] = 2;
                    else
                        riverStrength[i] = 1;
                }
            }

            // Step 2: Distance transform inside rawWater to separate broad lakes from narrow river channels.
            int[] dist = ComputeInlandDistance(rawWater, width, height);
            var waterKind = new RiverTileKind[total];
            var visited = new bool[total];
            var queue = new Queue<int>();
            var comp = new List<int>();

            for (int i = 0; i < total; i++)
            {
                if (!rawWater[i] || visited[i]) continue;
                comp.Clear();
                queue.Enqueue(i);
                visited[i] = true;
                int maxDist = 0;
                int lakeWeightHits = 0;

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    comp.Add(cur);
                    if (dist[cur] > maxDist) maxDist = dist[cur];
                    if (isLakeMask[cur]) lakeWeightHits++;

                    int cx = cur % width;
                    int cy = cur / width;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = cy + dy;
                        if (ny < 0 || ny >= height) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = cx + dx;
                            if (nx < 0 || nx >= width) continue;
                            int ni = ny * width + nx;
                            if (rawWater[ni] && !visited[ni])
                            {
                                visited[ni] = true;
                                queue.Enqueue(ni);
                            }
                        }
                    }
                }

                int minX = width, maxX = 0, minY = height, maxY = 0;
                foreach (int idx in comp)
                {
                    int x = idx % width;
                    int y = idx / width;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
                int maxSpan = Math.Max(1, Math.Max(maxX - minX + 1, maxY - minY + 1));
                bool isCompact = (comp.Count / (double)maxSpan) >= 2.6;

                bool componentIsLake =
                    (maxDist >= 3 && comp.Count >= 9) ||
                    (lakeWeightHits >= Math.Max(4, comp.Count / 2) && comp.Count >= 5) ||
                    (maxDist >= 2 && comp.Count >= 6 && isCompact);
                if (componentIsLake)
                {
                    foreach (int idx in comp)
                    {
                        if (isLakeMask[idx] || dist[idx] >= 2)
                            waterKind[idx] = dist[idx] >= 3 ? RiverTileKind.LakeDeep : RiverTileKind.LakeShallow;
                        else
                            waterKind[idx] = RiverTileKind.RiverShallow;
                    }
                }
                else
                {
                    foreach (int idx in comp)
                        waterKind[idx] = RiverTileKind.RiverShallow;
                }
            }

            // Step 3: Optional widening of major river trunks (width 2 or 3) on gentle terrain.
            var dilated = (RiverTileKind[])waterKind.Clone();
            double hillsThresh = settings.HillsMaxKm + settings.SeaLevelOffsetKm;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = y * width + x;
                    if (waterKind[idx] != RiverTileKind.RiverShallow) continue;
                    byte tier = riverStrength[idx];
                    if (tier <= 1) continue;

                    int limit = tier == 3 ? 2 : 1; // Tier 2 widens orthogonally along lowest side; Tier 3 widens symmetrically.
                    int added = 0;
                    for (int k = 0; k < 4 && added < limit; k++)
                    {
                        int nx = x + Dx4[k];
                        int ny = y + Dy4[k];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        int ni = ny * width + nx;
                        if (!isLand[ni] || dilated[ni] != RiverTileKind.None) continue;
                        if (elevationKm[ni] >= hillsThresh) continue;
                        dilated[ni] = RiverTileKind.RiverShallow;
                        added++;
                    }
                }
            }
            waterKind = dilated;

            // Step 4: Enforce 4-connectivity (eliminate diagonal-only river steps).
            for (int y = 0; y < height - 1; y++)
            {
                for (int x = 0; x < width - 1; x++)
                {
                    int i00 = y * width + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + width;
                    int i11 = i01 + 1;

                    bool w00 = IsWaterOrOcean(i00, waterKind, isLand);
                    bool w10 = IsWaterOrOcean(i10, waterKind, isLand);
                    bool w01 = IsWaterOrOcean(i01, waterKind, isLand);
                    bool w11 = IsWaterOrOcean(i11, waterKind, isLand);

                    if (w00 && w11 && !w10 && !w01)
                    {
                        int carve = elevationKm[i10] <= elevationKm[i01] ? i10 : i01;
                        if (isLand[carve])
                            waterKind[carve] = RiverTileKind.RiverShallow;
                    }
                    else if (w10 && w01 && !w00 && !w11)
                    {
                        int carve = elevationKm[i00] <= elevationKm[i11] ? i00 : i11;
                        if (isLand[carve])
                            waterKind[carve] = RiverTileKind.RiverShallow;
                    }
                }
            }

            // Step 5: Bridge 1-to-2 tile gaps downhill toward nearby rivers, lakes, or ocean.
            var toBridge = new List<int>();
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = y * width + x;
                    if (waterKind[idx] != RiverTileKind.RiverShallow) continue;

                    int orthoWater = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = x + Dx4[k];
                        int ny = y + Dy4[k];
                        if (nx >= 0 && nx < width && ny >= 0 && ny < height && IsWaterOrOcean(ny * width + nx, waterKind, isLand))
                            orthoWater++;
                    }

                    // Endpoint (0 or 1 orthogonal water neighbor): attempt to bridge to nearest water within Chebyshev dist 2.
                    if (orthoWater <= 1)
                    {
                        int bestBridge = -1;
                        float bestScore = float.MaxValue;
                        for (int dy = -2; dy <= 2; dy++)
                        {
                            int ny = y + dy;
                            if (ny < 0 || ny >= height) continue;
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                int distCheb = Math.Max(Math.Abs(dx), Math.Abs(dy));
                                if (distCheb != 2) continue;
                                int nx = x + dx;
                                if (nx < 0 || nx >= width) continue;
                                int target = ny * width + nx;
                                if (!IsWaterOrOcean(target, waterKind, isLand)) continue;

                                // Pick midpoint between (x,y) and (nx,ny)
                                int mx = x + Math.Sign(dx);
                                int my = y + Math.Sign(dy);
                                int mid = my * width + mx;
                                if (!isLand[mid] || waterKind[mid] != RiverTileKind.None) continue;

                                float score = elevationKm[mid] + (elevationKm[target] - elevationKm[idx]) * 0.5f;
                                if (score < bestScore)
                                {
                                    bestScore = score;
                                    bestBridge = mid;
                                }
                            }
                        }

                        if (bestBridge >= 0)
                            toBridge.Add(bestBridge);
                    }
                }
            }

            foreach (int b in toBridge)
                waterKind[b] = RiverTileKind.RiverShallow;

            // Step 5b: Re-verify 4-connectivity after bridging.
            for (int y = 0; y < height - 1; y++)
            {
                for (int x = 0; x < width - 1; x++)
                {
                    int i00 = y * width + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + width;
                    int i11 = i01 + 1;

                    bool w00 = IsWaterOrOcean(i00, waterKind, isLand);
                    bool w10 = IsWaterOrOcean(i10, waterKind, isLand);
                    bool w01 = IsWaterOrOcean(i01, waterKind, isLand);
                    bool w11 = IsWaterOrOcean(i11, waterKind, isLand);

                    if (w00 && w11 && !w10 && !w01)
                    {
                        int carve = elevationKm[i10] <= elevationKm[i01] ? i10 : i01;
                        if (isLand[carve]) waterKind[carve] = RiverTileKind.RiverShallow;
                    }
                    else if (w10 && w01 && !w00 && !w11)
                    {
                        int carve = elevationKm[i00] <= elevationKm[i11] ? i00 : i11;
                        if (isLand[carve]) waterKind[carve] = RiverTileKind.RiverShallow;
                    }
                }
            }

            // Step 6: Mark riverbanks & count final tiles.
            var isBank = new bool[total];
            int riverCount = 0;
            int lakeCount = 0;

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = y * width + x;
                    RiverTileKind wk = waterKind[idx];
                    if (wk == RiverTileKind.RiverShallow) riverCount++;
                    else if (wk == RiverTileKind.LakeShallow || wk == RiverTileKind.LakeDeep) lakeCount++;
                    else continue;

                    if (settings.RiverBankStyle == RiverBankStyle.None) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = x + Dx4[k];
                        int ny = y + Dy4[k];
                        if (nx < 0 || nx >= width || ny < 0 || ny >= height) continue;
                        int ni = ny * width + nx;
                        if (isLand[ni] && waterKind[ni] == RiverTileKind.None && elevationKm[ni] < hillsThresh)
                            isBank[ni] = true;
                    }
                }
            }

            return new RiverNetworkResult(waterKind, isBank, riverCount, lakeCount);
        }

        private static bool IsWaterOrOcean(int idx, RiverTileKind[] waterKind, bool[] isLand)
            => !isLand[idx] || waterKind[idx] != RiverTileKind.None;

        private static int[] ComputeInlandDistance(bool[] mask, int w, int h)
        {
            int[] dist = new int[w * h];
            const int inf = 100000;

            for (int i = 0; i < dist.Length; i++)
                dist[i] = mask[i] ? inf : 0;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    if (dist[idx] == 0) continue;
                    int d = dist[idx];
                    if (x > 0 && dist[idx - 1] + 1 < d) d = dist[idx - 1] + 1;
                    if (y > 0 && dist[idx - w] + 1 < d) d = dist[idx - w] + 1;
                    dist[idx] = d;
                }
            }

            for (int y = h - 1; y >= 0; y--)
            {
                for (int x = w - 1; x >= 0; x--)
                {
                    int idx = y * w + x;
                    if (dist[idx] == 0) continue;
                    int d = dist[idx];
                    if (x + 1 < w && dist[idx + 1] + 1 < d) d = dist[idx + 1] + 1;
                    if (y + 1 < h && dist[idx + w] + 1 < d) d = dist[idx + w] + 1;
                    dist[idx] = d;
                }
            }

            return dist;
        }
    }
}
