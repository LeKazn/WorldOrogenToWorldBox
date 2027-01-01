using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using WorldOrogenCore.Output;

namespace WorldOrogenToWorldBox.Mod.WorldBoxIntegration
{
    /// <summary>
    /// Frame-budgeted (~8 ms/frame) coroutine that populates native WorldBox 0.51.2 mineral deposits,
    /// volcanic emitters (volcanoes/geysers), biome flora (trees/bushes/plants), and capped wildlife
    /// after SaveManager.loadMapFromBytes completes.
    /// Uses public BuildingActions.tryGrowVegetation for flora and cached reflected BuildingManager.addBuilding
    /// for minerals/volcanics to avoid Mono MethodAccessException on internal WorldBox methods.
    /// </summary>
    public static class PostLoadPopulator
    {
        private const long FrameBudgetMs = 8;
        private const int MaxLoggedWarnings = 10;

        private static MethodInfo _cachedAddBuilding;
        private static Func<BuildingManager, BuildingAsset, WorldTile, bool, bool, BuildPlacingType, Building> _cachedAddBuildingDelegate;
        private static bool _addBuildingLookupDone;

        public static IEnumerator PopulateCoroutine(
            WorldBlueprint blueprint,
            Func<bool> isCancelled,
            Action<float, string> onProgress,
            Action<string> onLog,
            Action<string> onWarn = null)
        {
            if (blueprint == null) yield break;
            yield return PopulateCoroutine(
                blueprint.HeightTiles,
                blueprint.Minerals,
                blueprint.VolcanicFeatures,
                blueprint.Flora,
                blueprint.Wildlife,
                isCancelled,
                onProgress,
                onLog,
                onWarn);
        }

        public static IEnumerator PopulateCoroutine(
            int heightTiles,
            IReadOnlyList<MineralPlacement> minerals,
            IReadOnlyList<VolcanicFeaturePlacement> volcanicFeatures,
            IReadOnlyList<FloraPlacement> flora,
            IReadOnlyList<WildlifePlacement> wildlife,
            Func<bool> isCancelled,
            Action<float, string> onProgress,
            Action<string> onLog,
            Action<string> onWarn = null)
        {
            int h = heightTiles;
            var sw = new Stopwatch();
            int warningsLogged = 0;
            int errorsCount = 0;
            Action<string> warnSink = onWarn ?? onLog;

            int mineralsPlaced = 0;
            int volcanicPlaced = 0;
            int floraPlaced = 0;
            int wildlifePlaced = 0;

            int mineralTotal = minerals != null ? minerals.Count : 0;
            int volcanicTotal = volcanicFeatures != null ? volcanicFeatures.Count : 0;
            int floraTotal = flora != null ? flora.Count : 0;
            int wildlifeTotal = wildlife != null ? wildlife.Count : 0;

            try
            {
                // Step 1: Mineral deposits (progress 0.65 .. 0.74)
                sw.Restart();
                for (int i = 0; i < mineralTotal; i++)
                {
                    if (isCancelled != null && isCancelled()) yield break;

                    MineralPlacement mp = minerals[i];
                    int yWb = h - 1 - mp.Y;
                    WorldTile tile = World.world.GetTile(mp.X, yWb);

                    if (tile != null && tile.Type != null && tile.Type.ground && !tile.Type.liquid && tile.building == null)
                    {
                        BuildingAsset asset = WorldBoxAssetCatalog.ResolveMineralBuilding(mp.Kind);
                        if (asset != null)
                        {
                            if (TryPlaceBuilding(asset, tile, checkForBuild: true, out string err))
                            {
                                mineralsPlaced++;
                            }
                            else if (!string.IsNullOrEmpty(err))
                            {
                                errorsCount++;
                                LogWarnOnce(ref warningsLogged, warnSink, "Mineral placement warning: " + err);
                            }
                        }
                    }

                    if (sw.ElapsedMilliseconds >= FrameBudgetMs)
                    {
                        float frac = 0.65f + 0.09f * ((i + 1f) / Math.Max(1, mineralTotal));
                        onProgress?.Invoke(frac, $"Minerals ({i + 1}/{mineralTotal})...");
                        yield return null;
                        sw.Restart();
                    }
                }
                FlushBuildingsContainer();

                // Step 2: Volcanoes and geysers (progress 0.74 .. 0.77)
                sw.Restart();
                for (int i = 0; i < volcanicTotal; i++)
                {
                    if (isCancelled != null && isCancelled()) yield break;

                    VolcanicFeaturePlacement vf = volcanicFeatures[i];
                    int yWb = h - 1 - vf.Y;
                    WorldTile tile = World.world.GetTile(vf.X, yWb);

                    // Volcanoes and geysers have can_be_placed_on_blocks = true so mountains/hills are allowed.
                    if (tile != null && tile.Type != null && !tile.Type.liquid && tile.building == null)
                    {
                        BuildingAsset asset = WorldBoxAssetCatalog.ResolveVolcanicBuilding(vf.Kind);
                        if (asset != null)
                        {
                            if (TryPlaceBuilding(asset, tile, checkForBuild: true, out string err))
                            {
                                volcanicPlaced++;
                            }
                            else if (!string.IsNullOrEmpty(err))
                            {
                                errorsCount++;
                                LogWarnOnce(ref warningsLogged, warnSink, "Volcanic placement warning: " + err);
                            }
                        }
                    }

                    if (sw.ElapsedMilliseconds >= FrameBudgetMs)
                    {
                        float frac = 0.74f + 0.03f * ((i + 1f) / Math.Max(1, volcanicTotal));
                        onProgress?.Invoke(frac, $"Volcanic ({i + 1}/{volcanicTotal})...");
                        yield return null;
                        sw.Restart();
                    }
                }
                FlushBuildingsContainer();

                // Step 3: Trees, bushes, and biome flora (progress 0.77 .. 0.92)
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
                                Building placed = BuildingActions.tryGrowVegetation(tile, asset.id, pSfx: false, pCheckLimit: false);
                                if (placed != null)
                                    floraPlaced++;
                            }
                        }
                        catch (Exception ex)
                        {
                            errorsCount++;
                            LogWarnOnce(ref warningsLogged, warnSink, "Flora placement warning: " + ex.Message);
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
                FlushBuildingsContainer();

                // Step 4: Native wildlife spawning (progress 0.92 .. 0.99)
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
                            errorsCount++;
                            LogWarnOnce(ref warningsLogged, warnSink, "Wildlife spawn warning: " + ex.Message);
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
            }
            finally
            {
                FlushBuildingsContainer();
            }

