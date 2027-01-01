using System.IO;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class ResamplerAndWrapTests
    {
        [Fact]
        public void LongitudeWrap_ShiftsAcrossDateLineCorrectly()
        {
            // 256x128 where western quarter (x=0..63) is high land (+5km), rest is ocean (-5km).
            const int sw = 256, sh = 128;
            ushort[] h16 = new ushort[sw * sh];
            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    double km = x < 64 ? 5.0 : -5.0;
                    h16[y * sw + x] = (ushort)System.Math.Round((km - OrogenLayerCatalog.HeightMinKm) / (OrogenLayerCatalog.HeightMaxKm - OrogenLayerCatalog.HeightMinKm) * 65535.0);
                }
            }
            byte[] png = PngEncoder.EncodeGray16(sw, sh, h16);

            // Shift center longitude by -135° so western strip (center ~45°/360° = -135°) moves to middle of output.
            var settings = new ImportSettings { WidthChunks = 2, HeightChunks = 1, CenterLongitudeDeg = -135.0 };
            using var ms = new MemoryStream(png);
            float[] resampled = BandedResampler.ResampleContinuousScalar(ms, 128, 64, OrogenLayerCatalog.HeightmapScale, settings);

            Assert.True(resampled[32 * 128 + 64] > 3.5f, "Center tile should be high land after longitude wrap.");
            Assert.True(resampled[32 * 128 + 0] < -3.5f, "Left edge should be ocean after longitude wrap.");
        }

        [Fact]
        public void CropRegion_SamplesOnlyRequestedSubRect()
        {
            const int sw = 256, sh = 128;
            ushort[] h16 = new ushort[sw * sh];
            // Only bottom-right quadrant has +4km land
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                    h16[y * sw + x] = (x >= 128 && y >= 64) ? (ushort)49152 : (ushort)10000;

            byte[] png = PngEncoder.EncodeGray16(sw, sh, h16);
            var settings = new ImportSettings
            {
                WidthChunks = 1,
                HeightChunks = 1,
                CropMinU = 0.5,
                CropMaxU = 1.0,
                CropMinV = 0.5,
                CropMaxV = 1.0
            };

            using var ms = new MemoryStream(png);
            float[] res = BandedResampler.ResampleContinuousScalar(ms, 64, 64, OrogenLayerCatalog.HeightmapScale, settings);
            Assert.True(res[32 * 64 + 32] > 3.5f);
        }

        [Fact]
        public void CategoricalMode_PreservesCoastalLandClassInsteadOfSea()
        {
            const int sw = 16, sh = 8;
            byte[] idx = new byte[sw * sh];
            // In top-left 2x2 block: 3 sea pixels (0) and 1 rainforest pixel (1).
            idx[0] = 1; // Class Af
            byte[] png = PngEncoder.EncodeGray8(sw, sh, idx);

            using var ms = new MemoryStream(png);
            var res = BandedResampler.ResampleCategoricalIndex(ms, 8, 4, OrogenLayerCatalog.KoppenClasses.Length, null, new ImportSettings { WidthChunks = 1, HeightChunks = 1 });

            Assert.Equal((byte)1, res.Classes[0]);
            Assert.Equal(0.75f, res.SeaFraction[0], 2);
        }

        [Fact]
        public void LandHeightmap_IgnoreZero_ExcludesSeaPixelsFromLandAverage()
        {
            const int sw = 8, sh = 4;
            ushort[] data = new ushort[sw * sh];
            // Top-left 2x2 block: 3 zeros (sea) + 1 land pixel at max (+9 km = 65535)
            data[0] = 65535;
            byte[] png = PngEncoder.EncodeGray16(sw, sh, data);
            float[] landFrac = new float[4 * 2];

            using var ms = new MemoryStream(png);
            float[] elev = BandedResampler.ResampleContinuousScalar(
                ms, 4, 2, OrogenLayerCatalog.LandHeightmapScale,
                new ImportSettings { WidthChunks = 1, HeightChunks = 1 },
                ignoreZero: true,
                landFractionOut: landFrac);

            Assert.InRange(elev[0], 8.9f, 9.01f);
            Assert.Equal(0.25f, landFrac[0], 2);
        }

        [Fact]
        public void HeightmapResampling_CoastalTileMostlyLand_StaysLandDespiteDeepOceanNeighbor()
        {
            // 16x8 heightmap where each 4x4 block covers one 4x2 tile.
            // Top-left 4x4 block: 11 land pixels (+0.15 km) and 5 deep-ocean pixels (-4.5 km).
            // Linear signed mean would be -1.30 km (flooded!), whereas majority-vote keeps it land (+0.15 km).
            const int sw = 16, sh = 8;
            ushort[] h16 = new ushort[sw * sh];
            ushort landRaw = EncodeHeightKm(0.15);
            ushort deepRaw = EncodeHeightKm(-4.5);

            for (int i = 0; i < h16.Length; i++) h16[i] = deepRaw;
            int placed = 0;
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    if (placed < 11)
                    {
                        h16[y * sw + x] = landRaw;
                        placed++;
                    }
                }
            }

            byte[] png = PngEncoder.EncodeGray16(sw, sh, h16);
            var settings = new ImportSettings { WidthChunks = 1, HeightChunks = 1, BeachWidthTiles = 0 };
            HeightmapResampleResult hm;
            using (var ms = new MemoryStream(png))
                hm = BandedResampler.ResampleHeightmap(ms, 4, 2, OrogenLayerCatalog.HeightmapScale, settings);

            Assert.True(hm.LandFraction[0] > 0.65f, $"Expected majority land fraction, got {hm.LandFraction[0]}");
            Assert.True(hm.ElevationKm[0] > 0.1f, $"Expected positive land elevation, got {hm.ElevationKm[0]}");

            TerrainGrid terrain = TerrainClassifier.Classify(4, 2, null, null, null, null, null, null, null, settings, hm);
            Assert.True(terrain.IsLand[0]);
            Assert.NotEqual("deep_ocean", terrain.BaseTiles[0]);
            Assert.NotEqual("close_ocean", terrain.BaseTiles[0]);
            Assert.NotEqual("shallow_waters", terrain.BaseTiles[0]);
        }

        [Fact]
        public void HeightmapResampling_ZeroMeterQuantization_StaysLand()
        {
            // World Orogen encodes 0.0 m on -11..+9 km as Math.round(65535 * 0.55) = 36044,
            // which decodes to -0.0000763 km. With epsilon, 36044 stays land while 36041 (-1 m) stays sea.
            const int sw = 4, sh = 2;
            ushort[] h16 =
            {
                36044, 36041, 36044, 36041,
                36044, 36041, 36044, 36041
            };

            byte[] png = PngEncoder.EncodeGray16(sw, sh, h16);
            var settings = new ImportSettings { WidthChunks = 1, HeightChunks = 1, BeachWidthTiles = 0, SeaLevelOffsetKm = 0.0 };
            HeightmapResampleResult hm;
            using (var ms = new MemoryStream(png))
                hm = BandedResampler.ResampleHeightmap(ms, 4, 2, OrogenLayerCatalog.HeightmapScale, settings);

            Assert.Equal(1.0f, hm.LandFraction[0]);
            Assert.Equal(0.0f, hm.LandFraction[1]);

            TerrainGrid terrain = TerrainClassifier.Classify(4, 2, null, null, null, null, null, null, null, settings, hm);
            Assert.True(terrain.IsLand[0]);
            Assert.False(terrain.IsLand[1]);
        }

        [Fact]
        public void RowBandedResampling_DownscaleAndUpscale_RemainExact()
        {
            // Downscale 256x128 -> 64x32 with row-banded ring buffer wrapping many times.
            const int sw = 256, sh = 128;
            byte[] kopDown = new byte[sw * sh];
            ushort[] hmDown = new ushort[sw * sh];
            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    int i = y * sw + x;
                    bool upper = y < sh / 2;
                    kopDown[i] = upper ? (byte)1 /* Af */ : (byte)9 /* Cfb */;
                    hmDown[i] = EncodeHeightKm(upper ? 1.5 : 0.3);
                }
            }

            var downSettings = new ImportSettings { WidthChunks = 1, HeightChunks = 1 };
            CategoricalResampleResult catDown;
            using (var ms = new MemoryStream(PngEncoder.EncodeGray8(sw, sh, kopDown)))
                catDown = BandedResampler.ResampleCategoricalIndex(ms, 64, 32, OrogenLayerCatalog.KoppenClasses.Length, null, downSettings);
            Assert.Equal((byte)1, catDown.Classes[0]);
            Assert.Equal((byte)1, catDown.Classes[15 * 64 + 32]);
            Assert.Equal((byte)9, catDown.Classes[16 * 64 + 32]);
            Assert.Equal((byte)9, catDown.Classes[31 * 64 + 63]);

            HeightmapResampleResult hmResDown;
            using (var ms = new MemoryStream(PngEncoder.EncodeGray16(sw, sh, hmDown)))
                hmResDown = BandedResampler.ResampleHeightmap(ms, 64, 32, OrogenLayerCatalog.HeightmapScale, downSettings);
            Assert.InRange(hmResDown.ElevationKm[0], 1.4f, 1.6f);
            Assert.InRange(hmResDown.ElevationKm[31 * 64 + 63], 0.2f, 0.4f);

            // Upscale 32x16 -> 128x64 (each source row spans 4 destination rows).
            const int uw = 32, uh = 16;
            byte[] kopUp = new byte[uw * uh];
            ushort[] hmUp = new ushort[uw * uh];
            for (int y = 0; y < uh; y++)
            {
                for (int x = 0; x < uw; x++)
                {
                    int i = y * uw + x;
                    bool left = x < uw / 2;
                    kopUp[i] = (y < uh / 2)
                        ? (left ? (byte)1 : (byte)4)
                        : (left ? (byte)9 : (byte)18);
                    hmUp[i] = EncodeHeightKm(left ? 2.0 : -3.0);
                }
            }

            var upSettings = new ImportSettings { WidthChunks = 2, HeightChunks = 1 };
            CategoricalResampleResult catUp;
            using (var ms = new MemoryStream(PngEncoder.EncodeGray8(uw, uh, kopUp)))
                catUp = BandedResampler.ResampleCategoricalIndex(ms, 128, 64, OrogenLayerCatalog.KoppenClasses.Length, null, upSettings);
            Assert.Equal((byte)1, catUp.Classes[2 * 128 + 2]);
            Assert.Equal((byte)4, catUp.Classes[2 * 128 + 120]);
            Assert.Equal((byte)9, catUp.Classes[60 * 128 + 2]);
            Assert.Equal((byte)18, catUp.Classes[60 * 128 + 120]);

            HeightmapResampleResult hmResUp;
            using (var ms = new MemoryStream(PngEncoder.EncodeGray16(uw, uh, hmUp)))
                hmResUp = BandedResampler.ResampleHeightmap(ms, 128, 64, OrogenLayerCatalog.HeightmapScale, upSettings);
            Assert.InRange(hmResUp.ElevationKm[30 * 128 + 10], 1.9f, 2.1f);
            Assert.InRange(hmResUp.ElevationKm[30 * 128 + 110], -3.1f, -2.9f);
        }

        private static ushort EncodeHeightKm(double km)
        {
            double norm = (km - OrogenLayerCatalog.HeightMinKm) / (OrogenLayerCatalog.HeightMaxKm - OrogenLayerCatalog.HeightMinKm);
            return (ushort)System.Math.Round(System.Math.Max(0.0, System.Math.Min(1.0, norm)) * 65535.0);
        }
    }
}
