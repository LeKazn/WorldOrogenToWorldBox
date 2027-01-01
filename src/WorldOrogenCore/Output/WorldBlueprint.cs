using System;
using System.Collections.Generic;

namespace WorldOrogenCore.Output
{
    public enum MineralKind
    {
        Stone,
        Ore,
        Gold,
        Silver,
        Mythril,
        Adamantine
    }

    public readonly struct MineralPlacement
    {
        public MineralPlacement(int x, int y, MineralKind kind, float richness01)
        {
            X = x;
            Y = y;
            Kind = kind;
            Richness = richness01;
        }

        /// <summary>PNG top-down X coordinate (0..WidthTiles-1).</summary>
        public int X { get; }
        /// <summary>PNG top-down Y coordinate (0 = North, HeightTiles-1 = South).</summary>
        public int Y { get; }
        public MineralKind Kind { get; }
        public float Richness { get; }
    }

    public enum VolcanicFeatureKind
    {
        Volcano,
        Geyser
    }

    public readonly struct VolcanicFeaturePlacement
    {
        public VolcanicFeaturePlacement(int x, int y, VolcanicFeatureKind kind, float intensity01)
        {
            X = x;
            Y = y;
            Kind = kind;
            Intensity = intensity01;
        }

        /// <summary>PNG top-down X coordinate (0..WidthTiles-1).</summary>
        public int X { get; }
        /// <summary>PNG top-down Y coordinate (0 = North, HeightTiles-1 = South).</summary>
        public int Y { get; }
        public VolcanicFeatureKind Kind { get; }
        public float Intensity { get; }
    }

    public enum FloraKind
    {
        Tree,
        Bush,
        Cactus,
        Flower,
        Mushroom
    }

    public readonly struct FloraPlacement
    {
        public FloraPlacement(int x, int y, FloraKind kind, string biomeId, byte variant)
        {
            X = x;
            Y = y;
            Kind = kind;
            BiomeId = biomeId;
            Variant = variant;
        }

        public int X { get; }
        public int Y { get; }
        public FloraKind Kind { get; }
        public string BiomeId { get; }
        public byte Variant { get; }
    }

    public readonly struct WildlifePlacement
    {
        public WildlifePlacement(int x, int y, string actorAssetId, string biomeId)
        {
            X = x;
            Y = y;
            ActorAssetId = actorAssetId;
            BiomeId = biomeId;
        }

        public int X { get; }
        public int Y { get; }
        public string ActorAssetId { get; }
        public string BiomeId { get; }
    }

    public sealed class BlueprintStats
    {
        public int TotalTiles { get; set; }
        public int OceanTiles { get; set; }
        public int LandTiles { get; set; }
        public int RiverTiles { get; set; }
        public int LakeTiles { get; set; }
        public int FrozenTiles { get; set; }
        public int MountainAndSummitTiles { get; set; }
        public int MineralCount { get; set; }
        public int VolcanicCount { get; set; }
        public int FloraCount { get; set; }
        public int WildlifeCount { get; set; }
        public Dictionary<string, int> BiomeCounts { get; } = new Dictionary<string, int>();
        public Dictionary<MineralKind, int> MineralCounts { get; } = new Dictionary<MineralKind, int>();
        public List<string> ActiveLayersSummary { get; } = new List<string>();
        public List<string> IgnoredLayersSummary { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Engine-agnostic intermediate WorldBox map blueprint produced by WorldOrogenCore.
    /// Coordinates inside arrays and placement lists use top-down PNG ordering (y = 0 at North).
    /// WboxSerializer flips Y when writing SavedMap JSON so WorldBox row 0 is South.
    /// </summary>
    public sealed class WorldBlueprint
    {
        public WorldBlueprint(
            string worldName,
            int widthChunks,
            int heightChunks,
            string[] tileIds,
            bool[] frozenMask,
            string[] biomeIds,
            IReadOnlyList<MineralPlacement> minerals,
            IReadOnlyList<FloraPlacement> flora,
            IReadOnlyList<WildlifePlacement> wildlife,
            IReadOnlyDictionary<string, bool> worldLaws,
            int seed,
            BlueprintStats stats,
            IReadOnlyList<VolcanicFeaturePlacement>? volcanicFeatures = null)
        {
            WorldName = worldName;
            WidthChunks = widthChunks;
            HeightChunks = heightChunks;
            WidthTiles = widthChunks * 64;
            HeightTiles = heightChunks * 64;
            TileIds = tileIds;
            FrozenMask = frozenMask;
            BiomeIds = biomeIds;
            Minerals = minerals;
            Flora = flora;
            Wildlife = wildlife;
            WorldLaws = worldLaws;
            Seed = seed;
            Stats = stats;
            VolcanicFeatures = volcanicFeatures ?? Array.Empty<VolcanicFeaturePlacement>();
        }

        public string WorldName { get; }
        public int WidthChunks { get; }
        public int HeightChunks { get; }
        public int WidthTiles { get; }
        public int HeightTiles { get; }
        public string[] TileIds { get; }
        public bool[] FrozenMask { get; }
        public string[] BiomeIds { get; }
        public IReadOnlyList<MineralPlacement> Minerals { get; }
        public IReadOnlyList<VolcanicFeaturePlacement> VolcanicFeatures { get; }
        public IReadOnlyList<FloraPlacement> Flora { get; }
        public IReadOnlyList<WildlifePlacement> Wildlife { get; }
        public IReadOnlyDictionary<string, bool> WorldLaws { get; }
        public int Seed { get; }
        public BlueprintStats Stats { get; }
    }
}
