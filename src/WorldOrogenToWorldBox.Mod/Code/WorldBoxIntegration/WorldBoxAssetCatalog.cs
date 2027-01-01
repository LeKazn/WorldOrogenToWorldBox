using System.Collections.Generic;
using WorldOrogenCore.Output;

namespace WorldOrogenToWorldBox.Mod.WorldBoxIntegration
{
    /// <summary>
    /// Defensively resolves WorldBox 0.51.2 asset IDs for the 6 spawnable minerals,
    /// volcanic emitters (volcano/geyser), biome flora, and wildlife verified against Assembly-CSharp.dll.
    /// </summary>
    public static class WorldBoxAssetCatalog
    {
        private static readonly string[] FallbackActors =
        {
            "sheep", "wolf", "rabbit", "fox", "bear", "crab",
            "frog", "monkey", "snake", "rhino", "penguin", "cat"
        };

        public static BuildingAsset ResolveMineralBuilding(MineralKind kind)
        {
            if (AssetManager.buildings == null) return null;

            string primaryId = kind switch
            {
                MineralKind.Stone => "mineral_stone",
                MineralKind.Ore => "mineral_metals",
                MineralKind.Gold => "mineral_gold",
                MineralKind.Silver => "mineral_silver",
                MineralKind.Mythril => "mineral_mythril",
                MineralKind.Adamantine => "mineral_adamantine",
                _ => "mineral_stone"
            };

            BuildingAsset asset = AssetManager.buildings.get(primaryId);
            if (asset != null) return asset;

            return AssetManager.buildings.get("mineral_stone");
        }

        public static BuildingAsset ResolveVolcanicBuilding(VolcanicFeatureKind kind)
        {
            if (AssetManager.buildings == null) return null;

            string id = kind switch
            {
                VolcanicFeatureKind.Volcano => "volcano",
                VolcanicFeatureKind.Geyser => "geyser",
                _ => "geyser"
            };

            return AssetManager.buildings.get(id);
        }

        public static BuildingAsset ResolveFloraBuilding(WorldTile tile, FloraPlacement placement)
        {
            if (AssetManager.buildings == null || tile == null) return null;

            BiomeAsset biome = tile.Type?.biome_asset;
            if (biome == null && AssetManager.biome_library != null && !string.IsNullOrEmpty(placement.BiomeId))
            {
                biome = AssetManager.biome_library.get("biome_" + placement.BiomeId);
            }

            // WorldBox biome_sand has null pot_trees_spawn and selects palm_tree / cacti_tree via getGrowTypeSand.
            if (placement.Kind == FloraKind.Cactus || (biome != null && biome.id == "biome_sand"))
            {
                if (tile.zone != null)
                {
                    BuildingAsset sandAsset = TileActionLibrary.getGrowTypeSand(tile);
                    if (sandAsset != null) return sandAsset;
                }

                BuildingAsset sandFallback = AssetManager.buildings.get("cacti_tree");
                if (sandFallback != null) return sandFallback;
            }

            // Prioritize WorldBox berry bushes (fruit_bush) whenever compatible with the tile biome.
            if (placement.Kind == FloraKind.Bush)
            {
                BuildingAsset berryBush = AssetManager.buildings.get("fruit_bush");
                if (berryBush != null && berryBush.isOverlaysBiomeTags(tile.Type))
                    return berryBush;
            }

            List<string> pool = null;
            if (biome != null)
            {
                switch (placement.Kind)
                {
                    case FloraKind.Tree:
                        pool = biome.pot_trees_spawn;
                        break;
                    case FloraKind.Bush:
                        pool = biome.pot_bushes_spawn;
                        if (pool == null || pool.Count == 0)
                            pool = biome.pot_plants_spawn;
                        break;
                    case FloraKind.Flower:
                    case FloraKind.Mushroom:
                    case FloraKind.Cactus:
                        pool = biome.pot_plants_spawn;
                        break;
                }
            }

            if (pool != null && pool.Count > 0)
            {
                int idx = placement.Variant % pool.Count;
                for (int attempt = 0; attempt < pool.Count; attempt++)
                {
                    string candidateId = pool[(idx + attempt) % pool.Count];
                    if (string.IsNullOrEmpty(candidateId)) continue;
                    BuildingAsset found = AssetManager.buildings.get(candidateId);
                    if (found != null) return found;
                }
            }

            // Consult WorldBox biome grow selectors if pot lists were empty or unresolved.
            if (biome != null)
            {
                BuildingAsset selected = placement.Kind switch
                {
                    FloraKind.Tree => biome.grow_type_selector_trees != null ? biome.grow_type_selector_trees(tile) : null,
                    FloraKind.Bush => biome.grow_type_selector_bushes != null
                        ? biome.grow_type_selector_bushes(tile)
                        : (biome.grow_type_selector_plants != null ? biome.grow_type_selector_plants(tile) : null),
                    _ => biome.grow_type_selector_plants != null ? biome.grow_type_selector_plants(tile) : null
                };
                if (selected != null) return selected;
            }

            if (placement.Kind == FloraKind.Tree)
            {
                return AssetManager.buildings.get("tree_green_1");
            }

            return null;
        }

        public static string ResolveWildlifeActorId(WorldTile tile, WildlifePlacement placement)
        {
            if (AssetManager.actor_library == null || tile == null) return null;

            if (!string.IsNullOrEmpty(placement.ActorAssetId) &&
                AssetManager.actor_library.get(placement.ActorAssetId) != null)
            {
                return placement.ActorAssetId;
            }

            for (int i = 0; i < FallbackActors.Length; i++)
            {
                string id = FallbackActors[i];
                if (AssetManager.actor_library.get(id) != null)
                    return id;
            }

            return null;
        }
    }
}
