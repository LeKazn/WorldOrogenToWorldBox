using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;

namespace WorldOrogenCore.Output
{
    /// <summary>
    /// Serializes a WorldBlueprint into a 100% vanilla-compatible WorldBox 0.51.2 SavedMap (.wbox, saveVersion 16).
    /// Handles top-down PNG -> bottom-up WorldBox Y-axis inversion for both RLE tile rows and frozen_tiles,
    /// then compresses the UTF-8 JSON payload using streaming RFC 1950 zlib framing.
    /// </summary>
    public static class WboxSerializer
    {
        public const int SaveVersion = 16;

        private static readonly string[] DefaultAges =
        {
            "age_hope", "age_sun", "age_dark", "age_tears", "age_moon",
            "age_chaos", "age_wonders", "age_ice", "age_ash", "age_despair", "age_unknown"
        };

        private static readonly string[] DefaultAgeSlots =
        {
            "age_hope", "age_wonders", "age_hope", "age_unknown",
            "age_ice", "age_hope", "age_tears", "age_unknown"
        };

        public static readonly IReadOnlyDictionary<string, bool> DefaultWorldLaws = new Dictionary<string, bool>
        {
            ["world_law_spread_trees"] = true,
            ["world_law_spread_fungi"] = true,
            ["world_law_spread_plants"] = true,
            ["world_law_spread_fast_trees"] = false,
            ["world_law_spread_fast_fungi"] = false,
            ["world_law_spread_fast_plants"] = false,
            ["world_law_spread_density_high"] = false,
            ["world_law_exploding_mushrooms"] = false,
            ["world_law_entanglewood"] = true,
            ["world_law_bark_bites_back"] = false,
            ["world_law_plants_tickles"] = false,
            ["world_law_root_pranks"] = false,
            ["world_law_nectar_nap"] = false,
            ["world_law_diplomacy"] = true,
            ["world_law_rites"] = true,
            ["world_law_peaceful_monsters"] = false,
            ["world_law_hunger"] = true,
            ["world_law_vegetation_random_seeds"] = true,
            ["world_law_roots_without_borders"] = false,
            ["world_law_grow_minerals"] = true,
            ["world_law_grow_grass"] = true,
            ["world_law_biome_overgrowth"] = true,
            ["world_law_terramorphing"] = true,
            ["world_law_kingdom_expansion"] = true,
            ["world_law_old_age"] = true,
            ["world_law_animals_spawn"] = true,
            ["world_law_animals_babies"] = true,
            ["world_law_rebellions"] = true,
            ["world_law_border_stealing"] = true,
            ["world_law_erosion"] = true,
            ["world_law_forever_lava"] = false,
            ["world_law_forever_cold"] = false,
            ["world_law_disasters_nature"] = true,
            ["world_law_clouds"] = true,
            ["world_law_evolution_events"] = true,
            ["world_law_disasters_other"] = true,
            ["world_law_angry_civilians"] = false,
            ["world_law_civ_babies"] = true,
            ["world_law_forever_tumor_creep"] = false,
            ["world_law_civ_army"] = true,
            ["world_law_civ_limit_population_100"] = false,
            ["world_law_gaias_covenant"] = false,
            ["world_law_cursed_world"] = false,
            ["world_law_civ_migrants"] = true,
            ["world_law_rat_plague"] = false,
        };

