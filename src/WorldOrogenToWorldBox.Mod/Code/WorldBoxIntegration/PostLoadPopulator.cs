using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using WorldOrogenCore.Output;

namespace WorldOrogenToWorldBox.Mod.WorldBoxIntegration
{
    /// <summary>
    /// Frame-budgeted (~8 ms/frame) coroutine that populates native WorldBox 0.51.2 mineral deposits,
    /// biome flora (trees/bushes/plants), and capped wildlife after SaveManager.loadMapFromBytes completes.
    /// </summary>
    public static class PostLoadPopulator
    {
        private const long FrameBudgetMs = 8;
        private const int MaxLoggedWarnings = 10;

        public static IEnumerator PopulateCoroutine(
            WorldBlueprint blueprint,
            Func<bool> isCancelled,
            Action<float, string> onProgress,
            Action<string> onLog)
        {
            if (blueprint == null) yield break;
            yield return PopulateCoroutine(
                blueprint.HeightTiles,
                blueprint.Minerals,
                blueprint.Flora,
                blueprint.Wildlife,
                isCancelled,
                onProgress,
                onLog);
        }

        public static IEnumerator PopulateCoroutine(
            int heightTiles,
            IReadOnlyList<MineralPlacement> minerals,
            IReadOnlyList<FloraPlacement> flora,
            IReadOnlyList<WildlifePlacement> wildlife,
            Func<bool> isCancelled,
            Action<float, string> onProgress,
            Action<string> onLog)
        {
            int h = heightTiles;
            var sw = new Stopwatch();
            int warningsLogged = 0;

            int mineralsPlaced = 0;
            int floraPlaced = 0;
            int wildlifePlaced = 0;

            // Step 1: Mineral deposits (progress 0.65 .. 0.77)
            int mineralTotal = minerals != null ? minerals.Count : 0;
            sw.Restart();
            for (int i = 0; i < mineralTotal; i++)
            {
                if (isCancelled != null && isCancelled()) yield break;

                MineralPlacement mp = minerals[i];
                int yWb = h - 1 - mp.Y;
                WorldTile tile = World.world.GetTile(mp.X, yWb);

                if (tile != null && tile.Type != null && tile.Type.ground && !tile.Type.liquid && tile.building == null)
                {
                    try
                    {
                        BuildingAsset asset = WorldBoxAssetCatalog.ResolveMineralBuilding(mp.Kind);
                        if (asset != null)
                        {
                            World.world.buildings.addBuilding(asset, tile);
                            mineralsPlaced++;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogWarnOnce(ref warningsLogged, onLog, "Mineral placement warning: " + ex.Message);
                    }
                }

                if (sw.ElapsedMilliseconds >= FrameBudgetMs)
                {
                    float frac = 0.65f + 0.12f * ((i + 1f) / Math.Max(1, mineralTotal));
                    onProgress?.Invoke(frac, $"Minerals ({i + 1}/{mineralTotal})...");
                    yield return null;
                    sw.Restart();
                }
            }

            // Step 2: Trees, bushes, and biome flora (progress 0.77 .. 0.92)
            int floraTotal = flora != null ? flora.Count : 0;
            sw.Restart();
            for (int i = 0; i < floraTotal; i++)
            {
                if (isCancelled != null && isCancelled()) yield break;

                FloraPlacement fp = flora[i];
                int yWb = h - 1 - fp.Y;
                WorldTile tile = World.world.GetTile(fp.X, yWb);

                if (tile != null && tile.Type != null && tile.Type.ground && !tile.Type.liquid && tile.building == null)
                {
                    try
                    {
                        BuildingAsset asset = WorldBoxAssetCatalog.ResolveFloraBuilding(tile, fp);
                        if (asset != null)
                        {
                            World.world.buildings.addBuilding(asset, tile);
                            floraPlaced++;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogWarnOnce(ref warningsLogged, onLog, "Flora placement warning: " + ex.Message);
                    }
                }

                if (sw.ElapsedMilliseconds >= FrameBudgetMs)
                {
                    float frac = 0.77f + 0.15f * ((i + 1f) / Math.Max(1, floraTotal));
                    onProgress?.Invoke(frac, $"Flora ({i + 1}/{floraTotal})...");
                    yield return null;
                    sw.Restart();
                }
            }

            // Step 3: Native wildlife spawning (progress 0.92 .. 0.99)
            int wildlifeTotal = wildlife != null ? wildlife.Count : 0;
            sw.Restart();
            for (int i = 0; i < wildlifeTotal; i++)
            {
                if (isCancelled != null && isCancelled()) yield break;

                WildlifePlacement wp = wildlife[i];
                int yWb = h - 1 - wp.Y;
                WorldTile tile = World.world.GetTile(wp.X, yWb);

                if (tile != null && tile.Type != null && !tile.Type.liquid)
                {
                    try
                    {
                        string actorId = WorldBoxAssetCatalog.ResolveWildlifeActorId(tile, wp);
                        if (!string.IsNullOrEmpty(actorId))
                        {
                            World.world.units.spawnNewUnit(actorId, tile, pSpawnSound: false, pSpawnHeight: 0f);
                            wildlifePlaced++;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogWarnOnce(ref warningsLogged, onLog, "Wildlife spawn warning: " + ex.Message);
                    }
                }

                if (sw.ElapsedMilliseconds >= FrameBudgetMs)
                {
                    float frac = 0.92f + 0.07f * ((i + 1f) / Math.Max(1, wildlifeTotal));
                    onProgress?.Invoke(frac, $"Wildlife ({i + 1}/{wildlifeTotal})...");
                    yield return null;
                    sw.Restart();
                }
            }

            onLog?.Invoke($"Post-load population complete: {mineralsPlaced} minerals, {floraPlaced} flora, {wildlifePlaced} wildlife.");
        }

        private static void LogWarnOnce(ref int count, Action<string> onLog, string message)
        {
            if (count < MaxLoggedWarnings)
            {
                count++;
                onLog?.Invoke(message);
            }
        }
    }
}
