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
            // Pass 1 (MapKoppenCode) is strictly natural-first; curated special sites apply in Pass 2.
            Assert.Equal("sand", BiomeClassifier.MapKoppenCode("BWh", null, null, 0.05f, 0.2f, false, 0.8f, thematic));
            Assert.Equal("rocklands", BiomeClassifier.MapKoppenCode("BWk", null, null, 0.3f, 0.5f, false, 0.5f, realistic));
            Assert.Equal("permafrost", BiomeClassifier.MapKoppenCode("ET", null, null, null, 0.2f, false, 0.5f, realistic));
            Assert.Equal("permafrost", BiomeClassifier.MapKoppenCode("EF", null, null, null, 0.2f, false, 0.5f, realistic));
            Assert.Equal("grass", BiomeClassifier.MapKoppenCode("Csa", 18f, 250f, 1.0f, 0.1f, true, 0.5f, realistic));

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
        public void EquatorialCoastalLowland_NextToSnowyPeak_DoesNotSpillPermafrostOrSnow()
        {
            const int w = 24, h = 24;
            int total = w * h;
            float[] elev = new float[total];
            byte[] koppen = new byte[total];
            float[] tempC = new float[total];
            float[] precip = new float[total];
            float[] iceSheet = new float[total];
            float[] snow = new float[total];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    bool isPolar = y <= 1; // ~75N..86N
                    if (isPolar)
                    {
                        elev[i] = x < 12 ? 0.25f : 0.03f;
                        koppen[i] = 30; // EF
                        tempC[i] = -14f;
                        precip[i] = 40f;
                        iceSheet[i] = 0.85f;
                        snow[i] = 0.9f;
                    }
                    else if (y >= 10 && y <= 14 && x >= 10 && x <= 14)
                    {
                        // Equatorial island with snowy 5.5 km summit in center, low coast adjacent.
                        if (x == 12 && y == 12)
                        {
                            elev[i] = 5.5f;
                            koppen[i] = 30; // EF alpine
                            tempC[i] = -10f;
                            iceSheet[i] = 0.8f;
                            snow[i] = 0.9f;
                        }
                        else if (x == 11 && y == 12)
                        {
                            // Contaminated coastal lowland soil_low
                            elev[i] = 0.20f;
                            koppen[i] = 29; // ET spill
                            tempC[i] = -4f; // dragged down by mountain
                            iceSheet[i] = 0.7f; // coarse 1-deg blur
                            snow[i] = 0.8f;
                        }
                        else if (x == 10 && y == 12)
                        {
                            // Contaminated coastal beach sand
                            elev[i] = 0.03f;
                            koppen[i] = 29;
                            tempC[i] = -3f;
                            iceSheet[i] = 0.65f;
                            snow[i] = 0.75f;
                        }
                        else
                        {
                            elev[i] = 0.22f;
                            koppen[i] = 1; // Af
                            tempC[i] = 26f;
                        }
                        precip[i] = 210f;
                    }
                    else
                    {
                        elev[i] = -2.5f;
                        koppen[i] = 0;
                        tempC[i] = 26f;
                        precip[i] = 180f;
                    }
                }
            }

            var settings = new ImportSettings { BeachWidthTiles = 0, EnableSeaIce = true, Seed = 42 };
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, settings);
            var biomes = BiomeClassifier.Classify(terrain, koppen, tempC, precip, null, null, iceSheet, snow, null, null, null, null, settings);

            int peak = 12 * w + 12;
            int lowSoil = 12 * w + 11;
            int lowSand = 12 * w + 10;
            int polarSoil = 0 * w + 4;
            int polarSand = 0 * w + 14;

            Assert.Equal("summit:snow_summit", biomes.TileIds[peak]);
            Assert.True(biomes.FrozenMask[peak]);

            Assert.NotEqual("permafrost", biomes.BiomeIds[lowSoil]);
            Assert.False(biomes.FrozenMask[lowSoil]);
            Assert.Equal("sand", biomes.TileIds[lowSand]);
            Assert.False(biomes.FrozenMask[lowSand]);

            Assert.Equal("soil_low:permafrost_low", biomes.TileIds[polarSoil]);
            Assert.True(biomes.FrozenMask[polarSoil]);
            Assert.Equal("sand:snow_sand", biomes.TileIds[polarSand]);
            Assert.True(biomes.FrozenMask[polarSand]);
        }

        [Fact]
        public void EquatorialCoastalLowland_WithoutTempLayer_CleansUpAlpineKoppenSpill()
        {
            const int w = 16, h = 16;
            int total = w * h;
            float[] elev = new float[total];
            byte[] koppen = new byte[total];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (y >= 6 && y <= 10 && x >= 5 && x <= 11)
                    {
                        elev[i] = 0.25f;
                        koppen[i] = 1; // Af tropical neighbors
                    }
                    else
                    {
                        elev[i] = -2.0f;
                        koppen[i] = 0;
                    }
                }
            }

            // Snowy equatorial mountain next to ET-contaminated coastal lowland tile.
            elev[8 * w + 8] = 5.2f;
            koppen[8 * w + 8] = 30;
            elev[8 * w + 7] = 0.20f;
            koppen[8 * w + 7] = 29;

            var settings = new ImportSettings { BeachWidthTiles = 0, Seed = 5 };
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, settings);
            var biomes = BiomeClassifier.Classify(terrain, koppen, null, null, null, null, null, null, null, null, null, null, settings);

            Assert.Equal("summit:snow_summit", biomes.TileIds[8 * w + 8]);
            Assert.Equal("jungle", biomes.BiomeIds[8 * w + 7]);
            Assert.False(biomes.FrozenMask[8 * w + 7]);
        }

        [Fact]
        public void CoastalLandMaskedScalars_DeDiluteOceanZeros()
        {
            float[] landFrac = { 0.5f, 0.25f, 0.10f, 1.0f };
            float[] aridity = { 0.6f, 2.0f, 0.5f, 1.5f };
            float[] growing = { 4.0f, 4.0f, 1.0f, 9.0f };
            float[] seaIce = { 0.4f, 0.6f, 0.9f, 0.0f };

            BandedResampler.CorrectLandMaskedScalar(aridity, landFrac, 5.0f);
            BandedResampler.CorrectLandMaskedScalar(growing, landFrac, 12.0f);
            BandedResampler.CorrectSeaMaskedScalar(seaIce, landFrac, 1.0f);

            Assert.Equal(1.2f, aridity[0], 3);
            Assert.Equal(5.0f, aridity[1], 3); // clamped at max
            Assert.Equal(0.5f, aridity[2], 3); // lf < 0.15 skipped
            Assert.Equal(1.5f, aridity[3], 3);

            Assert.Equal(8.0f, growing[0], 3);
            Assert.Equal(12.0f, growing[1], 3); // clamped at 12

            Assert.Equal(0.8f, seaIce[0], 3);
            Assert.Equal(0.8f, seaIce[1], 3);
            Assert.Equal(1.0f, seaIce[2], 3);
            Assert.Equal(0.0f, seaIce[3], 3);
        }

        [Fact]
        public void CroppedRegion_RespectsCropLatitude_AndDoesNotWrapBeachesHorizontally()
        {
            const int w = 16, h = 16;
            int total = w * h;
            float[] elev = new float[total];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    elev[y * w + x] = x < 3 ? -1.5f : 0.35f; // ocean left edge, land right edge
                }
            }

            var cropped = new ImportSettings
            {
                CropMinU = 0.25,
                CropMaxU = 0.75,
                CropMinV = 0.45,
                CropMaxV = 0.55,
                BeachWidthTiles = 1
            };

            // At equatorial crop (V 0.45..0.55), top and bottom rows are near 0..9 deg, not poles.
            Assert.True(BiomeClassifier.GetAbsoluteLatitudeDeg(0, h, cropped) < 10.0);
            Assert.True(BiomeClassifier.GetAbsoluteLatitudeDeg(h - 1, h, cropped) < 10.0);

            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, cropped);
            Assert.Equal("sand", terrain.BaseTiles[8 * w + 3]); // real shoreline on left
            Assert.Equal("soil_low", terrain.BaseTiles[8 * w + (w - 1)]); // right edge MUST NOT wrap to ocean left edge
            Assert.False(terrain.IsCoastalSand[8 * w + (w - 1)]);
        }

        [Fact]
        public void SpecialBiomeSites_KeepNaturalProtagonist_AndTargetMonotonousExpansesAndLandmarks()
        {
            const int w = 96, h = 64;
            int total = w * h;
            float[] elev = new float[total];
            byte[] koppen = new byte[total];
            byte[] rocks = new byte[total];
            float[] gems = new float[total];
            float[] aridity = new float[total];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    bool isOcean = x < 4 || x >= w - 4 || y < 4 || y >= h - 4;
                    if (isOcean)
                    {
                        elev[i] = -2.5f;
                        koppen[i] = 0;
                        continue;
                    }

                    elev[i] = 0.5f;
                    koppen[i] = x < 56 ? (byte)9 /* Cfb grass */ : (byte)4 /* BWh sand */;
                    aridity[i] = x < 56 ? 1.4f : 0.08f;
                    rocks[i] = 8; // granite default
                }
            }

            // Add a volcanic basalt upland landmark and a gem hotspot landmark.
            for (int y = 20; y <= 26; y++)
            {
                for (int x = 16; x <= 22; x++)
                {
                    int i = y * w + x;
                    elev[i] = 1.6f;
                    rocks[i] = 6; // basalt
                }
            }
            for (int y = 38; y <= 44; y++)
            {
                for (int x = 36; x <= 42; x++)
                {
                    int i = y * w + x;
                    elev[i] = 1.5f;
                    gems[i] = 0.92f;
                }
            }

            var specialSet = new HashSet<string>
            {
                "infernal", "crystal", "desert", "enchanted", "mushroom",
                "flower", "clover", "lemon", "celestial", "garlic"
            };

            var realisticSettings = new ImportSettings { EnableThematicBiomes = false, BeachWidthTiles = 1, Seed = 42 };
            var realisticTerrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, realisticSettings);
            var realisticBiomes = BiomeClassifier.Classify(realisticTerrain, koppen, null, null, aridity, null, null, null, null, rocks, null, gems, realisticSettings);
            Assert.DoesNotContain(realisticBiomes.BiomeIds, b => specialSet.Contains(b));

            var thematicSettings = new ImportSettings { EnableThematicBiomes = true, BeachWidthTiles = 1, Seed = 42 };
            var thematicTerrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, thematicSettings);
            var thematicBiomes = BiomeClassifier.Classify(thematicTerrain, koppen, null, null, aridity, null, null, null, null, rocks, null, gems, thematicSettings);

            int habitable = 0;
            int specialCount = 0;
            var foundSpecial = new HashSet<string>();
            for (int i = 0; i < total; i++)
            {
                string bt = thematicTerrain.BaseTiles[i];
                if (bt == "soil_low" || bt == "soil_high")
                {
                    habitable++;
                    if (specialSet.Contains(thematicBiomes.BiomeIds[i]))
                    {
                        specialCount++;
                        foundSpecial.Add(thematicBiomes.BiomeIds[i]);
                    }
                }
                else if (thematicTerrain.IsCoastalSand[i])
                {
                    Assert.Equal("sand", thematicBiomes.TileIds[i]);
                }
            }

            Assert.True(specialCount > 0, "Expected curated special sites when EnableThematicBiomes is true.");
            Assert.Contains("infernal", foundSpecial);
            Assert.Contains("crystal", foundSpecial);
            Assert.True(specialCount < habitable * 0.15, $"Natural biomes must stay primary protagonists (special={specialCount}/{habitable}).");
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
            Assert.Contains(plan.Placements, p => p.Kind == MineralKind.Gold || p.Kind == MineralKind.Mythril || p.Kind == MineralKind.Ore);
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

        [Fact]
        public void MapResourceToMineral_MapsOnlySixWorldBoxMineralsAndIgnoresOthers()
        {
            Assert.Equal(MineralKind.Stone, DepositClassifier.MapResourceToMineral("age-building-granite"));
            Assert.Equal(MineralKind.Stone, DepositClassifier.MapResourceToMineral("limestone"));
            Assert.Equal(MineralKind.Ore, DepositClassifier.MapResourceToMineral("iron"));
            Assert.Equal(MineralKind.Ore, DepositClassifier.MapResourceToMineral("lead-zinc"));
            Assert.Equal(MineralKind.Gold, DepositClassifier.MapResourceToMineral("deposits-gold"));
            Assert.Equal(MineralKind.Silver, DepositClassifier.MapResourceToMineral("silver"));
            Assert.Equal(MineralKind.Silver, DepositClassifier.MapResourceToMineral("age-bronze-leadsilver"));
            Assert.Equal(MineralKind.Mythril, DepositClassifier.MapResourceToMineral("platinum"));
            Assert.Equal(MineralKind.Mythril, DepositClassifier.MapResourceToMineral("age-gems-diamonds"));
            Assert.Equal(MineralKind.Adamantine, DepositClassifier.MapResourceToMineral("age-stone-obsidian"));
            Assert.Equal(MineralKind.Adamantine, DepositClassifier.MapResourceToMineral("age-building-volcanic"));

            Assert.Null(DepositClassifier.MapResourceToMineral("salt"));
            Assert.Null(DepositClassifier.MapResourceToMineral("oil-gas"));
            Assert.Null(DepositClassifier.MapResourceToMineral("coal"));
            Assert.Null(DepositClassifier.MapResourceToMineral("peat"));
            Assert.Null(DepositClassifier.MapResourceToMineral("clay"));
            Assert.Null(DepositClassifier.MapResourceToMineral("bitumen"));
            Assert.Null(DepositClassifier.MapResourceToMineral("arsenic"));
            Assert.Null(DepositClassifier.MapResourceToMineral("wood"));
            Assert.Null(DepositClassifier.MapResourceToMineral("age-fuel-wood"));
            Assert.True(DepositClassifier.IsVolcanicResource("age-stone-obsidian"));
            Assert.True(DepositClassifier.IsVolcanicResource("age-building-volcanic"));
        }

        [Fact]
        public void VolcanicPlanner_PlacesVolcanoAndGeyserWithSpacingAndRespectsToggle()
        {
            const int w = 128, h = 64;
            int total = w * h;
            float[] elev = new float[total];
            byte[] rocks = new byte[total];
            float[] volcanicMask = new float[total];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    elev[i] = 0.6f;
                    rocks[i] = 8; // granite default
                }
            }

            // High volcanic andesite peak (Volcano zone)
            for (int y = 20; y <= 24; y++)
            {
                for (int x = 28; x <= 32; x++)
                {
                    int i = y * w + x;
                    elev[i] = 3.8f;
                    rocks[i] = 7; // andesite
                    volcanicMask[i] = 0.9f;
                }
            }

            // Lower geothermal basalt foothill far enough from volcano (Geyser zone)
            for (int y = 38; y <= 44; y++)
            {
                for (int x = 86; x <= 92; x++)
                {
                    int i = y * w + x;
                    elev[i] = 1.1f;
                    rocks[i] = 6; // basalt
                    volcanicMask[i] = 0.5f;
                }
            }

            var enabled = new ImportSettings { WidthChunks = 2, HeightChunks = 1, BeachWidthTiles = 0, SpawnVolcanicFeatures = true, Seed = 11 };
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, enabled);
            var biomes = BiomeClassifier.Classify(terrain, null, null, null, null, null, null, null, null, rocks, null, null, enabled);

            var placed = VolcanicPlanner.Plan(terrain, biomes, rocks, volcanicMask, enabled);
            Assert.Contains(placed, p => p.Kind == VolcanicFeatureKind.Volcano);
            Assert.Contains(placed, p => p.Kind == VolcanicFeatureKind.Geyser);

            var disabled = new ImportSettings { WidthChunks = 2, HeightChunks = 1, BeachWidthTiles = 0, SpawnVolcanicFeatures = false, Seed = 11 };
            Assert.Empty(VolcanicPlanner.Plan(terrain, biomes, rocks, volcanicMask, disabled));
        }

        [Fact]
        public void FloraFaunaPlanner_UsesWoodCoverForForestTreesAndSuppressesTreesWhenBare()
        {
            const int w = 64, h = 32;
            int total = w * h;
            float[] elev = new float[total];
            float[] woodCover = new float[total];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    elev[i] = 0.5f;
                    woodCover[i] = x < 32 ? 0.95f : 0.0f;
                }
            }

            var settings = new ImportSettings { BeachWidthTiles = 0, FloraDensity = 0.8f, SpawnWildlife = false, Seed = 13 };
            var terrain = TerrainClassifier.Classify(w, h, elev, null, null, null, null, null, null, settings);
            var biomes = BiomeClassifier.Classify(terrain, null, null, null, null, null, null, null, null, null, null, null, settings);

            var (flora, _) = FloraFaunaPlanner.Plan(terrain, biomes, null, null, null, System.Array.Empty<MineralPlacement>(), settings, woodCover);

            int treesWest = 0;
            int treesEast = 0;
            foreach (var f in flora)
            {
                if (f.Kind != FloraKind.Tree) continue;
                if (f.X < 32) treesWest++;
                else treesEast++;
            }

            Assert.True(treesWest > 20, $"Expected dense trees where woodCover=0.95, got {treesWest}.");
            Assert.Equal(0, treesEast);
        }

        [Fact]
        public void MineralAndFloraBalance_PrioritizesStoneAndTreesOverOre_AndExcludesFertileRiverbanks()
        {
            const int w = 96, h = 64;
            int total = w * h;
            float[] elev = new float[total];
            byte[] rocks = new byte[total];
            float[] oreMask = new float[total];
            var waterKind = new RiverTileKind[total];
            var isBank = new bool[total];
            var baseTiles = new string[total];
            var isLand = new bool[total];
            var isCoastal = new bool[total];
            int riverCount = 0;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    bool isOcean = x < 4 || x >= w - 4 || y < 4 || y >= h - 4;
                    if (isOcean)
                    {
                        elev[i] = -2.0f;
                        baseTiles[i] = "deep_ocean";
                        isLand[i] = false;
                        continue;
                    }

                    isLand[i] = true;
                    elev[i] = (x % 16 < 4) ? 2.6f : 0.6f; // mix of hills and soil_low
                    baseTiles[i] = (x % 16 < 4) ? "hills" : "soil_low";
                    rocks[i] = (x < 48) ? (byte)8 /* granite */ : (byte)6 /* basalt */;
                    oreMask[i] = 0.90f; // intentionally aggressive ore mask, NO stone mask

                    if (x == 48)
                    {
                        waterKind[i] = RiverTileKind.RiverShallow;
                        baseTiles[i] = "shallow_waters";
                        isLand[i] = false;
                        riverCount++;
                    }
                    else if (x == 47 || x == 49)
                    {
                        isBank[i] = true;
                    }
                }
            }

            var river = new RiverNetworkResult(waterKind, isBank, riverCount, 0);
            var terrain = new TerrainGrid(w, h, baseTiles, isLand, elev, isCoastal, river);
            var settings = new ImportSettings
            {
                BeachWidthTiles = 0,
                RiverBankStyle = RiverBankStyle.FertileSoil,
                MineralDensity = 0.8f,
                FloraDensity = 0.8f,
                SpawnWildlife = false,
                Seed = 42
            };
            var biomes = BiomeClassifier.Classify(terrain, null, null, null, null, null, null, null, null, rocks, null, null, settings);
            var masks = new Dictionary<MineralKind, float[]> { [MineralKind.Ore] = oreMask };

            var depositPlan = DepositClassifier.Plan(terrain, biomes, masks, null, rocks, settings);
            var (flora, _) = FloraFaunaPlanner.Plan(terrain, biomes, null, null, null, depositPlan.Placements, settings);

            int stoneCount = 0;
            int oreCount = 0;
            int onBankCount = 0;
            foreach (var m in depositPlan.Placements)
            {
                if (m.Kind == MineralKind.Stone) stoneCount++;
                else if (m.Kind == MineralKind.Ore) oreCount++;
                if (isBank[m.Y * w + m.X]) onBankCount++;
            }

            Assert.True(depositPlan.Placements.Count > 0, "Expected mineral placements.");
            Assert.True(stoneCount > 0, $"Expected natural Stone outcrops even without a stone mask (got {stoneCount}).");
            Assert.True(oreCount <= depositPlan.Placements.Count * 0.55,
                $"Ore must not dominate world minerals (ore={oreCount}, total={depositPlan.Placements.Count}).");
            Assert.Equal(0, onBankCount);
            Assert.True(flora.Count > depositPlan.Placements.Count * 3,
                $"Flora should vastly outnumber minerals (flora={flora.Count}, minerals={depositPlan.Placements.Count}).");
        }

        [Fact]
        public void FertileRiverbanks_PrioritizeBerryBushesOverOtherRiparianFlora()
        {
            const int w = 64, h = 48;
            int total = w * h;
            float[] elev = new float[total];
            string[] baseTiles = new string[total];
            bool[] isLand = new bool[total];
            bool[] isCoastal = new bool[total];
            var waterKind = new RiverTileKind[total];
            var isBank = new bool[total];
            int riverCount = 0;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (x == 32)
                    {
                        elev[i] = -0.1f;
                        baseTiles[i] = "shallow_waters";
                        isLand[i] = false;
                        waterKind[i] = RiverTileKind.RiverShallow;
                        riverCount++;
                    }
                    else
                    {
                        elev[i] = 0.5f;
                        baseTiles[i] = "soil_low";
                        isLand[i] = true;
                        if (x == 31 || x == 33)
                            isBank[i] = true;
                    }
                }
            }

            var river = new RiverNetworkResult(waterKind, isBank, riverCount, 0);
            var terrain = new TerrainGrid(w, h, baseTiles, isLand, elev, isCoastal, river);
            var settings = new ImportSettings
            {
                BeachWidthTiles = 0,
                RiverBankStyle = RiverBankStyle.FertileSoil,
                FloraDensity = 0.8f,
                SpawnWildlife = false,
                Seed = 17
            };
            var biomes = BiomeClassifier.Classify(terrain, null, null, null, null, null, null, null, null, null, null, null, settings);
            var (flora, _) = FloraFaunaPlanner.Plan(terrain, biomes, null, null, null, System.Array.Empty<MineralPlacement>(), settings);

            int riparianTotal = 0;
            int riparianBushes = 0;
            foreach (var f in flora)
            {
                int i = f.Y * w + f.X;
                bool isRiparian = isBank[i] ||
                    (f.X > 0 && isBank[i - 1]) ||
                    (f.X + 1 < w && isBank[i + 1]) ||
                    (f.Y > 0 && isBank[i - w]) ||
                    (f.Y + 1 < h && isBank[i + w]);
                if (!isRiparian) continue;
                riparianTotal++;
                if (f.Kind == FloraKind.Bush) riparianBushes++;
            }

            Assert.True(riparianBushes > 15, $"Expected abundant berry bushes on fertile riverbanks, got {riparianBushes}.");
            Assert.True(riparianBushes > riparianTotal * 0.5,
                $"Berry bushes should form majority of fertile riverbank flora (bushes={riparianBushes}/{riparianTotal}).");
        }

        [Fact]
        public void SpecialBiomeSites_RespectNaturalRiverAndMountainBarriers()
        {
            const int w = 96, h = 64;
            int total = w * h;
            foreach (bool useMountainBarrier in new[] { false, true })
            {
                float[] elev = new float[total];
                string[] baseTiles = new string[total];
                bool[] isLand = new bool[total];
                bool[] isCoastal = new bool[total];
                byte[] koppen = new byte[total];
                byte[] rocks = new byte[total];
                float[] gems = new float[total];
                var waterKind = new RiverTileKind[total];
                var isBank = new bool[total];
                int riverCount = 0;

                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        bool isOcean = x < 4 || x >= w - 4 || y < 4 || y >= h - 4;
                        if (isOcean)
                        {
                            elev[i] = -2.5f;
                            baseTiles[i] = "deep_ocean";
                            isLand[i] = false;
                            koppen[i] = 0;
                            continue;
                        }

                        elev[i] = 0.5f;
                        baseTiles[i] = "soil_low";
                        isLand[i] = true;
                        koppen[i] = 9; // Cfb grass
                        rocks[i] = 8; // granite

                        // Full-length natural barrier at x = 48 separating west and east sides.
                        if (x == 48)
                        {
                            if (useMountainBarrier)
                            {
                                elev[i] = 3.8f;
                                baseTiles[i] = "mountains";
                            }
                            else
                            {
                                elev[i] = -0.1f;
                                baseTiles[i] = "shallow_waters";
                                isLand[i] = false;
                                waterKind[i] = RiverTileKind.RiverShallow;
                                riverCount++;
                            }
                        }

                        // Gem hotspot pressed close against the west side of the barrier.
                        if (x >= 40 && x <= 46 && y >= 26 && y <= 36)
                        {
                            elev[i] = 1.4f;
                            baseTiles[i] = "soil_high";
                            gems[i] = 0.95f;
                        }
                    }
                }

                var river = useMountainBarrier ? null : new RiverNetworkResult(waterKind, isBank, riverCount, 0);
                var terrain = new TerrainGrid(w, h, baseTiles, isLand, elev, isCoastal, river);
                var settings = new ImportSettings { EnableThematicBiomes = true, BeachWidthTiles = 0, Seed = 42 };
                var biomes = BiomeClassifier.Classify(terrain, koppen, null, null, null, null, null, null, null, rocks, null, gems, settings);

                int crystalWest = 0;
                int crystalEast = 0;
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        if (biomes.BiomeIds[y * w + x] != "crystal") continue;
                        if (x < 48) crystalWest++;
                        else if (x > 48) crystalEast++;
                    }
                }

                Assert.True(crystalWest > 0, $"Expected crystal site west of barrier (mountain={useMountainBarrier}).");
                Assert.Equal(0, crystalEast);
            }
        }

        [Fact]
        public void BuildGemHotspots_ReturnsNullWhenMissingOrAllZero()
        {
            Assert.Null(DepositClassifier.BuildGemHotspots(16, null));
            Assert.Null(DepositClassifier.BuildGemHotspots(16, new Dictionary<MineralKind, float[]>()));
            Assert.Null(DepositClassifier.BuildGemHotspots(16, new Dictionary<MineralKind, float[]>
            {
                [MineralKind.Ore] = new float[] { 0.8f, 0.9f }
            }));
            Assert.Null(DepositClassifier.BuildGemHotspots(16, new Dictionary<MineralKind, float[]>
            {
                [MineralKind.Mythril] = new float[16]
            }));

            var valid = new float[16];
            valid[5] = 0.75f;
            float[]? result = DepositClassifier.BuildGemHotspots(16, new Dictionary<MineralKind, float[]>
            {
                [MineralKind.Mythril] = valid
            });
            Assert.NotNull(result);
            Assert.Equal(0.75f, result![5]);
        }
    }
}