        public static void WriteJson(TextWriter writer, WorldBlueprint blueprint)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));

            int w = blueprint.WidthTiles;
            int h = blueprint.HeightTiles;

            // Build deduplicated tile palette preserving insertion order.
            var tileMap = new List<string>();
            var tileToIdx = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string id in blueprint.TileIds)
            {
                if (!tileToIdx.ContainsKey(id))
                {
                    tileToIdx[id] = tileMap.Count;
                    tileMap.Add(id);
                }
            }

            writer.Write('{');
            writer.Write("\"saveVersion\":");
            writer.Write(SaveVersion.ToString(CultureInfo.InvariantCulture));
            writer.Write(",\"width\":");
            writer.Write(blueprint.WidthChunks.ToString(CultureInfo.InvariantCulture));
            writer.Write(",\"height\":");
            writer.Write(blueprint.HeightChunks.ToString(CultureInfo.InvariantCulture));

            // mapStats
            writer.Write(",\"mapStats\":{");
            writer.Write("\"name\":");
            writer.Write(JsonString(blueprint.WorldName));
            writer.Write(",\"description\":\"Imported from World Orogen equirectangular export\",");
            writer.Write("\"player_name\":\"God\",");
            writer.Write("\"player_mood\":\"serene\",");
            writer.Write("\"world_time\":0.0,");
            writer.Write("\"world_age_id\":\"age_hope\",");
            writer.Write("\"current_world_ages_duration\":3120.0,");
            writer.Write("\"current_age_progress\":0.0,");
            writer.Write("\"world_ages_slots\":[");
            for (int i = 0; i < DefaultAgeSlots.Length; i++)
            {
                if (i > 0) writer.Write(',');
                writer.Write(JsonString(DefaultAgeSlots[i]));
            }
            writer.Write("],\"life_dna\":");
            writer.Write(Math.Abs(blueprint.Seed == int.MinValue ? 0 : blueprint.Seed).ToString(CultureInfo.InvariantCulture));
            writer.Write("},");

            // worldLaws
            writer.Write("\"worldLaws\":{\"list\":[");
            bool firstLaw = true;
            foreach (string age in DefaultAges)
            {
                if (!firstLaw) writer.Write(',');
                firstLaw = false;
                writer.Write("{\"name\":");
                writer.Write(JsonString(age));
                writer.Write('}');
            }
            foreach (var kv in blueprint.WorldLaws)
            {
                if (!firstLaw) writer.Write(',');
                firstLaw = false;
                writer.Write("{\"name\":");
                writer.Write(JsonString(kv.Key));
                if (kv.Value)
                    writer.Write('}');
                else
                    writer.Write(",\"boolVal\":false}");
            }
            writer.Write("]},");

            // tileMap
            writer.Write("\"tileMap\":[");
            for (int i = 0; i < tileMap.Count; i++)
            {
                if (i > 0) writer.Write(',');
                writer.Write(JsonString(tileMap[i]));
            }
            writer.Write("],");

            // tileArray (row-major RLE flipped vertically: WorldBox row 0 = South Pole / PNG row H-1)
            writer.Write("\"tileArray\":[");
            for (int yWb = 0; yWb < h; yWb++)
            {
                int yPng = h - 1 - yWb;
                int rowOff = yPng * w;

                if (yWb > 0) writer.Write(',');
                writer.Write('[');

                int prevIdx = tileToIdx[blueprint.TileIds[rowOff]];
                bool firstRun = true;

                for (int x = 1; x < w; x++)
                {
                    int curIdx = tileToIdx[blueprint.TileIds[rowOff + x]];
                    if (curIdx != prevIdx)
                    {
                        if (!firstRun) writer.Write(',');
                        firstRun = false;
                        writer.Write(prevIdx.ToString(CultureInfo.InvariantCulture));
                        prevIdx = curIdx;
                    }
                }

                if (!firstRun) writer.Write(',');
                writer.Write(prevIdx.ToString(CultureInfo.InvariantCulture));
                writer.Write(']');
            }
            writer.Write("],");

            // tileAmounts (row-major RLE run counts, streamed in a second pass with zero large buffer allocations)
            writer.Write("\"tileAmounts\":[");
            for (int yWb = 0; yWb < h; yWb++)
            {
                int yPng = h - 1 - yWb;
                int rowOff = yPng * w;

                if (yWb > 0) writer.Write(',');
                writer.Write('[');

                int prevIdx = tileToIdx[blueprint.TileIds[rowOff]];
                int runLen = 1;
                bool firstRun = true;

                for (int x = 1; x < w; x++)
                {
                    int curIdx = tileToIdx[blueprint.TileIds[rowOff + x]];
                    if (curIdx == prevIdx)
                    {
                        runLen++;
                    }
                    else
                    {
                        if (!firstRun) writer.Write(',');
                        firstRun = false;
                        writer.Write(runLen.ToString(CultureInfo.InvariantCulture));
                        prevIdx = curIdx;
                        runLen = 1;
                    }
                }

                if (!firstRun) writer.Write(',');
                writer.Write(runLen.ToString(CultureInfo.InvariantCulture));
                writer.Write(']');
            }
            writer.Write("],");

            // frozen_tiles (flat Y-up WorldBox coordinates: idx = yWb * W + x)
            writer.Write("\"frozen_tiles\":[");
            bool firstFrozen = true;
            for (int yWb = 0; yWb < h; yWb++)
            {
                int yPng = h - 1 - yWb;
                int pngRowOff = yPng * w;
                int wbRowOff = yWb * w;
                for (int x = 0; x < w; x++)
                {
                    if (!blueprint.FrozenMask[pngRowOff + x]) continue;
                    if (!firstFrozen) writer.Write(',');
                    firstFrozen = false;
                    writer.Write((wbRowOff + x).ToString(CultureInfo.InvariantCulture));
                }
            }
            writer.Write("],");

            // Empty simulation arrays (populated natively by PostLoadPopulator in-game for 0.51.2 compatibility)
            writer.Write("\"fire\":[],");
            writer.Write("\"conwayEater\":[],");
            writer.Write("\"conwayCreator\":[],");
            writer.Write("\"tiles\":[],");
            writer.Write("\"cities\":[],");
            writer.Write("\"actors_data\":[],");
            writer.Write("\"buildings\":[],");
            writer.Write("\"kingdoms\":[],");
            writer.Write("\"clans\":[],");
            writer.Write("\"alliances\":[],");
            writer.Write("\"wars\":[],");
            writer.Write("\"plots\":[],");
            writer.Write("\"relations\":[],");
            writer.Write("\"cultures\":[],");
            writer.Write("\"books\":[],");
            writer.Write("\"subspecies\":[],");
            writer.Write("\"languages\":[],");
            writer.Write("\"religions\":[],");
            writer.Write("\"families\":[],");
            writer.Write("\"armies\":[],");
            writer.Write("\"items\":[]");
            writer.Write('}');
        }

        public static string SerializeToJson(WorldBlueprint blueprint)
        {
            if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));
            using (var sw = new StringWriter(CultureInfo.InvariantCulture))
            {
                WriteJson(sw, blueprint);
                return sw.ToString();
            }
        }

        public static byte[] SerializeToWboxBytes(WorldBlueprint blueprint, CompressionLevel level = CompressionLevel.Fastest)
        {
            if (blueprint == null) throw new ArgumentNullException(nameof(blueprint));
            using (var ms = new MemoryStream(Math.Max(4096, blueprint.WidthTiles * blueprint.HeightTiles / 4)))
            {
                using (var zlib = new ZlibCodec.ZlibCompressStream(ms, level, leaveOpen: true))
                using (var writer = new StreamWriter(zlib, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 65536))
                {
                    WriteJson(writer, blueprint);
                    writer.Flush();
                }
                return ms.ToArray();
            }
        }

        public static Dictionary<string, bool> BuildWorldLaws(ImportSettings settings)
        {
            var laws = new Dictionary<string, bool>(DefaultWorldLaws.Count, StringComparer.Ordinal);
            foreach (var kv in DefaultWorldLaws)
                laws[kv.Key] = kv.Value;

            if (settings.PreserveOrogenWorldLaws)
            {
                laws["world_law_biome_overgrowth"] = false;
                laws["world_law_erosion"] = false;
            }
            laws["world_law_forever_cold"] = settings.EnableForeverColdLaw;
            return laws;
        }

        private static string JsonString(string value)
        {
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
