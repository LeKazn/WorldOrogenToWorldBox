using System.Collections.Generic;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Output;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class BiomeAndDepositMappingTests
    {
        [Fact]
        public void KoppenMapping_UsesExactWorldBoxSpellingsAndPermafrostForPoles()
        {
            var realistic = new ImportSettings { EnableThematicBiomes = false };
            var thematic = new ImportSettings { EnableThematicBiomes = true };

            Assert.Equal("jungle", BiomeClassifier.MapKoppenCode("Af", null, null, null, 0.2f, false, 0.5f, realistic));
            Assert.Equal("savanna", BiomeClassifier.MapKoppenCode("Aw", null, null, null, 0.2f, false, 0.5f, realistic));
            Assert.Equal("sand", BiomeClassifier.MapKoppenCode("BWh", null, null, 0.05f, 0.2f, false, 0.8f, realistic));
            Assert.Equal("desert", BiomeClassifier.MapKoppenCode("BWh", null, null, 0.05f, 0.2f, false, 0.8f, thematic));
            Assert.Equal("rocklands", BiomeClassifier.MapKoppenCode("BWk", null, null, 0.3f, 0.5f, false, 0.5f, realistic));
            Assert.Equal("permafrost", BiomeClassifier.MapKoppenCode("ET", null, null, null, 0.2f, false, 0.5f, realistic));
            Assert.Equal("permafrost", BiomeClassifier.MapKoppenCode("EF", null, null, null, 0.2f, false, 0.5f, realistic));

            // Verified in WorldBox 0.51.2 Assembly-CSharp.dll: single-p "maple" spelling!
            Assert.Equal("maple", BiomeClassifier.MapKoppenCode("Dfb", null, null, null, 0.4f, false, 0.9f, realistic));
            Assert.Equal("birch", BiomeClassifier.MapKoppenCode("Dfb", null, null, null, 0.4f, false, 0.2f, realistic));
        }

        [Fact]
        public void HighElevationWithSnow_ProducesSnowSummitSnowBlockAndPolarPermafrostFrozen()
        {
            const int w = 4, h = 2;
            float[] elev = { 6.0f, 0.5f, 0.5f, -4.0f, 4.3f, 3.8f, 0.5f, 0.5f };
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, new ImportSettings { BeachWidthTiles = 0 });
            byte[] koppen = { 30 /* EF */, 30 /* EF */, 1 /* Af */, 0, 18 /* Dfb */, 9 /* Cfb */, 9, 9 };

            var biomes = BiomeClassifier.Classify(
                terrain, koppen, null, null, null, null, null, null, null, null, null, null,
                new ImportSettings { Seed = 7 });

            Assert.Equal("summit:snow_summit", biomes.TileIds[0]);
            Assert.True(biomes.FrozenMask[0]);
            Assert.Equal("soil_low:permafrost_low", biomes.TileIds[1]);
            Assert.True(biomes.FrozenMask[1]);
            Assert.Equal("soil_low:jungle_low", biomes.TileIds[2]);
            Assert.False(biomes.FrozenMask[2]);
            Assert.Equal("deep_ocean", biomes.TileIds[3]);
            Assert.Equal("mountains:snow_block", biomes.TileIds[4]);
            Assert.True(biomes.FrozenMask[4]);
            Assert.Equal("mountains", biomes.TileIds[5]);
            Assert.False(biomes.FrozenMask[5]);
        }

        [Fact]
        public void DistrictsGeoJsonAndCsv_ParseAndGenerateDirectedMinerals()
        {
            string geojson = @"{
              ""type"": ""FeatureCollection"",
              ""features"": [
                { ""type"": ""Feature"", ""geometry"": { ""type"": ""Point"", ""coordinates"": [0.0, 0.0] }, ""properties"": { ""resource"": ""gold"", ""grade"": ""rich"" } },
                { ""type"": ""Feature"", ""geometry"": { ""type"": ""Point"", ""coordinates"": [45.0, 0.0] }, ""properties"": { ""resource"": ""diamonds"", ""richness"": 0.95 } }
              ]
            }";

            string csv = "resource,grade,latitude,longitude\niron,rich,0,-45\nlimestone,moderate,0,-90\n";

            var geoPts = DepositClassifier.ParseDistrictsGeoJson(geojson);
            var csvPts = DepositClassifier.ParseDistrictsCsv(csv);

            Assert.Equal(2, geoPts.Count);
            Assert.Equal("gold", geoPts[0].Resource);
            Assert.Equal("diamonds", geoPts[1].Resource);
            Assert.Equal(2, csvPts.Count);
            Assert.Equal("iron", csvPts[0].Resource);

            const int w = 64, h = 32;
            float[] elev = new float[w * h];
            for (int i = 0; i < elev.Length; i++) elev[i] = 0.5f;
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, new ImportSettings { BeachWidthTiles = 0 });
            var biomes = BiomeClassifier.Classify(terrain, null, null, null, null, null, null, null, null, null, null, null, new ImportSettings());

            var combined = new List<DistrictPoint>();
            combined.AddRange(geoPts);
            combined.AddRange(csvPts);

            var plan = DepositClassifier.Plan(terrain, biomes, null, combined, null, new ImportSettings { MineralDensity = 1.0f, Seed = 1 });
            Assert.NotEmpty(plan.Placements);
            Assert.Contains(plan.Placements, p => p.Kind == MineralKind.Gold || p.Kind == MineralKind.Gems || p.Kind == MineralKind.Ore);
        }

        [Fact]
        public void NoGeologyLayers_UsesElevationFallbackForMinerals()
        {
            const int w = 64, h = 32;
            float[] elev = new float[w * h];
            for (int i = 0; i < elev.Length; i++) elev[i] = 2.8f; // hills
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, new ImportSettings { BeachWidthTiles = 0 });
            var biomes = BiomeClassifier.Classify(terrain, null, null, null, null, null, null, null, null, null, null, null, new ImportSettings());

            var plan = DepositClassifier.Plan(terrain, biomes, null, null, null, new ImportSettings { MineralDensity = 0.8f, Seed = 99 });
            Assert.NotEmpty(plan.Placements);
            Assert.Contains(plan.Placements, p => p.Kind == MineralKind.Stone);
        }
    }
}
