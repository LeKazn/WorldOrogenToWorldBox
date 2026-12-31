using System.IO;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class RiverConnectivityTests
    {
        [Fact]
        public void ThinDiagonalRiverAndLake_Survive8xDownscaleAndAre4Connected()
        {
            // Synthetic 1024x512 RGBA rivers layer downscaled 8x to 128x64 (2x1 chunks).
            const int sw = 1024, sh = 512;
            const int dw = 128, dh = 64;

            byte[] rgba = new byte[sw * sh * 4];
            // Draw a 1-pixel diagonal meandering river from (120, 80) to (480, 440)
            for (int t = 0; t <= 360; t++)
            {
                int x = 120 + t;
                int y = 80 + t;
                int o = (y * sw + x) * 4;
                rgba[o] = 30; rgba[o + 1] = 90; rgba[o + 2] = 210; rgba[o + 3] = 255;
            }

            // Draw an inland opaque lake disk around (760, 260) radius 40 px
            for (int y = 210; y <= 310; y++)
            {
                for (int x = 710; x <= 810; x++)
                {
                    int dx = x - 760, dy = y - 260;
                    if (dx * dx + dy * dy <= 40 * 40)
                    {
                        int o = (y * sw + x) * 4;
                        rgba[o] = 85; rgba[o + 1] = 174; rgba[o + 2] = 240; rgba[o + 3] = 255;
                    }
                }
            }

            byte[] png = PngEncoder.EncodeRgba8(sw, sh, rgba);
            var settings = new ImportSettings
            {
                WidthChunks = 2,
                HeightChunks = 1,
                RiverDetail = 0.5f,
                MaxRiverWidthTiles = 1
            };

            RiverCellMetrics[] metrics;
            using (var ms = new MemoryStream(png))
                metrics = BandedResampler.ResampleRiverMetrics(ms, dw, dh, settings);

            bool[] isLand = new bool[dw * dh];
            float[] elev = new float[dw * dh];
            for (int i = 0; i < isLand.Length; i++)
            {
                isLand[i] = true;
                elev[i] = 0.4f;
            }

            var result = RiverConnectivityEngine.Process(metrics, isLand, elev, dw, dh, settings);

            Assert.True(result.RiverTileCount >= 40, $"Expected river to survive 8x downscale, got {result.RiverTileCount} tiles.");
            Assert.True(result.LakeTileCount >= 20, $"Expected lake to be detected, got {result.LakeTileCount} tiles.");

            // Verify zero diagonal-only river pinches remain anywhere on the grid!
            int diagonalBreaks = 0;
            for (int y = 0; y < dh - 1; y++)
            {
                for (int x = 0; x < dw - 1; x++)
                {
                    bool w00 = result.WaterKind[y * dw + x] != RiverTileKind.None;
                    bool w10 = result.WaterKind[y * dw + x + 1] != RiverTileKind.None;
                    bool w01 = result.WaterKind[(y + 1) * dw + x] != RiverTileKind.None;
                    bool w11 = result.WaterKind[(y + 1) * dw + x + 1] != RiverTileKind.None;
                    if ((w00 && w11 && !w10 && !w01) || (w10 && w01 && !w00 && !w11))
                        diagonalBreaks++;
                }
            }

            Assert.Equal(0, diagonalBreaks);
        }

        [Fact]
        public void DenseTributaryBasin_AtPreviewScale_DoesNotFloodContinent()
        {
            // Synthetic 1024x512 RGBA rivers layer downscaled 8x to 128x64:
            // - Dense grid of strength-1 faint tributaries (alpha=128) across the entire continent
            // - One strong major trunk river (2px wide, alpha=235) cutting across the basin
            const int sw = 1024, sh = 512;
            const int dw = 128, dh = 64;
            byte[] rgba = new byte[sw * sh * 4];

            // Faint strength-1 tributaries every 8 px horizontally and vertically (1 pixel per tile)
            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    if ((x % 8 == 3) || (y % 8 == 3))
                    {
                        int o = (y * sw + x) * 4;
                        rgba[o] = 30; rgba[o + 1] = 90; rgba[o + 2] = 210; rgba[o + 3] = 128;
                    }
                }
            }

            // Strong major trunk river horizontally across y=256..257 from x=120..880 (alpha=235)
            for (int x = 120; x <= 880; x++)
            {
                for (int dy = 0; dy < 2; dy++)
                {
                    int o = ((256 + dy) * sw + x) * 4;
                    rgba[o] = 30; rgba[o + 1] = 90; rgba[o + 2] = 210; rgba[o + 3] = 235;
                }
            }

            byte[] png = PngEncoder.EncodeRgba8(sw, sh, rgba);
            var settings = new ImportSettings
            {
                WidthChunks = 2,
                HeightChunks = 1,
                RiverDetail = 0.5f,
                MaxRiverWidthTiles = 3
            };

            RiverCellMetrics[] metrics;
            using (var ms = new MemoryStream(png))
                metrics = BandedResampler.ResampleRiverMetrics(ms, dw, dh, settings);

            bool[] isLand = new bool[dw * dh];
            float[] elev = new float[dw * dh];
            for (int i = 0; i < isLand.Length; i++)
            {
                isLand[i] = true;
                elev[i] = 0.5f;
            }

            var result = RiverConnectivityEngine.Process(metrics, isLand, elev, dw, dh, settings);
            int totalWater = result.RiverTileCount + result.LakeTileCount;

            Assert.True(result.RiverTileCount >= 15, $"Expected strong trunk river to survive, got {result.RiverTileCount} tiles.");
            Assert.True(totalWater < isLand.Length * 0.15, $"Tributary basin flooded continent: {totalWater}/{isLand.Length} tiles became water.");
            Assert.Equal(0, result.LakeTileCount);
        }
    }
}
