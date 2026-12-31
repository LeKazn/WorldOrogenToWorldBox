using System.Collections.Generic;
using WorldOrogenCore.Output;

namespace WorldOrogenToWorldBox.Mod.WorldBoxIntegration
{
    /// <summary>
    /// Defensively resolves WorldBox 0.51.2 asset IDs for minerals, biome flora, and wildlife
    /// verified against the local Assembly-CSharp.dll audit report.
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
                MineralKind.Gems => "mineral_gems",
                _ => "mineral_stone"
            };

            BuildingAsset asset = AssetManager.buildings.get(primaryId);
            if (asset != null) return asset;

            return AssetManager.buildings.get("mineral_stone");
        }

        public static BuildingAsset ResolveFloraBuilding(WorldTile tile, FloraPlacement placement)
        {
            if (AssetManager.buildings == null || tile == null) return null;

            BiomeAsset biome = null;
            if (AssetManager.biome_library != null && !string.IsNullOrEmpty(placement.BiomeId))
            {
                biome = AssetManager.biome_library.get("biome_" + placement.BiomeId);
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
