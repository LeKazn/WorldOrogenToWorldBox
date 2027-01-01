using System;
using System.Collections.Generic;
using WorldOrogenCore.Discovery;

namespace WorldOrogenCore.Processing
{
    public enum RiverBankStyle
    {
        None,
        FertileSoil,
        Sand
    }

    /// <summary>
    /// Configurable parameters controlling framing, target size, terrain thresholds, rivers,
    /// biomes, mineral deposits, flora/fauna population, and WorldBox laws.
    /// </summary>
    public sealed class ImportSettings
    {
        // Target size in WorldBox chunks (each chunk = 64x64 tiles).
        public int WidthChunks { get; set; } = 8;
        public int HeightChunks { get; set; } = 4;
        public bool LockAspectRatio { get; set; } = true;

        // Framing: longitude wrap (-180..+180 degrees) and normalized crop bounds in wrapped space.
        public double CenterLongitudeDeg { get; set; } = 0.0;
        public double CropMinU { get; set; } = 0.0;
        public double CropMaxU { get; set; } = 1.0;
        public double CropMinV { get; set; } = 0.0;
        public double CropMaxV { get; set; } = 1.0;

        // Layer & season selection
        public SeasonKind Season { get; set; } = SeasonKind.Year;
        public HashSet<string>? DisabledEntryPaths { get; set; }

        // Elevation thresholds in physical km (matched against World Orogen's -11..+9 km scale)
        public double SeaLevelOffsetKm { get; set; } = 0.0;
        public double DeepOceanMaxKm { get; set; } = -2.5;
        public double CloseOceanMaxKm { get; set; } = -0.35;
        public double BeachMaxKm { get; set; } = 0.06;
        public int BeachWidthTiles { get; set; } = 1;
        public double SoilLowMaxKm { get; set; } = 1.2;
        public double SoilHighMaxKm { get; set; } = 2.2;
        public double HillsMaxKm { get; set; } = 3.2;
        public double MountainsMaxKm { get; set; } = 4.6;
        public double SnowLineKm { get; set; } = 4.2;
        public bool EnableSummit { get; set; } = true;

        // Rivers and lakes
        public float RiverDetail { get; set; } = 0.5f;
        public int MaxRiverWidthTiles { get; set; } = 3;
        public RiverBankStyle RiverBankStyle { get; set; } = RiverBankStyle.FertileSoil;

        // Biomes & Ice
        public bool EnableThematicBiomes { get; set; } = false;
        public bool EnableSeaIce { get; set; } = true;
        public float PolarPermafrostSnowThreshold { get; set; } = 0.4f;

        // Deposits, flora, fauna & world laws
        public float MineralDensity { get; set; } = 0.5f;
        public bool SpawnVolcanicFeatures { get; set; } = true;
        public float FloraDensity { get; set; } = 0.6f;
        public bool SpawnWildlife { get; set; } = true;
        public float WildlifeDensity { get; set; } = 0.4f;
        public bool PreserveOrogenWorldLaws { get; set; } = true;
        public bool EnableForeverColdLaw { get; set; } = false;

        // Deterministic seed for organic jitter, mineral spacing, flora, and wildlife placement
        public int Seed { get; set; } = 42;

        // Optional world display name override
        public string? WorldName { get; set; }

        public int WidthTiles => WidthChunks * EquirectangularValidator.ChunkSize;
        public int HeightTiles => HeightChunks * EquirectangularValidator.ChunkSize;
    }

    public readonly struct ImportProgress
    {
        public ImportProgress(float fraction01, string stage)
        {
            Fraction = fraction01 < 0f ? 0f : fraction01 > 1f ? 1f : fraction01;
            Stage = stage ?? string.Empty;
        }

        public float Fraction { get; }
        public string Stage { get; }
    }
}