            onLog?.Invoke(
                $"Post-load population complete: {mineralsPlaced}/{mineralTotal} minerals, " +
                $"{volcanicPlaced}/{volcanicTotal} volcanic, {floraPlaced}/{floraTotal} flora, " +
                $"{wildlifePlaced}/{wildlifeTotal} wildlife (errors: {errorsCount}).");
        }

        private static bool TryPlaceBuilding(BuildingAsset asset, WorldTile tile, bool checkForBuild, out string error)
        {
            error = null;
            EnsureAddBuildingLookup();
            if (_cachedAddBuildingDelegate != null)
            {
                try
                {
                    return _cachedAddBuildingDelegate(World.world.buildings, asset, tile, checkForBuild, false, BuildPlacingType.New) != null;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }

            MethodInfo mi = _cachedAddBuilding;
            if (mi == null)
            {
                error = "Could not locate BuildingManager.addBuilding(BuildingAsset, WorldTile, bool, bool, BuildPlacingType).";
                return false;
            }

            try
            {
                object result = mi.Invoke(World.world.buildings, new object[] { asset, tile, checkForBuild, false, BuildPlacingType.New });
                return result != null;
            }
            catch (TargetInvocationException tie)
            {
                Exception inner = tie.InnerException ?? tie;
                error = inner.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void EnsureAddBuildingLookup()
        {
            if (_addBuildingLookupDone) return;
            _addBuildingLookupDone = true;

            _cachedAddBuilding = typeof(BuildingManager).GetMethod(
                "addBuilding",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(BuildingAsset), typeof(WorldTile), typeof(bool), typeof(bool), typeof(BuildPlacingType) },
                null);

            if (_cachedAddBuilding != null)
            {
                try
                {
                    _cachedAddBuildingDelegate = (Func<BuildingManager, BuildingAsset, WorldTile, bool, bool, BuildPlacingType, Building>)
                        Delegate.CreateDelegate(
                            typeof(Func<BuildingManager, BuildingAsset, WorldTile, bool, bool, BuildPlacingType, Building>),
                            _cachedAddBuilding);
                }
                catch
                {
                    _cachedAddBuildingDelegate = null;
                }
            }
        }

        private static void FlushBuildingsContainer()
        {
            try
            {
                World.world?.buildings?.checkContainer();
            }
            catch
            {
            }
        }

        private static void LogWarnOnce(ref int count, Action<string> onWarn, string message)
        {
            if (count < MaxLoggedWarnings)
            {
                count++;
                onWarn?.Invoke(message);
            }
        }
    }
}
