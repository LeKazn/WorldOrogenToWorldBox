using System;
using System.Collections.Generic;
using WorldOrogenCore.IO;

namespace WorldOrogenCore.Output
{
    /// <summary>
    /// Renders a WorldBlueprint into an RGBA8 preview image using authentic WorldBox 0.51.2 tile colors.
    /// </summary>
    public static class PreviewRenderer
    {
        // Colors verified against WorldBox tile palette (HerzMapper assets/palettes/all.txt)
        private static readonly Dictionary<string, (byte R, byte G, byte B)> Palette = new Dictionary<string, (byte, byte, byte)>(StringComparer.Ordinal)
        {
            ["deep_ocean"] = (0x33, 0x70, 0xCC),
            ["deep_ocean:ice"] = (0xA7, 0xD6, 0xF4),
            ["close_ocean"] = (0x40, 0x84, 0xE2),
            ["shallow_waters"] = (0x55, 0xAE, 0xF0),
            ["sand"] = (0xF7, 0xE8, 0x98),
            ["sand:snow_sand"] = (0xAF, 0xF5, 0xF1),
            ["soil_low"] = (0xE2, 0x93, 0x4B),
            ["soil_high"] = (0xB6, 0x6F, 0x3A),
            ["hills"] = (0x5B, 0x5E, 0x5C),
            ["hills:snow_hills"] = (0xE2, 0xED, 0xEC),
            ["mountains"] = (0x41, 0x45, 0x45),
            ["summit"] = (0x33, 0x33, 0x33),
            ["summit:snow_summit"] = (0xFF, 0xFF, 0xFF),

            ["soil_low:grass_low"] = (0x7E, 0xAF, 0x46),
            ["soil_high:grass_high"] = (0x5F, 0x83, 0x3C),
            ["soil_low:jungle_low"] = (0x46, 0xA0, 0x52),
            ["soil_high:jungle_high"] = (0x1F, 0x70, 0x20),
            ["soil_low:savanna_low"] = (0xF0, 0xB1, 0x21),
            ["soil_high:savanna_high"] = (0xCF, 0x93, 0x1B),
            ["soil_low:desert_low"] = (0xE8, 0xC7, 0x6E),
            ["soil_high:desert_high"] = (0xE1, 0xBA, 0x5A),
            ["soil_low:birch_low"] = (0x93, 0xCF, 0x3A),
            ["soil_high:birch_high"] = (0x76, 0xAC, 0x2B),
            ["soil_low:maple_low"] = (0xB5, 0x7F, 0x22),
            ["soil_high:maple_high"] = (0xA7, 0x59, 0x24),
            ["mountains:snow_block"] = (0xE8, 0xF0, 0xF2),
            ["soil_low:swamp_low"] = (0x4D, 0x48, 0x3E),
            ["soil_high:swamp_high"] = (0x45, 0x3E, 0x34),
            ["soil_low:permafrost_low"] = (0x99, 0xBC, 0xDB),
            ["soil_high:permafrost_high"] = (0xB4, 0xCF, 0xE5),
            ["soil_low:rocklands_low"] = (0x8D, 0x8D, 0x8D),
            ["soil_high:rocklands_high"] = (0x7A, 0x7A, 0x7A),
            ["soil_low:frozen_low"] = (0xBA, 0xD5, 0xD3),
            ["soil_high:frozen_high"] = (0xD3, 0xE4, 0xE3),
            ["soil_low:infernal_low"] = (0x9C, 0x36, 0x26),
            ["soil_high:infernal_high"] = (0x68, 0x37, 0x2D),
            ["soil_low:crystal_low"] = (0x68, 0xEA, 0xDE),
            ["soil_high:crystal_high"] = (0x5F, 0xD6, 0xCB),
            ["soil_low:flower_low"] = (0x54, 0xCC, 0x3A),
            ["soil_high:flower_high"] = (0x39, 0xA3, 0x34),
            ["soil_low:clover_low"] = (0x49, 0xAB, 0x87),
            ["soil_high:clover_high"] = (0x3E, 0x8C, 0x7B),
            ["soil_low:enchanted_low"] = (0x8C, 0xDC, 0x6A),
            ["soil_high:enchanted_high"] = (0x76, 0xB1, 0x53),
            ["soil_low:mushroom_low"] = (0x67, 0x76, 0x42),
            ["soil_high:mushroom_high"] = (0x55, 0x63, 0x38),
            ["soil_low:lemon_low"] = (0xC8, 0xDE, 0x4B),
            ["soil_high:lemon_high"] = (0xA4, 0xC2, 0x39),
            ["soil_low:celestial_low"] = (0xB5, 0x73, 0xDA),
            ["soil_high:celestial_high"] = (0x7F, 0x5D, 0xA2),
            ["soil_low:garlic_low"] = (0xAC, 0xA9, 0x79),
            ["soil_high:garlic_high"] = (0x8C, 0x8E, 0x65),
        };

        public static byte[] RenderRgba8(WorldBlueprint blueprint, bool showMinerals = true)
        {
            if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));
            int w = blueprint.WidthTiles;
            int h = blueprint.HeightTiles;
            byte[] rgba = new byte[w * h * 4];

            for (int i = 0; i < w * h; i++)
            {
                string tileId = blueprint.TileIds[i];
                if (!Palette.TryGetValue(tileId, out var c))
                {
                    int colon = tileId.IndexOf(':');
                    if (colon > 0 && Palette.TryGetValue(tileId.Substring(0, colon), out var baseCol))
                        c = baseCol;
                    else
                        c = (0x80, 0x80, 0x80);
                }

                // Slight frosty tint if frozen water/land isn't already using a frozen/snow palette entry.
                if (blueprint.FrozenMask[i] && tileId != "deep_ocean:ice" && tileId != "summit:snow_summit" && tileId != "hills:snow_hills" && tileId != "sand:snow_sand" && tileId != "mountains:snow_block")
                {
                    c = (
                        (byte)(c.R * 0.72 + 0xE0 * 0.28),
                        (byte)(c.G * 0.72 + 0xF2 * 0.28),
                        (byte)(c.B * 0.72 + 0xFA * 0.28));
                }

                int o = i * 4;
                rgba[o] = c.R;
                rgba[o + 1] = c.G;
                rgba[o + 2] = c.B;
                rgba[o + 3] = 255;
            }

            if (showMinerals)
            {
                foreach (var m in blueprint.Minerals)
                {
                    var mc = m.Kind switch
                    {
                        MineralKind.Gold => ((byte)255, (byte)215, (byte)0),
                        MineralKind.Mythril => ((byte)135, (byte)225, (byte)255),
                        MineralKind.Adamantine => ((byte)235, (byte)65, (byte)95),
                        MineralKind.Silver => ((byte)230, (byte)236, (byte)245),
                        MineralKind.Ore => ((byte)210, (byte)95, (byte)55),
                        _ => ((byte)200, (byte)200, (byte)200)
                    };
                    int o = (m.Y * w + m.X) * 4;
                    rgba[o] = mc.Item1;
                    rgba[o + 1] = mc.Item2;
                    rgba[o + 2] = mc.Item3;
                    rgba[o + 3] = 255;
                }
            }

            return rgba;
        }

        public static byte[] RenderPng(WorldBlueprint blueprint, bool showMinerals = true)
            => PngEncoder.EncodeRgba8(blueprint.WidthTiles, blueprint.HeightTiles, RenderRgba8(blueprint, showMinerals));
    }
}
