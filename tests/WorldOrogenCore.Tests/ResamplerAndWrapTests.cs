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
    }
}
