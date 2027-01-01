using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using WorldOrogenCore.IO;
using WorldOrogenCore.Output;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class WboxSerializerTests
    {
        [Fact]
        public void WboxOutput_HasValidV16Schema_InvertedYAxis_ExactRle_AndOrogenLaws()
        {
            const int wc = 2, hc = 1;
            const int w = wc * 64; // 128
            const int h = hc * 64; // 64

            string[] tiles = new string[w * h];
            bool[] frozen = new bool[w * h];

            // Top row (PNG y=0, North Pole) = summit:snow_summit (frozen)
            // Bottom row (PNG y=63, South Pole) = soil_low:jungle_low (not frozen)
            // Middle rows = deep_ocean
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (y == 0)
                    {
                        tiles[i] = "summit:snow_summit";
                        frozen[i] = true;
                    }
                    else if (y == h - 1)
                    {
                        tiles[i] = "soil_low:jungle_low";
                    }
                    else
                    {
                        tiles[i] = "deep_ocean";
                    }
                }
            }

            var settings = new ImportSettings
            {
                WidthChunks = wc,
                HeightChunks = hc,
                PreserveOrogenWorldLaws = true,
                EnableForeverColdLaw = false,
                Seed = 77
            };

            var bp = new WorldBlueprint(
                "TestWorld", wc, hc, tiles, frozen,
                new string[w * h],
                new List<MineralPlacement>(),
                new List<FloraPlacement>(),
                new List<WildlifePlacement>(),
                WboxSerializer.BuildWorldLaws(settings),
                settings.Seed,
                new BlueprintStats());

            byte[] wbox = WboxSerializer.SerializeToWboxBytes(bp);
            Assert.True(wbox.Length > 0);

            byte[] jsonBytes = ZlibCodec.Decompress(wbox);
            string json = Encoding.UTF8.GetString(jsonBytes);
            string directJson = WboxSerializer.SerializeToJson(bp);
            Assert.Equal(directJson, json);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            Assert.Equal(16, root.GetProperty("saveVersion").GetInt32());
            Assert.Equal(wc, root.GetProperty("width").GetInt32());
            Assert.Equal(hc, root.GetProperty("height").GetInt32());

            var tileMap = new List<string>();
            foreach (var el in root.GetProperty("tileMap").EnumerateArray())
                tileMap.Add(el.GetString()!);

            var tileArray = root.GetProperty("tileArray");
            var tileAmounts = root.GetProperty("tileAmounts");
            Assert.Equal(h, tileArray.GetArrayLength());
            Assert.Equal(h, tileAmounts.GetArrayLength());

            // Verify every row's RLE amounts sum to width.
            for (int yWb = 0; yWb < h; yWb++)
            {
                int sum = 0;
                foreach (var cnt in tileAmounts[yWb].EnumerateArray())
                    sum += cnt.GetInt32();
                Assert.Equal(w, sum);
            }

            // WorldBox row 0 (South Pole) MUST be PNG row H-1 (jungle_low)
            int southIdx = tileArray[0][0].GetInt32();
            Assert.Equal("soil_low:jungle_low", tileMap[southIdx]);

            // WorldBox row H-1 (North Pole) MUST be PNG row 0 (summit:snow_summit)
            int northIdx = tileArray[h - 1][0].GetInt32();
            Assert.Equal("summit:snow_summit", tileMap[northIdx]);

            // frozen_tiles for PNG row 0 must sit at WorldBox row H-1 => indices [(h-1)*w .. h*w-1]
            var frozenEl = root.GetProperty("frozen_tiles");
            Assert.Equal(w, frozenEl.GetArrayLength());
            Assert.Equal((h - 1) * w, frozenEl[0].GetInt32());
            Assert.Equal(h * w - 1, frozenEl[w - 1].GetInt32());

            // Verify PreserveOrogenWorldLaws disabled overgrowth and erosion.
            bool foundOvergrowthFalse = false;
            bool foundErosionFalse = false;
            foreach (var law in root.GetProperty("worldLaws").GetProperty("list").EnumerateArray())
            {
                string name = law.GetProperty("name").GetString()!;
                if (name == "world_law_biome_overgrowth")
                    foundOvergrowthFalse = law.TryGetProperty("boolVal", out var bv) && !bv.GetBoolean();
                if (name == "world_law_erosion")
                    foundErosionFalse = law.TryGetProperty("boolVal", out var bv) && !bv.GetBoolean();
            }
            Assert.True(foundOvergrowthFalse);
            Assert.True(foundErosionFalse);
        }
    }
}
