using System;
using System.Collections.Generic;

namespace WorldOrogenCore.Discovery
{
    public enum LayerFamily
    {
        Relief,
        Rivers,
        ClimateBiome,
        ClimateScalar,
        IceSnow,
        GeologyRocks,
        GeologyDeposits,
        GeologyDistricts,
        Ignored
    }

    public enum LayerKind
    {
        // Relief
        Heightmap,
        LandHeightmap,
        LandMask,
        ColorMap,

        // Rivers
        Rivers,

        // Climate / Biome
        Koppen,
        Satellite,
        Temperature,
        Precipitation,
        Aridity,
        GrowingSeason,
        WoodDeposit,

        // Ice / Snow
        IceCombined,
        SeaIce,
        SnowCover,
        IceSheet,

        // Geology
        Rocks,
        DepositsCombined,
        DepositMetal,
        DistrictsGeoJson,
        DistrictsCsv,

        // Explicitly recognized non-representable / ignored layers
        Farmland,
        StapleFood,
        Lifestyle,
        People,
        Soil,
        FarmGrowingSeason,
        Pressure,
        Wind,
        OceanCurrents,
        Upwelling,
        TempRange,
        RainShadow,
        RainSeasonality,
        Clouds,
        SatelliteClouds,
        Hillshade,
        Plates,
        ResourceAtlas,
        IgnoredDeposit,
        Unknown
    }

    public enum LayerVariant
    {
        Data16Bit,
        Data8Bit,
        Colour,
        VectorData
    }

    public enum SeasonKind
    {
        None,
        Year,
        January,
        July
    }

    public readonly struct DataScale
    {
        public DataScale(double min, double max, string unit)
        {
            Min = min;
            Max = max;
            Unit = unit;
        }

        public double Min { get; }
        public double Max { get; }
        public string Unit { get; }

        public double Decode(double normalized01) => Min + normalized01 * (Max - Min);
    }

    public sealed class KoppenClassInfo
    {
        public KoppenClassInfo(byte index, string code, string name, byte r, byte g, byte b)
        {
            Index = index;
            Code = code;
            Name = name;
            R = r;
            G = g;
            B = b;
        }

        public byte Index { get; }
        public string Code { get; }
        public string Name { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
    }

    public sealed class RockInfo
    {
        public RockInfo(byte index, string name, byte r, byte g, byte b, string family)
        {
            Index = index;
            Name = name;
            R = r;
            G = g;
            B = b;
            Family = family;
        }

        public byte Index { get; }
        public string Name { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public string Family { get; }
    }

    public sealed class MetalInfo
    {
        public MetalInfo(string id, string name, byte r, byte g, byte b)
        {
            Id = id;
            Name = name;
            R = r;
            G = g;
            B = b;
        }

        public string Id { get; }
        public string Name { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
    }

    /// <summary>
    /// Exact World Orogen 2.x/3.0 layer scales, Köppen classes, rock indices, and metal palettes.
    /// Source of truth: raguilar011095/planet_heightmap_generation (export-raster.js, koppen.js, rocks.js, deposits.js).
    /// </summary>
    public static class OrogenLayerCatalog
    {
        public const double HeightMinKm = -11.0;
        public const double HeightMaxKm = 9.0;
        public const double LandHeightMaxKm = 9.0;

        public static readonly DataScale HeightmapScale = new DataScale(HeightMinKm, HeightMaxKm, "km");
        public static readonly DataScale LandHeightmapScale = new DataScale(0.0, LandHeightMaxKm, "km");
        public static readonly DataScale TemperatureScale = new DataScale(-60.0, 60.0, "°C");
        public static readonly DataScale PrecipitationScale = new DataScale(0.0, 1000.0, "mm/month");
        public static readonly DataScale AridityScale = new DataScale(0.0, 5.0, "P/PET");
        public static readonly DataScale GrowingSeasonScale = new DataScale(0.0, 12.0, "months");
        public static readonly DataScale UnitFractionScale = new DataScale(0.0, 1.0, "fraction");

