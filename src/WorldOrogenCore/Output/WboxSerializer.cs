using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;

namespace WorldOrogenCore.Output
{
    /// <summary>
    /// Serializes a WorldBlueprint into a 100% vanilla-compatible WorldBox 0.51.2 SavedMap (.wbox, saveVersion 16).
    /// Handles top-down PNG -> bottom-up WorldBox Y-axis inversion for both RLE tile rows and frozen_tiles,
    /// then compresses the UTF-8 JSON payload using RFC 1950 zlib framing.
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

        public static string SerializeToJson(WorldBlueprint blueprint)
        {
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

            var sb = new StringBuilder(Math.Max(4096, w * h * 2));
            sb.Append('{');
            sb.Append("\"saveVersion\":").Append(SaveVersion).Append(',');
            sb.Append("\"width\":").Append(blueprint.WidthChunks).Append(',');
            sb.Append("\"height\":").Append(blueprint.HeightChunks).Append(',');

            // mapStats
            sb.Append("\"mapStats\":{");
            sb.Append("\"name\":").Append(JsonString(blueprint.WorldName)).Append(',');
            sb.Append("\"description\":\"Imported from World Orogen equirectangular export\",");
            sb.Append("\"player_name\":\"God\",");
            sb.Append("\"player_mood\":\"serene\",");
            sb.Append("\"world_time\":0.0,");
            sb.Append("\"world_age_id\":\"age_hope\",");
            sb.Append("\"current_world_ages_duration\":3120.0,");
            sb.Append("\"current_age_progress\":0.0,");
            sb.Append("\"world_ages_slots\":[");
            for (int i = 0; i < DefaultAgeSlots.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonString(DefaultAgeSlots[i]));
            }
            sb.Append("],\"life_dna\":").Append(Math.Abs(blueprint.Seed == int.MinValue ? 0 : blueprint.Seed).ToString(CultureInfo.InvariantCulture));
            sb.Append("},");

            // worldLaws
            sb.Append("\"worldLaws\":{\"list\":[");
            bool firstLaw = true;
            foreach (string age in DefaultAges)
            {
                if (!firstLaw) sb.Append(',');
                firstLaw = false;
                sb.Append("{\"name\":").Append(JsonString(age)).Append('}');
            }
            foreach (var kv in blueprint.WorldLaws)
            {
                if (!firstLaw) sb.Append(',');
                firstLaw = false;
                if (kv.Value)
                    sb.Append("{\"name\":").Append(JsonString(kv.Key)).Append('}');
                else
                    sb.Append("{\"name\":").Append(JsonString(kv.Key)).Append(",\"boolVal\":false}");
            }
            sb.Append("]},");

            // tileMap
            sb.Append("\"tileMap\":[");
            for (int i = 0; i < tileMap.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(JsonString(tileMap[i]));
            }
            sb.Append("],");

            // tileArray & tileAmounts (row-major RLE flipped vertically: WorldBox row 0 = South Pole / PNG row H-1)
            var tileArraySb = new StringBuilder(Math.Max(1024, w * h));
            var tileAmountsSb = new StringBuilder(Math.Max(1024, w * h));
            tileArraySb.Append('[');
            tileAmountsSb.Append('[');

            for (int yWb = 0; yWb < h; yWb++)
            {
                int yPng = h - 1 - yWb;
                int rowOff = yPng * w;

                if (yWb > 0)
                {
                    tileArraySb.Append(',');
                    tileAmountsSb.Append(',');
                }
                tileArraySb.Append('[');
                tileAmountsSb.Append('[');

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
                        if (!firstRun) { tileArraySb.Append(','); tileAmountsSb.Append(','); }
                        firstRun = false;
                        tileArraySb.Append(prevIdx);
                        tileAmountsSb.Append(runLen);
                        prevIdx = curIdx;
                        runLen = 1;
                    }
                }

                if (!firstRun) { tileArraySb.Append(','); tileAmountsSb.Append(','); }
                tileArraySb.Append(prevIdx);
                tileAmountsSb.Append(runLen);

                tileArraySb.Append(']');
                tileAmountsSb.Append(']');
            }

            tileArraySb.Append(']');
            tileAmountsSb.Append(']');

            sb.Append("\"tileArray\":").Append(tileArraySb).Append(',');
            sb.Append("\"tileAmounts\":").Append(tileAmountsSb).Append(',');

            // frozen_tiles (flat Y-up WorldBox coordinates: idx = yWb * W + x)
            sb.Append("\"frozen_tiles\":[");
            bool firstFrozen = true;
            for (int yWb = 0; yWb < h; yWb++)
            {
                int yPng = h - 1 - yWb;
                int pngRowOff = yPng * w;
                int wbRowOff = yWb * w;
                for (int x = 0; x < w; x++)
                {
                    if (!blueprint.FrozenMask[pngRowOff + x]) continue;
                    if (!firstFrozen) sb.Append(',');
                    firstFrozen = false;
                    sb.Append(wbRowOff + x);
                }
            }
            sb.Append("],");

            // Empty simulation arrays (populated natively by PostLoadPopulator in-game for 0.51.2 compatibility)
            sb.Append("\"fire\":[],");
            sb.Append("\"conwayEater\":[],");
            sb.Append("\"conwayCreator\":[],");
            sb.Append("\"tiles\":[],");
            sb.Append("\"cities\":[],");
            sb.Append("\"actors_data\":[],");
            sb.Append("\"buildings\":[],");
            sb.Append("\"kingdoms\":[],");
            sb.Append("\"clans\":[],");
            sb.Append("\"alliances\":[],");
            sb.Append("\"wars\":[],");
            sb.Append("\"plots\":[],");
            sb.Append("\"relations\":[],");
            sb.Append("\"cultures\":[],");
            sb.Append("\"books\":[],");
            sb.Append("\"subspecies\":[],");
            sb.Append("\"languages\":[],");
            sb.Append("\"religions\":[],");
            sb.Append("\"families\":[],");
            sb.Append("\"armies\":[],");
            sb.Append("\"items\":[]");
            sb.Append('}');

            return sb.ToString();
        }

        public static byte[] SerializeToWboxBytes(WorldBlueprint blueprint, CompressionLevel level = CompressionLevel.Fastest)
        {
            string json = SerializeToJson(blueprint);
            byte[] utf8 = Encoding.UTF8.GetBytes(json);
            return ZlibCodec.Compress(utf8, level);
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
