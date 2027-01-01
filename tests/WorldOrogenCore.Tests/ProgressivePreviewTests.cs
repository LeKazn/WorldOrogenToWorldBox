using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class ProgressivePreviewTests : IDisposable
    {
        private readonly string _tempDir;

        public ProgressivePreviewTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "wo_preview_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            CreateSyntheticExport(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, true);
            }
            catch
            {
            }
        }

        [Fact]
        public void BuildProgressive_EmitsMultipleProgressiveFramesAndMonotonicProgress()
        {
            var session = new ProgressivePreviewSession();
            var settings = new ImportSettings { WidthChunks = 2, HeightChunks = 1, RiverDetail = 0.5f, Seed = 7 };
            var updates = new List<PreviewFrameUpdate>();

            var bp = session.BuildProgressive(_tempDir, settings, u => updates.Add(u));

            Assert.NotNull(bp);
            Assert.Equal(128, bp.WidthTiles);
            Assert.Equal(64, bp.HeightTiles);

            var frames = updates.Where(u => u.RgbaTopDown != null).ToList();
            Assert.True(frames.Count >= 3, $"Expected at least 3 progressive frames (relief, biomes, final), got {frames.Count}.");
            Assert.True(frames.Last().IsFinal);
            Assert.Equal(1.0f, frames.Last().Progress01);
            Assert.Contains(updates, u => u.StageKey == "wo_prev_temp");
            Assert.DoesNotContain(updates, u => u.StageKey == "wo_prev_rivers" || u.StageKey == "wo_prev_minerals");
            Assert.Empty(bp.Minerals);
            Assert.Equal(0, bp.Stats.RiverTiles);
            Assert.Equal(0, bp.Stats.LakeTiles);

            for (int i = 1; i < updates.Count; i++)
            {
                Assert.True(updates[i].Progress01 >= updates[i - 1].Progress01 - 1e-5f,
                    $"Progress went backwards from {updates[i - 1].Progress01} to {updates[i].Progress01} at index {i}.");
            }
        }

        [Fact]
        public void BuildProgressive_CacheReusesLayersOnStyleChange_AndUpdatesOnSeaLevelChange()
        {
            var session = new ProgressivePreviewSession();
            var settings = new ImportSettings { WidthChunks = 2, HeightChunks = 1, SeaLevelOffsetKm = 0.0, EnableThematicBiomes = false };

            Assert.False(session.CanFastReclassify(_tempDir, settings));
            var bp1 = session.BuildProgressive(_tempDir, settings, null);
            Assert.True(session.CanFastReclassify(_tempDir, settings));

            // Style tweak: reuses 100% of cached layers and emits final frame directly (no relief reload frame).
            var styleSettings = new ImportSettings { WidthChunks = 2, HeightChunks = 1, SeaLevelOffsetKm = 0.0, EnableThematicBiomes = true, Seed = 99 };
            Assert.True(session.CanFastReclassify(_tempDir, styleSettings));
            var styleUpdates = new List<PreviewFrameUpdate>();
            session.BuildProgressive(_tempDir, styleSettings, u => styleUpdates.Add(u));
            var styleFrames = styleUpdates.Where(u => u.RgbaTopDown != null).ToList();
            Assert.Single(styleFrames);
            Assert.True(styleFrames[0].IsFinal);

            // Sea-level tweak: reloads only heightmap and produces more ocean when sea level rises dramatically.
            var highSeaSettings = new ImportSettings { WidthChunks = 2, HeightChunks = 1, SeaLevelOffsetKm = 2.0 };
            var seaUpdates = new List<PreviewFrameUpdate>();
            var bpHigh = session.BuildProgressive(_tempDir, highSeaSettings, u => seaUpdates.Add(u));

            Assert.Contains(seaUpdates, u => u.StageKey == "wo_prev_relief" && u.RgbaTopDown != null);
            int oceanBase = CountOceanTiles(bp1.TileIds);
            int oceanHigh = CountOceanTiles(bpHigh.TileIds);
            Assert.True(oceanHigh > oceanBase, $"Raising sea level should increase ocean tiles ({oceanBase} -> {oceanHigh}).");
        }

        [Fact]
        public void BuildProgressive_CancellationStopsCleanly()
        {
            var session = new ProgressivePreviewSession();
            var settings = new ImportSettings { WidthChunks = 2, HeightChunks = 1 };
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.ThrowsAny<OperationCanceledException>(() =>
                session.BuildProgressive(_tempDir, settings, null, cts.Token));
        }

        private static int CountOceanTiles(string[] tileIds)
        {
            int count = 0;
            foreach (string id in tileIds)
            {
                if (id.StartsWith("deep_ocean", StringComparison.Ordinal) ||
                    id.StartsWith("close_ocean", StringComparison.Ordinal) ||
                    id.StartsWith("shallow_waters", StringComparison.Ordinal))
                    count++;
            }
            return count;
        }

        private static void CreateSyntheticExport(string dir)
        {
            const int w = 256, h = 128;

            string readme =
                "World Orogen — export from the Evolution page\n" +
                "Projection: equirectangular\n" +
                $"Size: {w} × {h} px\n";
            File.WriteAllText(Path.Combine(dir, "README.txt"), readme);

            // Heightmap: ocean edges, continental interior sloping from +0.2 km to +3.2 km
            ushort[] hm = new ushort[w * h];
            ushort[] temp = new ushort[w * h];
            byte[] landMask = new byte[w * h];
            byte[] koppen = new byte[w * h];
            byte[] snow = new byte[w * h];
            byte[] gold = new byte[w * h];
            byte[] rivers = new byte[w * h * 4];

            for (int y = 0; y < h; y++)
            {
                double tempC = 28.0 - 45.0 * Math.Abs((y / (double)(h - 1)) * 2.0 - 1.0);
                double tempNorm = Math.Max(0.0, Math.Min(1.0, (tempC - (-60.0)) / 120.0));
                ushort tempRaw = (ushort)Math.Round(tempNorm * 65535.0);

                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    bool isLand = x >= 40 && x < 216 && y >= 20 && y < 108;
                    double elevKm = isLand ? 0.2 + ((x - 40) / 176.0) * 3.0 : -3.5;
                    double norm = (elevKm - OrogenLayerCatalog.HeightMinKm) / (OrogenLayerCatalog.HeightMaxKm - OrogenLayerCatalog.HeightMinKm);
                    hm[i] = (ushort)Math.Round(norm * 65535.0);
                    temp[i] = tempRaw;
                    landMask[i] = isLand ? (byte)255 : (byte)0;
                    koppen[i] = isLand ? (y < 40 ? (byte)29 : (byte)1) : (byte)0;
                    snow[i] = (isLand && y < 32) ? (byte)220 : (byte)0;
                    gold[i] = (isLand && x >= 110 && x <= 140 && y >= 55 && y <= 75) ? (byte)240 : (byte)0;

                    if (isLand && y >= 62 && y <= 65 && x >= 60 && x <= 190)
                    {
                        int o = i * 4;
                        rivers[o] = 30; rivers[o + 1] = 90; rivers[o + 2] = 210; rivers[o + 3] = 240;
                    }
                }
            }

            File.WriteAllBytes(Path.Combine(dir, "orogen-heightmap-data.png"), PngEncoder.EncodeGray16(w, h, hm));
            File.WriteAllBytes(Path.Combine(dir, "orogen-landmask-data.png"), PngEncoder.EncodeGray8(w, h, landMask));
            File.WriteAllBytes(Path.Combine(dir, "orogen-rivers.png"), PngEncoder.EncodeRgba8(w, h, rivers));
            File.WriteAllBytes(Path.Combine(dir, "orogen-koppen-index.png"), PngEncoder.EncodeGray8(w, h, koppen));
            File.WriteAllBytes(Path.Combine(dir, "orogen-temperature-year-data.png"), PngEncoder.EncodeGray16(w, h, temp));
            File.WriteAllBytes(Path.Combine(dir, "orogen-snow-data.png"), PngEncoder.EncodeGray8(w, h, snow));
            File.WriteAllBytes(Path.Combine(dir, "orogen-deposits-gold-data.png"), PngEncoder.EncodeGray8(w, h, gold));
        }
    }
}