        // Verified against v2/js/climate/koppen.js (Math.round(255 * c))
        public static readonly KoppenClassInfo[] KoppenClasses =
        {
            new KoppenClassInfo(0,  "Ocean", "Ocean",                                   74, 112, 166),
            new KoppenClassInfo(1,  "Af",    "Tropical rainforest",                      0,   0, 255),
            new KoppenClassInfo(2,  "Am",    "Tropical monsoon",                         0, 120, 255),
            new KoppenClassInfo(3,  "Aw",    "Tropical savanna",                        69, 171, 250),
            new KoppenClassInfo(4,  "BWh",   "Hot desert",                             255,   0,   0),
            new KoppenClassInfo(5,  "BWk",   "Cold desert",                            255, 150, 150),
            new KoppenClassInfo(6,  "BSh",   "Hot steppe",                             245, 166,   0),
            new KoppenClassInfo(7,  "BSk",   "Cold steppe",                            255, 219,  99),
            new KoppenClassInfo(8,  "Cfa",   "Humid subtropical",                      199, 255,  79),
            new KoppenClassInfo(9,  "Cfb",   "Oceanic",                                 99, 255,  79),
            new KoppenClassInfo(10, "Cfc",   "Subpolar oceanic",                        51, 199,   0),
            new KoppenClassInfo(11, "Csa",   "Hot-summer Mediterranean",               255, 255,   0),
            new KoppenClassInfo(12, "Csb",   "Warm-summer Mediterranean",              199, 199,   0),
            new KoppenClassInfo(13, "Csc",   "Cold-summer Mediterranean",              150, 150,   0),
            new KoppenClassInfo(14, "Cwa",   "Humid subtropical (monsoon)",            150, 255, 150),
            new KoppenClassInfo(15, "Cwb",   "Subtropical highland",                    99, 199,  99),
            new KoppenClassInfo(16, "Cwc",   "Cold subtropical highland",               51, 150,  51),
            new KoppenClassInfo(17, "Dfa",   "Hot-summer continental",                   0, 255, 255),
            new KoppenClassInfo(18, "Dfb",   "Warm-summer continental",                 56, 199, 255),
            new KoppenClassInfo(19, "Dfc",   "Subarctic",                                0, 125, 125),
            new KoppenClassInfo(20, "Dfd",   "Extremely cold subarctic",                 0,  69,  94),
            new KoppenClassInfo(21, "Dsa",   "Hot-summer continental (dry summer)",    230, 128, 255),
            new KoppenClassInfo(22, "Dsb",   "Warm-summer continental (dry summer)",   179,  89, 217),
            new KoppenClassInfo(23, "Dsc",   "Subarctic (dry summer)",                 128,  51, 166),
            new KoppenClassInfo(24, "Dsd",   "Extremely cold subarctic (dry summer)",   89,  26, 115),
            new KoppenClassInfo(25, "Dwa",   "Hot-summer continental (monsoon)",       171, 176, 255),
            new KoppenClassInfo(26, "Dwb",   "Warm-summer continental (monsoon)",      110, 120, 199),
            new KoppenClassInfo(27, "Dwc",   "Subarctic (monsoon)",                     74,  79, 199),
            new KoppenClassInfo(28, "Dwd",   "Extremely cold subarctic (monsoon)",      51,   0, 135),
            new KoppenClassInfo(29, "ET",    "Tundra",                                 179, 179, 179),
            new KoppenClassInfo(30, "EF",    "Ice cap",                                105, 105, 105),
        };

        // Verified against v2/js/geology/rocks.js
        public static readonly RockInfo[] RockTypes =
        {
            new RockInfo(0,  "Sea",                   0,   0,   0,   "none"),
            new RockInfo(1,  "Young sediment",        240, 228, 168, "loose"),
            new RockInfo(2,  "Sandstone",             222, 182, 110, "sedimentary"),
            new RockInfo(3,  "Shale & mudstone",      176, 150, 112, "sedimentary"),
            new RockInfo(4,  "Limestone",             118, 172, 222, "sedimentary"),
            new RockInfo(5,  "Salt & gypsum",         236, 176, 208, "sedimentary"),
            new RockInfo(6,  "Basalt",                96,  80,  120, "volcanic"),
            new RockInfo(7,  "Andesite & rhyolite",   172, 124, 204, "volcanic"),
            new RockInfo(8,  "Granite",               226, 110, 104, "plutonic"),
            new RockInfo(9,  "Slate & schist",        136, 192, 140, "metamorphic"),
            new RockInfo(10, "Gneiss",                70,  140, 112, "metamorphic"),
            new RockInfo(11, "Shield granite-gneiss", 212, 150, 164, "metamorphic"),
            new RockInfo(12, "Greenstone",            52,  112, 84,  "metamorphic"),
            new RockInfo(13, "Ophiolite & mélange",   44,  98,  112, "plutonic"),
        };

        // Verified against v2/js/geology/deposits.js METALS
        public static readonly MetalInfo[] Metals =
        {
            new MetalInfo("iron",      "Iron",                  196,  84,  60),
            new MetalInfo("copper",    "Copper",                222, 128,  56),
            new MetalInfo("gold",      "Gold",                  244, 204,  64),
            new MetalInfo("silver",    "Silver",                196, 206, 222),
            new MetalInfo("tin",       "Tin",                    80, 196, 206),
            new MetalInfo("lead-zinc", "Lead and zinc",         132, 140, 210),
            new MetalInfo("aluminium", "Aluminium",             222, 120,  96),
            new MetalInfo("nickel",    "Nickel",                106, 184, 132),
            new MetalInfo("platinum",  "Platinum and chromium", 150, 170, 160),
            new MetalInfo("diamonds",  "Diamonds",              228, 236, 248),
            new MetalInfo("salt",      "Salt",                  236, 160, 206),
            new MetalInfo("coal",      "Coal",                   52,  48,  48),
            new MetalInfo("oil-gas",   "Oil and gas",            90, 120, 170),
        };

        public static DataScale? GetDefaultScale(LayerKind kind) => kind switch
        {
            LayerKind.Heightmap => HeightmapScale,
            LayerKind.LandHeightmap => LandHeightmapScale,
            LayerKind.Temperature => TemperatureScale,
            LayerKind.Precipitation => PrecipitationScale,
            LayerKind.Aridity => AridityScale,
            LayerKind.GrowingSeason => GrowingSeasonScale,
            LayerKind.SeaIce => UnitFractionScale,
            LayerKind.SnowCover => UnitFractionScale,
            LayerKind.IceSheet => UnitFractionScale,
            LayerKind.DepositMetal => UnitFractionScale,
            LayerKind.WoodDeposit => UnitFractionScale,
            _ => null
        };

        public static bool IsRepresentable(LayerFamily family) => family != LayerFamily.Ignored;

        public static string GetKoppenCode(byte index)
            => index < KoppenClasses.Length ? KoppenClasses[index].Code : "Ocean";
    }
}
